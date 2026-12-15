using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// The Microsoft 365 support mailbox (for example contactsupport@kavanii.com.au), read through Microsoft Graph with an
/// Entra app registration (client credentials, application permission Mail.Read, limited to this mailbox).
/// Settings live under <c>Email:Mailbox:*</c> and can be saved on the Settings screen.
/// </summary>
public sealed record MailboxSettings(string? Address, string? TenantId, string? ClientId, string? ClientSecret,
    int PollSeconds, string GraphBaseUrl, string LoginBaseUrl, bool SendMail = false)
{
    /// <summary>Send customer emails (support replies) from this mailbox through Graph (Mail.Send) instead of SMTP.</summary>
    public const string SendMailKey = "Email:Mailbox:SendMail";

    public const string AddressKey = "Email:Mailbox:Address";
    public const string TenantKey = "Email:Mailbox:TenantId";
    public const string ClientIdKey = "Email:Mailbox:ClientId";
    public const string SecretKey = "Email:Mailbox:ClientSecret";
    public const string PollKey = "Email:Mailbox:PollSeconds";

    public static MailboxSettings From(IConfiguration c)
    {
        static string? V(IConfiguration c, string k) => string.IsNullOrWhiteSpace(c[k]) ? null : c[k]!.Trim();
        return new MailboxSettings(V(c, AddressKey)?.ToLowerInvariant(), V(c, TenantKey), V(c, ClientIdKey), V(c, SecretKey),
            Math.Max(30, c.GetValue(PollKey, 60)),
            (V(c, "Email:Mailbox:GraphBaseUrl") ?? "https://graph.microsoft.com/v1.0").TrimEnd('/'),
            (V(c, "Email:Mailbox:LoginBaseUrl") ?? "https://login.microsoftonline.com").TrimEnd('/'),
            c.GetValue(SendMailKey, false));
    }

    /// <summary>Customer emails go out through Graph: switched on and fully set up.</summary>
    public bool SendsMail => SendMail && Configured;

    public bool Configured => Missing().Count == 0;

    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (Address is null) missing.Add("the mailbox address");
        if (TenantId is null) missing.Add("the tenant ID");
        if (ClientId is null) missing.Add("the client ID");
        if (ClientSecret is null) missing.Add("the client secret");
        return missing;
    }
}

/// <summary>Where the mailbox reader is up to, and how its last check went (one row per mailbox).</summary>
public sealed class MailboxCursor
{
    public string Mailbox { get; set; } = "";

    /// <summary>Messages received at or after this are read on the next check (Message-IDs stop repeats).</summary>
    public DateTime WatermarkUtc { get; set; }

    public DateTime? LastRunUtc { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public string? LastError { get; set; }
    public int TicketsCreated { get; set; }
    public int RepliesAdded { get; set; }
    public int Skipped { get; set; }
}

public sealed class MailboxCursorConfiguration : IEntityTypeConfiguration<MailboxCursor>
{
    public void Configure(EntityTypeBuilder<MailboxCursor> e)
    {
        e.ToTable("SupportMailboxCursor");
        e.HasKey(x => x.Mailbox);
        e.Property(x => x.Mailbox).HasMaxLength(320);
        e.Property(x => x.LastError).HasMaxLength(500);
    }
}

/// <summary>A message the staff can be shown the reason for (never includes the secret).</summary>
public sealed class MailboxException(string message) : Exception(message);

/// <summary>One email as the reader sees it.</summary>
public sealed record MailboxMessage(string Id, string? Subject, string? From, string? FromName, DateTime ReceivedUtc,
    string? InternetMessageId, string? InReplyTo, string? Text, bool HasAttachments, bool Authenticated, string? SkipReason,
    bool Bulk = false);

/// <summary>Microsoft Graph calls: a token, new inbox messages, their attachments, and a connection test.</summary>
public sealed class MicrosoftMailbox(IHttpClientFactory httpFactory, TimeProvider clock)
{
    public const string HttpClientName = "microsoft-graph";

    /// <summary>How many messages one check reads at most (the rest wait for the next check).</summary>
    public const int MaxPerCheck = 100;

    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private (string Key, string Token, DateTimeOffset Expires)? _token;

    private static readonly string[] SkipPrecedence = ["bulk", "junk", "list", "auto_reply"];

    public async Task<string> TokenAsync(MailboxSettings s, CancellationToken ct)
    {
        var key = $"{s.TenantId}|{s.ClientId}|{s.ClientSecret!.GetHashCode()}";
        await _tokenLock.WaitAsync(ct);
        try
        {
            if (_token is { } cached && cached.Key == key && cached.Expires > clock.GetUtcNow().AddMinutes(2)) return cached.Token;
            using var http = httpFactory.CreateClient(HttpClientName);
            using var response = await http.PostAsync($"{s.LoginBaseUrl}/{Uri.EscapeDataString(s.TenantId!)}/oauth2/v2.0/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = s.ClientId!,
                    ["client_secret"] = s.ClientSecret!,
                    ["scope"] = "https://graph.microsoft.com/.default",
                    ["grant_type"] = "client_credentials",
                }), ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
                throw new MailboxException(
                    "Microsoft didn't accept the app's sign-in. Check the tenant ID, client ID and client secret (secrets expire).");
            using var doc = JsonDocument.Parse(body);
            var token = doc.RootElement.GetProperty("access_token").GetString()!;
            var seconds = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var n) ? n : 3600;
            _token = (key, token, clock.GetUtcNow().AddSeconds(seconds));
            return token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    private async Task<JsonDocument> GetAsync(MailboxSettings s, string url, CancellationToken ct)
    {
        var token = await TokenAsync(s, ct);
        using var http = httpFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MailboxException(
                $"Microsoft refused to open {s.Address}. Give the app the Microsoft Graph application permission Mail.Read " +
                "with admin consent, and make sure its mailbox access policy includes this mailbox.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new MailboxException($"Microsoft 365 has no mailbox called {s.Address}.");
        if (!response.IsSuccessStatusCode)
            throw new MailboxException($"Microsoft Graph answered {(int)response.StatusCode}. It will be tried again.");
        return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
    }

    /// <summary>
    /// Sends an email from the mailbox through Graph (application permission Mail.Send). It goes as MIME so the desk's
    /// own Message-ID, In-Reply-To and References stay, and customers' replies thread onto the ticket. A copy is kept in
    /// the mailbox's Sent Items.
    /// </summary>
    public async Task SendAsync(MailboxSettings s, string fromName, OutboundEmail email, CancellationToken ct)
    {
        var token = await TokenAsync(s, ct);
        var mime = MimeText.Build(s.Address!, fromName, email, clock.GetUtcNow());
        using var http = httpFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{MailboxUrl(s)}/sendMail")
        {
            Content = new StringContent(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(mime)),
                System.Text.Encoding.ASCII, "text/plain"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new MailboxException(
                $"Microsoft refused to send from {s.Address}. Give the app the Microsoft Graph application permission " +
                "Mail.Send with admin consent, and make sure its mailbox access policy includes this mailbox.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new MailboxException($"Microsoft 365 has no mailbox called {s.Address}.");
        if (!response.IsSuccessStatusCode)
            throw new MailboxException($"Microsoft Graph answered {(int)response.StatusCode} when sending. It will be tried again.");
    }

    private string MailboxUrl(MailboxSettings s) => $"{s.GraphBaseUrl}/users/{Uri.EscapeDataString(s.Address!)}";

    /// <summary>Inbox messages received at or after <paramref name="since"/>, oldest first.</summary>
    public async Task<IReadOnlyList<MailboxMessage>> NewMessagesAsync(MailboxSettings s, DateTime since, CancellationToken ct)
    {
        var filter = Uri.EscapeDataString($"receivedDateTime ge {since.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}");
        string? url = $"{MailboxUrl(s)}/mailFolders/inbox/messages?$filter={filter}&$orderby=receivedDateTime asc&$top=25" +
                      "&$select=id,subject,from,receivedDateTime,internetMessageId,internetMessageHeaders,body,hasAttachments";
        var list = new List<MailboxMessage>();
        while (url is not null && list.Count < MaxPerCheck)
        {
            using var doc = await GetAsync(s, url, ct);
            foreach (var m in doc.RootElement.GetProperty("value").EnumerateArray()) list.Add(Read(m, s));
            url = doc.RootElement.TryGetProperty("@odata.nextLink", out var next) ? next.GetString() : null;
        }
        return list;
    }

    internal static MailboxMessage Read(JsonElement m, MailboxSettings s)
    {
        string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var from = m.TryGetProperty("from", out var f) && f.TryGetProperty("emailAddress", out var fe) ? fe : default;
        var address = from.ValueKind == JsonValueKind.Object ? SupportText.Normalise(Str(from, "address")) : null;
        var name = from.ValueKind == JsonValueKind.Object ? Str(from, "name") : null;
        var headers = new List<(string Name, string Value)>();
        if (m.TryGetProperty("internetMessageHeaders", out var hs) && hs.ValueKind == JsonValueKind.Array)
            foreach (var h in hs.EnumerateArray())
                headers.Add((Str(h, "name") ?? "", Str(h, "value") ?? ""));
        string? Header(string n) => headers.FirstOrDefault(h => h.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Value;

        var text = m.TryGetProperty("body", out var b) ? Str(b, "content") : null;
        var received = DateTime.TryParse(Str(m, "receivedDateTime"), null,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var r)
            ? r : DateTime.UtcNow;
        return new MailboxMessage(Str(m, "id") ?? "", Str(m, "subject"), address, name, received,
            Str(m, "internetMessageId"), Header("In-Reply-To"), text,
            m.TryGetProperty("hasAttachments", out var ha) && ha.ValueKind == JsonValueKind.True,
            Authenticated(address, headers.Where(h => h.Name.Equals("Authentication-Results", StringComparison.OrdinalIgnoreCase)).Select(h => h.Value)),
            SkipReason(address, s, Header), Bulk: Header("List-Unsubscribe") is not null);
    }

    /// <summary>
    /// Microsoft 365's own verdict: DMARC passed for the From domain (Authentication-Results: ... dmarc=pass ...
    /// header.from=example.com). Only then may a new ticket be linked to a practice by the sender's address.
    /// </summary>
    internal static bool Authenticated(string? from, IEnumerable<string> results)
    {
        if (from is null || !from.Contains('@')) return false;
        var domain = from[(from.IndexOf('@') + 1)..];
        return results.Any(r =>
        {
            var v = r.ToLowerInvariant();
            return v.Contains("dmarc=pass") && v.Contains("header.from=" + domain);
        });
    }

    /// <summary>Why a message is left alone: no sender, our own mail, bounces, auto-replies and bulk mail.</summary>
    internal static string? SkipReason(string? from, MailboxSettings s, Func<string, string?> header)
    {
        if (!SupportText.LooksLikeEmail(from)) return "no sender address";
        if (from == s.Address) return "sent by the mailbox itself";
        var local = from![..from.IndexOf('@')];
        if (local is "mailer-daemon" or "postmaster")
            return "a bounce";
        var auto = header("Auto-Submitted");
        if (!string.IsNullOrWhiteSpace(auto) && !auto.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
            return "an automatic reply";
        if (header("X-Autoreply") is not null || header("X-Autorespond") is not null) return "an automatic reply";
        var precedence = header("Precedence")?.Trim().ToLowerInvariant();
        if (precedence is not null && SkipPrecedence.Contains(precedence)) return "bulk or list mail";
        return null;
    }

    /// <summary>The message's real file attachments (not pictures inside signatures).</summary>
    public async Task<List<AttachmentInput>> AttachmentsAsync(MailboxSettings s, string messageId, CancellationToken ct)
    {
        using var doc = await GetAsync(s, $"{MailboxUrl(s)}/messages/{Uri.EscapeDataString(messageId)}/attachments", ct);
        var files = new List<AttachmentInput>();
        foreach (var a in doc.RootElement.GetProperty("value").EnumerateArray())
        {
            if (a.TryGetProperty("@odata.type", out var type) && type.GetString() != "#microsoft.graph.fileAttachment") continue;
            if (a.TryGetProperty("isInline", out var inline) && inline.ValueKind == JsonValueKind.True) continue;
            files.Add(new AttachmentInput(
                a.TryGetProperty("name", out var n) ? n.GetString() : null,
                a.TryGetProperty("contentBytes", out var c) ? c.GetString() : null,
                a.TryGetProperty("contentType", out var t) ? t.GetString() : null));
        }
        return files;
    }

    /// <summary>Signs in and opens the inbox. Reads nothing into the desk.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(MailboxSettings s, CancellationToken ct, string? fromName = null)
    {
        if (!s.Configured) return (false, "Add " + string.Join(", ", s.Missing()) + " first.");
        try
        {
            using var doc = await GetAsync(s, $"{MailboxUrl(s)}/mailFolders/inbox?$select=totalItemCount,unreadItemCount", ct);
            var total = doc.RootElement.TryGetProperty("totalItemCount", out var t) ? t.GetInt32() : 0;
            var read = $"Connected to {s.Address}. The inbox has {total} messages; only mail that arrives from now on becomes tickets.";
            if (!s.SendMail) return (true, read);
            // Sending is on: send a test email to the mailbox itself (the reader ignores the mailbox's own mail).
            var domain = s.Address![(s.Address.IndexOf('@') + 1)..];
            await SendAsync(s, fromName ?? "Kavanii Support", new OutboundEmail(s.Address, null,
                "Kavanii Back Office: test email sent through Microsoft Graph",
                "This test shows the Back Office can send customer emails from this mailbox. No action needed.",
                $"<kav-test-{Guid.NewGuid():N}@{domain}>", null), ct);
            return (true, read + $" A test email was sent from {s.Address} to itself, so sending works too.");
        }
        catch (MailboxException ex)
        {
            return (false, ex.Message);
        }
        catch (HttpRequestException)
        {
            return (false, "Microsoft couldn't be reached from this server.");
        }
    }
}

public sealed record MailboxCheckResult(int Created, int Threaded, int Skipped, string? Error);

/// <summary>
/// Turns new mail in the support mailbox into tickets, through the same path as POST /webhooks/email: replies thread
/// onto their ticket, repeats are ignored by Message-ID, and only senders Microsoft 365 vouched for (DMARC pass) are
/// linked to a practice by their address. The first check starts from "now", so older mail isn't imported.
/// </summary>
public static class SupportMailboxReader
{
    public static async Task<MailboxCheckResult?> CheckAsync(IServiceProvider sp, CancellationToken ct)
    {
        var settings = MailboxSettings.From(sp.GetRequiredService<IConfiguration>());
        if (!settings.Configured) return null;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var mailbox = sp.GetRequiredService<MicrosoftMailbox>();
        var desk = sp.GetRequiredService<SupportDesk>();
        var audit = sp.GetRequiredService<AuditLog>();
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SupportMailboxReader));
        var ownFrom = SupportText.Normalise(sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EmailOptions>>().CurrentValue.From);
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var cursor = await db.Set<MailboxCursor>().FirstOrDefaultAsync(c => c.Mailbox == settings.Address, ct);
        if (cursor is null)
        {
            cursor = new MailboxCursor { Mailbox = settings.Address!, WatermarkUtc = now };
            db.Set<MailboxCursor>().Add(cursor);
        }
        cursor.LastRunUtc = now;
        var previousError = cursor.LastError;
        int created = 0, threaded = 0, skipped = 0;
        try
        {
            foreach (var m in await mailbox.NewMessagesAsync(settings, cursor.WatermarkUtc, ct))
            {
                var skip = m.SkipReason ?? (m.From == ownFrom ? "sent by the desk itself" : null);
                // A reply to backlink outreach is recorded there, not made into a ticket.
                if (skip is null && await global::Kavanii.BackOffice.Api.Marketing.BacklinkOutreachReplies.MatchAsync(db, m, now, ct))
                    skip = "a reply to backlink outreach";
                if (skip is null)
                {
                    var files = m.HasAttachments ? await mailbox.AttachmentsAsync(settings, m.Id, ct) : [];
                    var email = new InboundEmail(m.From, m.FromName, settings.Address, m.Subject, m.Text, null,
                        // A message without an Internet Message-ID still gets a stable one, so it's never read twice.
                        m.InternetMessageId ?? $"<graph-{m.Id}@{settings.Address}>", m.InReplyTo, files, m.Authenticated, m.Bulk);
                    var result = await EmailInboundEndpoints.ProcessAsync(email, m.From!, desk, ct);
                    if (!result.Duplicate)
                    {
                        if (result.Threaded) threaded++;
                        else created++;
                        await audit.WriteAsync(AuditActorTypes.System, "mailbox", "Support mailbox", SupportAuditActions.EmailIn,
                            result.Number ?? (result.LeadId is { } lead ? $"lead {lead}" : settings.Address!), AuditStatus.Success,
                            result.LeadId is not null ? EmailInboundEndpoints.CalendlyLeadNote
                                : result.Threaded ? "Added to the ticket." : "New ticket.");
                    }
                }
                else skipped++;
                if (m.ReceivedUtc > cursor.WatermarkUtc) cursor.WatermarkUtc = m.ReceivedUtc;
                await db.SaveChangesAsync(ct);
            }
            cursor.LastError = null;
            cursor.LastSuccessUtc = now;
        }
        catch (Exception ex) when (ex is MailboxException or HttpRequestException or JsonException)
        {
            cursor.LastError = ex is MailboxException ? ex.Message : "Microsoft couldn't be reached. It will be tried again.";
            logger.LogWarning("The support mailbox check failed: {Message}", cursor.LastError);
            // Audited when it starts failing (or the reason changes), not every minute.
            if (cursor.LastError != previousError)
                await audit.WriteAsync(AuditActorTypes.System, "mailbox", "Support mailbox", SupportAuditActions.EmailIn,
                    settings.Address!, AuditStatus.Failure, cursor.LastError);
        }
        cursor.TicketsCreated += created;
        cursor.RepliesAdded += threaded;
        cursor.Skipped += skipped;
        await db.SaveChangesAsync(ct);
        return new MailboxCheckResult(created, threaded, skipped, cursor.LastError);
    }
}

/// <summary>
/// Checks the support mailbox every <c>Email:Mailbox:PollSeconds</c> (default 60, at least 30); on the shared idle
/// tick when nobody is using the Back Office (<see cref="Infrastructure.IdlePacer"/>).
/// </summary>
public sealed class SupportMailboxService(IServiceScopeFactory scopes, IConfiguration configuration,
    Infrastructure.IdlePacer pacer, ILogger<SupportMailboxService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(SupportJobSettings.Enabled, true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await SupportMailboxReader.CheckAsync(scope.ServiceProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "The support mailbox check failed; it will run again.");
            }
            try { await pacer.WaitAsync(TimeSpan.FromSeconds(MailboxSettings.From(configuration).PollSeconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
