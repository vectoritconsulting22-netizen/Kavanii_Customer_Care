using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Mailchimp settings (growth settings group "mailchimp"). The datacenter comes from the API key's suffix
/// ("...-us21" → https://us21.api.mailchimp.com/3.0).
/// </summary>
public sealed partial record MailchimpSettings(string? ApiKey, string? AudienceId, string? WebhookSecret, string? ReplyTo,
    bool SendBroadcasts)
{
    public const string ApiKeyKey = "Mailchimp:ApiKey";
    public const string AudienceKey = "Mailchimp:AudienceId";
    public const string WebhookSecretKey = "Mailchimp:WebhookSecret";
    public const string ReplyToKey = "Mailchimp:ReplyTo";
    public const string SendBroadcastsKey = "Mailchimp:SendBroadcasts";

    /// <summary>Why EngageSender leaves a broadcast to Mailchimp.</summary>
    public const string BroadcastsGoThroughMailchimp =
        "Broadcasts go through Mailchimp while it is connected. Send this from Email, SMS & reviews → Mailchimp.";

    public static MailchimpSettings From(IConfiguration c) => new(
        Value(c[ApiKeyKey]), Value(c[AudienceKey]), Value(c[WebhookSecretKey]),
        Value(c[ReplyToKey]) ?? Value(c["Email:From"]),
        bool.TryParse(c[SendBroadcastsKey], out var b) && b);

    private static string? Value(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>The datacenter from the key's suffix, or null when the key doesn't end in one.</summary>
    public string? Datacenter =>
        ApiKey is { } k && k.LastIndexOf('-') is var i and > 0 && DatacenterPattern().IsMatch(k[(i + 1)..]) ? k[(i + 1)..] : null;

    public string? BaseUrl => Datacenter is { } dc ? $"https://{dc}.api.mailchimp.com/3.0" : null;

    public bool Configured => Missing().Count == 0;

    /// <summary>Broadcast email goes through Mailchimp (connected and chosen). One-to-one email and sequences stay on SMTP.</summary>
    public bool SendsBroadcasts => Configured && SendBroadcasts;

    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (ApiKey is null) missing.Add("API key");
        else if (Datacenter is null) missing.Add("an API key ending in its datacenter (for example -us21)");
        if (AudienceId is null) missing.Add("audience ID");
        return missing;
    }

    [GeneratedRegex("^[a-z]{2,4}[0-9]{1,3}$")]
    private static partial Regex DatacenterPattern();
}

public sealed class MailchimpException(string message, HttpStatusCode? status = null) : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
}

public sealed record MailchimpAudience(string Id, string Name, int Members);

public sealed record MailchimpCampaignCreated(string Id, string? WebId);

public sealed record MailchimpReport(int EmailsSent, int Opens, int UniqueOpens, int Clicks, int UniqueClicks, int Bounces,
    int Unsubscribes);

/// <summary>
/// Mailchimp Marketing API v3 with HTTP Basic auth ("anystring" and the API key). Only the calls the Back Office needs:
/// ping, the audience, member upsert (never resubscribes), tags, static segments, campaigns, content, send and reports.
/// </summary>
public sealed class MailchimpClient(IHttpClientFactory http)
{
    public const string HttpClientName = "mailchimp";

    /// <summary>Mailchimp's member id: the MD5 of the lower-case email, in hex.</summary>
    public static string MemberHash(string email) =>
        Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));

    private async Task<JsonDocument?> SendAsync(MailchimpSettings s, HttpMethod method, string path, object? body,
        CancellationToken ct, bool notFoundIsNull = false)
    {
        if (s.BaseUrl is null || s.ApiKey is null) throw new MailchimpException("Mailchimp isn't connected.");
        using var client = http.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(30);
        using var request = new HttpRequestMessage(method, s.BaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("anystring:" + s.ApiKey)));
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotFound && notFoundIsNull) return null;
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MailchimpException("Mailchimp refused the API key. Check it in Settings → Mailchimp.", response.StatusCode);
        if (!response.IsSuccessStatusCode)
            throw new MailchimpException($"Mailchimp answered {(int)response.StatusCode}. {Detail(text)}".Trim(), response.StatusCode);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
    }

    /// <summary>Mailchimp's own explanation (its "detail"), cut short.</summary>
    public static string Detail(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("detail", out var d) &&
                d.GetString() is { Length: > 0 } detail)
                return detail.Length > 300 ? detail[..300] : detail;
        }
        catch (JsonException) { }
        return "";
    }

    public async Task PingAsync(MailchimpSettings s, CancellationToken ct) =>
        (await SendAsync(s, HttpMethod.Get, "/ping", null, ct))?.Dispose();

    /// <summary>The configured audience, or null when it doesn't exist.</summary>
    public async Task<MailchimpAudience?> AudienceAsync(MailchimpSettings s, CancellationToken ct)
    {
        using var doc = await SendAsync(s, HttpMethod.Get,
            $"/lists/{Uri.EscapeDataString(s.AudienceId!)}?fields=id,name,stats.member_count", null, ct, notFoundIsNull: true);
        if (doc is null) return null;
        var r = doc.RootElement;
        var members = r.TryGetProperty("stats", out var stats) && stats.TryGetProperty("member_count", out var c) && c.TryGetInt32(out var n) ? n : 0;
        return new MailchimpAudience(Str(r, "id") ?? s.AudienceId!, Str(r, "name") ?? "", members);
    }

    /// <summary>
    /// Adds the person as subscribed if they're new; an existing member's status is never changed (so nobody who
    /// unsubscribed or bounced is resubscribed). Returns Mailchimp's status for them.
    /// </summary>
    public async Task<string> UpsertMemberAsync(MailchimpSettings s, string email, string? firstName, string? lastName,
        CancellationToken ct)
    {
        var merge = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(firstName)) merge["FNAME"] = firstName.Trim();
        if (!string.IsNullOrWhiteSpace(lastName)) merge["LNAME"] = lastName.Trim();
        var body = new Dictionary<string, object> { ["email_address"] = email, ["status_if_new"] = "subscribed" };
        if (merge.Count > 0) body["merge_fields"] = merge;
        using var doc = await SendAsync(s, HttpMethod.Put, $"{Members(s)}/{MemberHash(email)}", body, ct);
        return doc is null ? "unknown" : Str(doc.RootElement, "status") ?? "unknown";
    }

    /// <summary>Marks an existing member unsubscribed (our unsubscribe or suppression). Missing members are left alone.</summary>
    public async Task UnsubscribeAsync(MailchimpSettings s, string email, CancellationToken ct) =>
        (await SendAsync(s, HttpMethod.Patch, $"{Members(s)}/{MemberHash(email)}", new { status = "unsubscribed" }, ct,
            notFoundIsNull: true))?.Dispose();

    public async Task AddTagsAsync(MailchimpSettings s, string email, IReadOnlyList<string> tags, CancellationToken ct)
    {
        if (tags.Count == 0) return;
        (await SendAsync(s, HttpMethod.Post, $"{Members(s)}/{MemberHash(email)}/tags",
            new { tags = tags.Select(t => new { name = t, status = "active" }) }, ct))?.Dispose();
    }

    /// <summary>A static segment of exactly these (existing, subscribed) members, so a campaign reaches only them.</summary>
    public async Task<long> CreateStaticSegmentAsync(MailchimpSettings s, string name, IReadOnlyList<string> emails,
        CancellationToken ct)
    {
        using var doc = await SendAsync(s, HttpMethod.Post, $"/lists/{Uri.EscapeDataString(s.AudienceId!)}/segments",
            new { name, static_segment = emails }, ct);
        return doc is not null && doc.RootElement.TryGetProperty("id", out var id) && id.TryGetInt64(out var n)
            ? n
            : throw new MailchimpException("Mailchimp didn't return the new segment.");
    }

    /// <summary>
    /// A regular campaign to the segment, or a variate (A/B subject) campaign when a second subject is given: Mailchimp
    /// tests both on part of the list and sends the one with more opens to the rest.
    /// </summary>
    public async Task<MailchimpCampaignCreated> CreateCampaignAsync(MailchimpSettings s, long segmentId, string title,
        string subject, string? subjectB, string fromName, string replyTo, CancellationToken ct)
    {
        var recipients = new { list_id = s.AudienceId, segment_opts = new { saved_segment_id = segmentId } };
        object body = subjectB is null
            ? new
            {
                type = "regular", recipients,
                settings = new { subject_line = subject, title, from_name = fromName, reply_to = replyTo },
            }
            : new
            {
                type = "variate", recipients,
                settings = new { title, from_name = fromName, reply_to = replyTo },
                variate_settings = new
                {
                    winner_criteria = "opens", wait_time = MailchimpRules.AbWaitMinutes, test_size = MailchimpRules.AbTestPercent,
                    subject_lines = new[] { subject, subjectB },
                },
            };
        using var doc = await SendAsync(s, HttpMethod.Post, "/campaigns", body, ct);
        if (doc is null || Str(doc.RootElement, "id") is not { } id) throw new MailchimpException("Mailchimp didn't return the new campaign.");
        var webId = doc.RootElement.TryGetProperty("web_id", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetRawText() : null;
        return new MailchimpCampaignCreated(id, webId);
    }

    public async Task SetContentAsync(MailchimpSettings s, string campaignId, string html, string text, CancellationToken ct) =>
        (await SendAsync(s, HttpMethod.Put, $"/campaigns/{Uri.EscapeDataString(campaignId)}/content",
            new { html, plain_text = text }, ct))?.Dispose();

    public async Task SendCampaignAsync(MailchimpSettings s, string campaignId, CancellationToken ct) =>
        (await SendAsync(s, HttpMethod.Post, $"/campaigns/{Uri.EscapeDataString(campaignId)}/actions/send", null, ct))?.Dispose();

    public async Task<MailchimpReport?> ReportAsync(MailchimpSettings s, string campaignId, CancellationToken ct)
    {
        using var doc = await SendAsync(s, HttpMethod.Get, $"/reports/{Uri.EscapeDataString(campaignId)}", null, ct, notFoundIsNull: true);
        if (doc is null) return null;
        var r = doc.RootElement;
        return new MailchimpReport(Int(r, "emails_sent"), Int(r, "opens", "opens_total"), Int(r, "opens", "unique_opens"),
            Int(r, "clicks", "clicks_total"), Int(r, "clicks", "unique_subscriber_clicks"),
            Int(r, "bounces", "hard_bounces") + Int(r, "bounces", "soft_bounces") + Int(r, "bounces", "syntax_errors"),
            Int(r, "unsubscribed"));
    }

    private static string Members(MailchimpSettings s) => $"/lists/{Uri.EscapeDataString(s.AudienceId!)}/members";

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, params string[] path)
    {
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next)) return 0;
            e = next;
        }
        return e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n) ? n : 0;
    }

    /// <summary>Settings → Test connection: the key works (ping) and the audience exists.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(MailchimpSettings s, CancellationToken ct)
    {
        if (!s.Configured) return (false, "Add " + string.Join(", ", s.Missing()) + " first.");
        try
        {
            await PingAsync(s, ct);
            var audience = await AudienceAsync(s, ct);
            return audience is null
                ? (false, $"The API key works ({s.Datacenter}), but there's no audience with the ID {s.AudienceId}.")
                : (true, $"Connected to {s.Datacenter}. Audience “{audience.Name}” has {audience.Members} members.");
        }
        catch (MailchimpException e) { return (false, e.Message); }
        catch (HttpRequestException) { return (false, "Mailchimp couldn't be reached."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, "Mailchimp didn't answer in time."); }
    }
}
