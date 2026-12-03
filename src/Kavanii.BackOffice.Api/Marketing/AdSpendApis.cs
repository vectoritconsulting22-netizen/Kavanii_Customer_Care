using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>A problem reading spend from an ad platform, in words fit to show staff (never a token).</summary>
public sealed class AdSpendApiException(string message) : Exception(message);

public sealed record AdSpendSyncResult(string Platform, DateOnly From, DateOnly To, int Rows, int Campaigns, decimal Spend,
    int Replaced);

/// <summary>
/// Daily spend by campaign from Microsoft Advertising, Meta and LinkedIn, written into the ad spend table (source "api").
/// A sync replaces that platform's API and CSV-imported rows for the same days; hand-entered rows are kept. Spend must be
/// in A$: an account in another currency is refused rather than converted. The CSV import stays as the fallback.
/// </summary>
public sealed class AdSpendApis(IHttpClientFactory http)
{
    public const string Source = "api";
    public const string ScheduledBy = "Scheduled sync";

    public static readonly string[] Platforms = [AdPlatforms.Microsoft, AdPlatforms.Meta, AdPlatforms.LinkedIn];

    public const string MicrosoftTokenUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/token";
    public const string MicrosoftReporting = "https://reporting.api.bingads.microsoft.com/Reporting/v13/GenerateReport/";
    public const string MetaBase = "https://graph.facebook.com/";
    public const string LinkedInBase = "https://api.linkedin.com/rest/";

    /// <summary>Seconds between polls for a Microsoft report (tests set 0).</summary>
    public TimeSpan PollDelay { get; init; } = TimeSpan.FromSeconds(2);

    public static string Label(string platform) => platform switch
    {
        AdPlatforms.Microsoft => "Microsoft Advertising", AdPlatforms.Meta => "Meta Ads", AdPlatforms.LinkedIn => "LinkedIn Ads",
        _ => platform,
    };

    /// <summary>The settings group for a platform on the Settings screen.</summary>
    public static string Group(string platform) => platform switch
    {
        AdPlatforms.Microsoft => "microsoft-ads", AdPlatforms.Meta => "meta-ads", _ => "linkedin-ads",
    };

    private static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    private static string Digits(string? s) => new((s ?? "").Where(char.IsAsciiDigit).ToArray());

    public static IReadOnlyList<string> Missing(string platform, IConfiguration c)
    {
        var need = platform switch
        {
            AdPlatforms.Microsoft => new[]
            {
                ("MicrosoftAds:DeveloperToken", "developer token"), ("MicrosoftAds:ClientId", "client ID"),
                ("MicrosoftAds:RefreshToken", "refresh token"), ("MicrosoftAds:CustomerId", "customer ID"),
                ("MicrosoftAds:AccountId", "account ID"),
            },
            AdPlatforms.Meta => [("MetaAds:AccessToken", "access token"), ("MetaAds:AdAccountId", "ad account ID")],
            _ => [("LinkedInAds:AccessToken", "access token"), ("LinkedInAds:AccountId", "ad account ID")],
        };
        return need.Where(n => V(c, n.Item1) is null).Select(n => n.Item2).ToList();
    }

    public static bool Configured(string platform, IConfiguration c) => Missing(platform, c).Count == 0;

    public static (bool Connected, string Message) Status(string platform, IConfiguration c)
    {
        var missing = Missing(platform, c);
        return missing.Count == 0
            ? (true, $"Set up. Spend syncs daily for the last 7 days; sync more from Results → Ad changes.")
            : (false, "Not connected. Add the " + string.Join(", ", missing) + ". The CSV import still works.");
    }

    /// <summary>Checks the credentials by reading the account. Changes nothing.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(string platform, IConfiguration c, CancellationToken ct)
    {
        var missing = Missing(platform, c);
        if (missing.Count > 0) return (false, "Add the " + string.Join(", ", missing) + " first.");
        try
        {
            switch (platform)
            {
                case AdPlatforms.Meta:
                {
                    var (name, currency) = await MetaAccountAsync(c, ct);
                    return currency == "AUD"
                        ? (true, $"Meta answered for ad account {name}.")
                        : (false, $"Meta answered for {name}, but it's billed in {currency}. Spend is only imported in A$.");
                }
                case AdPlatforms.LinkedIn:
                {
                    var (name, currency) = await LinkedInAccountAsync(c, ct);
                    return currency == "AUD"
                        ? (true, $"LinkedIn answered for ad account {name}.")
                        : (false, $"LinkedIn answered for {name}, but it's billed in {currency}. Spend is only imported in A$.");
                }
                default:
                {
                    var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
                    var rows = await MicrosoftAsync(c, day, day, ct);
                    return (true, $"Microsoft Advertising answered: {rows.Select(r => r.AdCampaign).Distinct().Count()} campaigns with spend yesterday.");
                }
            }
        }
        catch (AdSpendApiException e) { return (false, e.Message); }
    }

    public async Task<List<AdSpendRow>> FetchAsync(string platform, IConfiguration c, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var missing = Missing(platform, c);
        if (missing.Count > 0) throw new AdSpendApiException($"{Label(platform)} isn't connected. Add the {string.Join(", ", missing)} in Settings.");
        var rows = platform switch
        {
            AdPlatforms.Meta => await MetaAsync(c, start, end, ct),
            AdPlatforms.LinkedIn => await LinkedInAsync(c, start, end, ct),
            _ => await MicrosoftAsync(c, start, end, ct),
        };
        return rows.Where(r => r.Spend > 0 && r.Date >= start && r.Date <= end)
            .GroupBy(r => (r.Date, r.AdCampaign))
            .Select(g => new AdSpendRow(g.Key.Date, g.Key.AdCampaign, g.Sum(x => x.Spend),
                g.Any(x => x.Impressions is not null) ? g.Sum(x => x.Impressions ?? 0) : null,
                g.Any(x => x.Clicks is not null) ? g.Sum(x => x.Clicks ?? 0) : null))
            .OrderBy(r => r.Date).ThenBy(r => r.AdCampaign).ToList();
    }

    /// <summary>Fetches and saves. Replaces the platform's API and imported rows in the period.</summary>
    public async Task<AdSpendSyncResult> SyncAsync(BackOfficeDbContext db, string platform, IConfiguration c, DateOnly start,
        DateOnly end, string by, DateTime now, CancellationToken ct)
    {
        var rows = await FetchAsync(platform, c, start, end, ct);
        var replaced = await db.Set<AdSpendDay>()
            .Where(s => s.Platform == platform && (s.Source == Source || s.Source == "import") && s.Date >= start && s.Date <= end)
            .ToListAsync(ct);
        db.Set<AdSpendDay>().RemoveRange(replaced);
        foreach (var r in rows)
            db.Set<AdSpendDay>().Add(new AdSpendDay
            {
                Platform = platform, Date = r.Date, AdCampaign = r.AdCampaign.Length > 300 ? r.AdCampaign[..300] : r.AdCampaign,
                Spend = Math.Round(r.Spend, 2), Impressions = r.Impressions, Clicks = r.Clicks, Source = Source,
                CreatedBy = by, CreatedUtc = now,
            });
        await db.SaveChangesAsync(ct);
        return new AdSpendSyncResult(platform, start, end, rows.Count, rows.Select(r => r.AdCampaign).Distinct().Count(),
            rows.Sum(r => r.Spend), replaced.Count);
    }

    // ---------- Meta (Marketing API insights) ----------

    private static string MetaVersion(IConfiguration c) => V(c, "MetaAds:ApiVersion") ?? "v23.0";
    private static string MetaAccount(IConfiguration c) => "act_" + Digits(V(c, "MetaAds:AdAccountId"));

    private async Task<(string Name, string Currency)> MetaAccountAsync(IConfiguration c, CancellationToken ct)
    {
        var url = $"{MetaBase}{MetaVersion(c)}/{MetaAccount(c)}?fields=name,currency";
        using var doc = await GetJsonAsync(url, "Meta", r => r.Headers.Authorization = new("Bearer", V(c, "MetaAds:AccessToken")), ct);
        return (Str(doc.RootElement, "name") is { Length: > 0 } n ? n : MetaAccount(c), Str(doc.RootElement, "currency"));
    }

    private async Task<List<AdSpendRow>> MetaAsync(IConfiguration c, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var (_, currency) = await MetaAccountAsync(c, ct);
        if (currency != "AUD") throw new AdSpendApiException($"The Meta ad account is billed in {currency}. Spend is only imported in A$.");
        var range = Uri.EscapeDataString($"{{\"since\":\"{start:yyyy-MM-dd}\",\"until\":\"{end:yyyy-MM-dd}\"}}");
        string? url = $"{MetaBase}{MetaVersion(c)}/{MetaAccount(c)}/insights?level=campaign&time_increment=1&time_range={range}" +
                      "&fields=campaign_name,spend,impressions,clicks,date_start&limit=500";
        var rows = new List<AdSpendRow>();
        for (var pages = 0; url is not null && pages < 50; pages++)
        {
            using var doc = await GetJsonAsync(url, "Meta", r => r.Headers.Authorization = new("Bearer", V(c, "MetaAds:AccessToken")), ct);
            if (doc.RootElement.TryGetProperty("data", out var data))
                foreach (var d in data.EnumerateArray())
                    if (DateOnly.TryParseExact(Str(d, "date_start"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                        rows.Add(new AdSpendRow(day, Str(d, "campaign_name"), Dec(d, "spend"), LongOrNull(d, "impressions"), LongOrNull(d, "clicks")));
            url = doc.RootElement.TryGetProperty("paging", out var p) && p.TryGetProperty("next", out var n) ? n.GetString() : null;
        }
        return rows;
    }

    // ---------- LinkedIn (Marketing API ad analytics) ----------

    private static string LinkedInVersion(IConfiguration c) => V(c, "LinkedInAds:ApiVersion") ?? "202510";

    private void LinkedInHeaders(HttpRequestMessage r, IConfiguration c)
    {
        r.Headers.Authorization = new("Bearer", V(c, "LinkedInAds:AccessToken"));
        r.Headers.Add("LinkedIn-Version", LinkedInVersion(c));
        r.Headers.Add("X-Restli-Protocol-Version", "2.0.0");
    }

    private async Task<(string Name, string Currency)> LinkedInAccountAsync(IConfiguration c, CancellationToken ct)
    {
        var id = Digits(V(c, "LinkedInAds:AccountId"));
        using var doc = await GetJsonAsync($"{LinkedInBase}adAccounts/{id}", "LinkedIn", r => LinkedInHeaders(r, c), ct);
        return (Str(doc.RootElement, "name") is { Length: > 0 } n ? n : id, Str(doc.RootElement, "currency"));
    }

    private async Task<List<AdSpendRow>> LinkedInAsync(IConfiguration c, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var (_, currency) = await LinkedInAccountAsync(c, ct);
        if (currency != "AUD") throw new AdSpendApiException($"The LinkedIn ad account is billed in {currency}. Spend is only imported in A$.");
        var id = Digits(V(c, "LinkedInAds:AccountId"));
        var names = new Dictionary<string, string>();
        using (var campaigns = await GetJsonAsync($"{LinkedInBase}adAccounts/{id}/adCampaigns?q=search&pageSize=1000", "LinkedIn",
                   r => LinkedInHeaders(r, c), ct))
            if (campaigns.RootElement.TryGetProperty("elements", out var els))
                foreach (var e in els.EnumerateArray())
                    names[Str(e, "id")] = Str(e, "name");
        var url = $"{LinkedInBase}adAnalytics?q=analytics&pivot=CAMPAIGN&timeGranularity=DAILY" +
                  $"&dateRange=(start:(year:{start.Year},month:{start.Month},day:{start.Day}),end:(year:{end.Year},month:{end.Month},day:{end.Day}))" +
                  $"&accounts=List(urn%3Ali%3AsponsoredAccount%3A{id})&fields=costInLocalCurrency,impressions,clicks,dateRange,pivotValues";
        using var doc = await GetJsonAsync(url, "LinkedIn", r => LinkedInHeaders(r, c), ct);
        var rows = new List<AdSpendRow>();
        if (doc.RootElement.TryGetProperty("elements", out var elements))
            foreach (var e in elements.EnumerateArray())
            {
                if (!e.TryGetProperty("dateRange", out var dr) || !dr.TryGetProperty("start", out var s)) continue;
                var day = new DateOnly(s.GetProperty("year").GetInt32(), s.GetProperty("month").GetInt32(), s.GetProperty("day").GetInt32());
                var urn = e.TryGetProperty("pivotValues", out var pv) && pv.GetArrayLength() > 0 ? pv[0].GetString() ?? "" : "";
                var campaignId = urn[(urn.LastIndexOf(':') + 1)..];
                rows.Add(new AdSpendRow(day, names.GetValueOrDefault(campaignId) ?? $"LinkedIn campaign {campaignId}",
                    Dec(e, "costInLocalCurrency"), LongOrNull(e, "impressions"), LongOrNull(e, "clicks")));
            }
        return rows;
    }

    // ---------- Microsoft Advertising (Reporting API v13, REST) ----------

    private async Task<string> MicrosoftTokenAsync(IConfiguration c, CancellationToken ct)
    {
        var form = new Dictionary<string, string>
        {
            ["client_id"] = V(c, "MicrosoftAds:ClientId")!, ["grant_type"] = "refresh_token",
            ["refresh_token"] = V(c, "MicrosoftAds:RefreshToken")!, ["scope"] = "https://ads.microsoft.com/msads.manage offline_access",
        };
        if (V(c, "MicrosoftAds:ClientSecret") is { } secret) form["client_secret"] = secret;
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await Send(client, new HttpRequestMessage(HttpMethod.Post, MicrosoftTokenUrl) { Content = new FormUrlEncodedContent(form) },
            "Microsoft sign-in", ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new AdSpendApiException($"Microsoft sign-in refused the refresh token ({(int)response.StatusCode}). Create a new one.");
        using var doc = JsonDocument.Parse(text);
        return Str(doc.RootElement, "access_token") is { Length: > 0 } t ? t : throw new AdSpendApiException("Microsoft sign-in returned no access token.");
    }

    private async Task<List<AdSpendRow>> MicrosoftAsync(IConfiguration c, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var token = await MicrosoftTokenAsync(c, ct);
        void Headers(HttpRequestMessage r)
        {
            r.Headers.Add("Authorization", "Bearer " + token);
            r.Headers.Add("DeveloperToken", V(c, "MicrosoftAds:DeveloperToken"));
            r.Headers.Add("CustomerId", Digits(V(c, "MicrosoftAds:CustomerId")));
            r.Headers.Add("CustomerAccountId", Digits(V(c, "MicrosoftAds:AccountId")));
        }
        static JsonObject Day(DateOnly d) => new() { ["Day"] = d.Day, ["Month"] = d.Month, ["Year"] = d.Year };
        var submit = new JsonObject
        {
            ["ReportRequest"] = new JsonObject
            {
                ["Type"] = "CampaignPerformanceReportRequest", ["Format"] = "Csv", ["ReportName"] = "Kavanii Back Office spend",
                ["ExcludeReportHeader"] = true, ["ExcludeReportFooter"] = true, ["ReturnOnlyCompleteData"] = false,
                ["Aggregation"] = "Daily",
                ["Columns"] = new JsonArray("TimePeriod", "CampaignName", "Spend", "Impressions", "Clicks", "CurrencyCode"),
                ["Scope"] = new JsonObject { ["AccountIds"] = new JsonArray(long.Parse(Digits(V(c, "MicrosoftAds:AccountId")), CultureInfo.InvariantCulture)) },
                ["Time"] = new JsonObject { ["CustomDateRangeStart"] = Day(start), ["CustomDateRangeEnd"] = Day(end), ["ReportTimeZone"] = "Canberra" },
            },
        };
        string id;
        using (var doc = await PostJsonAsync(MicrosoftReporting + "Submit", submit, Headers, ct))
            id = Str(doc.RootElement, "ReportRequestId") is { Length: > 0 } rid ? rid : throw new AdSpendApiException("Microsoft Advertising didn't start the report.");
        string? download = null;
        for (var i = 0; i < 30; i++)
        {
            using var poll = await PostJsonAsync(MicrosoftReporting + "Poll", new JsonObject { ["ReportRequestId"] = id }, Headers, ct);
            poll.RootElement.TryGetProperty("ReportRequestStatus", out var st);
            var state = st.ValueKind == JsonValueKind.Object ? Str(st, "Status") : "";
            if (state == "Success") { download = st.TryGetProperty("ReportDownloadUrl", out var u) ? u.GetString() : null; break; }
            if (state == "Error") throw new AdSpendApiException("Microsoft Advertising couldn't build the spend report.");
            if (PollDelay > TimeSpan.Zero) await Task.Delay(PollDelay, ct);
        }
        if (download is null) return []; // a successful report with no data has no download address
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await Send(client, new HttpRequestMessage(HttpMethod.Get, download), "Microsoft Advertising", ct);
        if (!response.IsSuccessStatusCode) throw new AdSpendApiException($"Microsoft Advertising answered {(int)response.StatusCode} for the report file.");
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return ParseMicrosoftCsv(Unzip(bytes));
    }

    private static string Unzip(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K') return Encoding.UTF8.GetString(bytes);
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault() ?? throw new AdSpendApiException("The Microsoft Advertising report was empty.");
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>The report CSV: TimePeriod, CampaignName, Spend, Impressions, Clicks, CurrencyCode.</summary>
    public static List<AdSpendRow> ParseMicrosoftCsv(string text)
    {
        var rows = EngageRules.ParseCsv(text);
        var headerAt = rows.FindIndex(r => r.Any(h => h.Trim().Trim('﻿') == "TimePeriod"));
        if (headerAt < 0) return [];
        var h = rows[headerAt].Select(x => x.Trim().Trim('﻿')).ToList();
        int I(string name) => h.IndexOf(name);
        var (date, name, spend, impressions, clicks, currency) = (I("TimePeriod"), I("CampaignName"), I("Spend"), I("Impressions"), I("Clicks"), I("CurrencyCode"));
        var list = new List<AdSpendRow>();
        foreach (var r in rows.Skip(headerAt + 1))
        {
            string Get(int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
            if (Get(name).Length == 0) continue;
            if (currency >= 0 && Get(currency) is { Length: > 0 } cur && cur != "AUD")
                throw new AdSpendApiException($"The Microsoft Advertising account is billed in {cur}. Spend is only imported in A$.");
            var day = DateOnly.TryParseExact(Get(date), ["yyyy-MM-dd", "M/d/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d : EngageRules.ParseDay(Get(date), true);
            if (day is null || !decimal.TryParse(Get(spend), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)) continue;
            list.Add(new AdSpendRow(day.Value, Get(name), amount,
                long.TryParse(Get(impressions).Replace(",", ""), out var im) ? im : null,
                long.TryParse(Get(clicks).Replace(",", ""), out var cl) ? cl : null));
        }
        return list;
    }

    // ---------- HTTP ----------

    private async Task<HttpResponseMessage> Send(HttpClient client, HttpRequestMessage request, string service, CancellationToken ct)
    {
        try { return await client.SendAsync(request, ct); }
        catch (HttpRequestException) { throw new AdSpendApiException($"Couldn't reach {service}."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new AdSpendApiException($"{service} took too long to answer."); }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, string service, Action<HttpRequestMessage> headers, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        headers(request);
        using var response = await Send(client, request, service, ct);
        return await Read(response, service, ct);
    }

    private async Task<JsonDocument> PostJsonAsync(string url, JsonObject body, Action<HttpRequestMessage> headers, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        headers(request);
        using var response = await Send(client, request, "Microsoft Advertising", ct);
        return await Read(response, "Microsoft Advertising", ct);
    }

    private static async Task<JsonDocument> Read(HttpResponseMessage response, string service, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new AdSpendApiException((int)response.StatusCode is 401 or 403
                ? $"{service} refused the credentials ({(int)response.StatusCode}). Check the token and account ID."
                : $"{service} answered {(int)response.StatusCode}.{ErrorText(text)}");
        try { return JsonDocument.Parse(text); }
        catch (JsonException) { throw new AdSpendApiException($"{service} sent an answer that couldn't be read."); }
    }

    private static string ErrorText(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var r = doc.RootElement;
            var message = r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? Str(e, "message")
                : Str(r, "message");
            return message.Length == 0 ? "" : " " + (message.Length > 200 ? message[..200] : message);
        }
        catch (JsonException) { return ""; }
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    private static decimal Dec(JsonElement e, string name) =>
        decimal.TryParse(Str(e, name), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : 0;

    private static long? LongOrNull(JsonElement e, string name) =>
        long.TryParse(Str(e, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null;
}
