using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>
/// Website visitor analytics settings (Support → Website chat → Privacy and tracking). Saved in the app, so a change
/// applies straight away.
/// </summary>
public static partial class VisitorSettings
{
    /// <summary>true (default) or false: count visits to the website through the chat script.</summary>
    public const string TrackingKey = "Chat:Website:Tracking";

    /// <summary>Kavanii's privacy policy, linked from the chat's privacy panel (https).</summary>
    public const string PrivacyUrlKey = "Chat:Website:PrivacyUrl";

    /// <summary>"pricing=/pricing,/plans; features=/features": the page groups the dashboard counts.</summary>
    public const string PageGroupsKey = "Web:PageGroups";

    /// <summary>
    /// Addresses that are never tracked even if someone adds them to the allowed websites (the Kavanii app). The return
    /// addresses Kavanii sends for billing (<c>Kavanii:ReturnUrls</c>) are always refused too.
    /// </summary>
    public const string AppOriginsKey = "Web:AppOrigins";

    public const string EventDaysKey = "Retention:Web:EventDays";
    public const string SessionMonthsKey = "Retention:Web:SessionMonths";
    public const string UnlinkedChatMonthsKey = "Retention:Chat:UnlinkedMonths";

    public const int DefaultEventDays = 90;
    public const int DefaultSessionMonths = 13;
    public const int DefaultUnlinkedChatMonths = 24;

    public const string DefaultPageGroups = "pricing=/pricing,/plans; features=/features; trial=/trial,/signup,/sign-up";

    public static readonly string[] Keys =
        [TrackingKey, PrivacyUrlKey, PageGroupsKey, AppOriginsKey, EventDaysKey, SessionMonthsKey, UnlinkedChatMonthsKey];

    public static bool TrackingOn(IConfiguration c) => c.GetValue(TrackingKey, true);

    public static string? PrivacyUrl(IConfiguration c) =>
        c[PrivacyUrlKey] is { Length: > 0 } v && Validate(PrivacyUrlKey, v.Trim()) is null ? v.Trim() : null;

    public static int EventDays(IConfiguration c) => Math.Clamp(c.GetValue(EventDaysKey, DefaultEventDays), 7, 400);

    public static int SessionMonths(IConfiguration c) => Math.Clamp(c.GetValue(SessionMonthsKey, DefaultSessionMonths), 1, 36);

    public static int UnlinkedChatMonths(IConfiguration c) =>
        Math.Clamp(c.GetValue(UnlinkedChatMonthsKey, DefaultUnlinkedChatMonths), 3, 120);

    /// <summary>Group name to path prefixes, from <see cref="PageGroupsKey"/> (or the default).</summary>
    public static IReadOnlyList<(string Group, string[] Prefixes)> PageGroups(IConfiguration c) =>
        ParsePageGroups(string.IsNullOrWhiteSpace(c[PageGroupsKey]) ? DefaultPageGroups : c[PageGroupsKey]!) ?? [];

    public static List<(string Group, string[] Prefixes)>? ParsePageGroups(string value)
    {
        var list = new List<(string, string[])>();
        foreach (var part in value.Split([';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) return null;
            var name = part[..eq].Trim().ToLowerInvariant();
            if (!GroupName().IsMatch(name)) return null;
            var prefixes = part[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (prefixes.Length == 0 || prefixes.Any(p => !p.StartsWith('/') || p.Length > 100 || p.Any(char.IsWhiteSpace))) return null;
            list.Add((name, prefixes));
        }
        return list.Count is > 0 and <= 10 ? list : null;
    }

    /// <summary>Checks one setting. Null when it's fine.</summary>
    public static string? Validate(string key, string value) => key switch
    {
        TrackingKey => value is "true" or "false" ? null : "Choose on or off.",
        PrivacyUrlKey => Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == "https" && value.Length <= 300 &&
                         !value.Any(char.IsWhiteSpace)
            ? null : "Enter the privacy policy's address, like https://kavanii.com.au/privacy (https).",
        PageGroupsKey => ParsePageGroups(value) is not null ? null
            : "Write each group as name=/path,/other-path and separate groups with ; (for example pricing=/pricing; features=/features).",
        AppOriginsKey => value.Split([',', '\n', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .All(o => Uri.TryCreate(o, UriKind.Absolute, out var a) && a.AbsolutePath is "/" or "")
            ? null : "Enter the start of each address only, like https://app.kavanii.com.au.",
        EventDaysKey => int.TryParse(value, out var d) && d is >= 7 and <= 400 ? null : "Keep page views for 7 to 400 days.",
        SessionMonthsKey => int.TryParse(value, out var m) && m is >= 1 and <= 36 ? null : "Keep visits for 1 to 36 months.",
        UnlinkedChatMonthsKey => int.TryParse(value, out var c) && c is >= 3 and <= 120 ? null
            : "Keep chats that didn't become a lead for 3 to 120 months.",
        _ => "This setting can't be changed here.",
    };

    [GeneratedRegex("^[a-z][a-z0-9-]{0,19}$")]
    private static partial Regex GroupName();
}

/// <summary>Plain rules for what a visit may record. Deterministic, so they're easy to test.</summary>
public static partial class VisitorRules
{
    public const int MaxEventsPerPost = 25;
    public const int MaxBodyBytes = 32 * 1024;
    public const int MaxEngagedSeconds = 3600;
    public const int HeartbeatCap = 30;

    /// <summary>More page views than this within <see cref="BotWindow"/> of a visit starting marks it as a bot.</summary>
    public const int BotPageViews = 50;

    public static readonly TimeSpan BotWindow = TimeSpan.FromMinutes(2);

    public static bool ValidKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>
    /// May a page on this origin send visits? Tracking must be on, the origin must be one of the websites allowed to run
    /// the chat, and it must never be the Kavanii app (its return addresses or <see cref="VisitorSettings.AppOriginsKey"/>).
    /// </summary>
    public static bool OriginAllowed(IConfiguration c, string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin) || !VisitorSettings.TrackingOn(c)) return false;
        var o = origin.Trim().TrimEnd('/');
        if (!WebsiteChat.OriginAllowed(c, o)) return false;
        return !AppOrigins(c).Contains(o, StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> AppOrigins(IConfiguration c)
    {
        foreach (var value in new[] { c[VisitorSettings.AppOriginsKey], c["Kavanii:ReturnUrls"], c["Kavanii:BaseUrl"] })
            foreach (var part in (value ?? "").Split([',', '\n', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                if (Uri.TryCreate(part, UriKind.Absolute, out var u)) yield return u.GetLeftPart(UriPartial.Authority);
    }

    // ---------- Browsers ----------

    /// <summary>Crawlers, scripts and headless browsers: nothing they send is kept.</summary>
    public static bool IsBot(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) || BotAgent().IsMatch(userAgent);

    /// <summary>desktop, mobile or tablet; the OS family; the browser family. The user agent itself is never kept.</summary>
    public static (string Device, string? Os, string? Browser) Describe(string? userAgent)
    {
        var ua = userAgent ?? "";
        var device = Regex.IsMatch(ua, @"iPad|Tablet|PlayBook|Silk|Android(?!.*Mobile)", RegexOptions.IgnoreCase) ? "tablet"
            : Regex.IsMatch(ua, @"Mobi|iPhone|iPod|Android.*Mobile|Windows Phone", RegexOptions.IgnoreCase) ? "mobile"
            : "desktop";
        string? os = ua switch
        {
            _ when ua.Contains("Windows", StringComparison.OrdinalIgnoreCase) => "Windows",
            _ when ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal) ||
                   ua.Contains("iPod", StringComparison.Ordinal) => "iOS",
            _ when ua.Contains("Android", StringComparison.OrdinalIgnoreCase) => "Android",
            _ when ua.Contains("CrOS", StringComparison.Ordinal) => "ChromeOS",
            _ when ua.Contains("Mac OS X", StringComparison.Ordinal) || ua.Contains("Macintosh", StringComparison.Ordinal) => "macOS",
            _ when ua.Contains("Linux", StringComparison.OrdinalIgnoreCase) => "Linux",
            _ => null,
        };
        string? browser = ua switch
        {
            _ when ua.Contains("Edg/", StringComparison.Ordinal) || ua.Contains("EdgA/", StringComparison.Ordinal) ||
                   ua.Contains("EdgiOS/", StringComparison.Ordinal) => "Edge",
            _ when ua.Contains("OPR/", StringComparison.Ordinal) => "Opera",
            _ when ua.Contains("SamsungBrowser/", StringComparison.Ordinal) => "Samsung",
            _ when ua.Contains("Firefox/", StringComparison.Ordinal) || ua.Contains("FxiOS/", StringComparison.Ordinal) => "Firefox",
            _ when ua.Contains("Chrome/", StringComparison.Ordinal) || ua.Contains("CriOS/", StringComparison.Ordinal) => "Chrome",
            _ when ua.Contains("Safari/", StringComparison.Ordinal) => "Safari",
            _ => null,
        };
        return (device, os, browser);
    }

    // ---------- Addresses ----------

    /// <summary>
    /// A page address reduced to what may be kept: the path (segments that look like an email removed) and the UTM tags.
    /// Every other query parameter (search terms, tokens, email addresses) is dropped. A Google Ads click id with no UTM
    /// medium counts as paid search from Google.
    /// </summary>
    public static PageAddress Page(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return new PageAddress(null, null, null, null, null, null);
        var text = url.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) && !Uri.TryCreate(new Uri("https://site.invalid"), text, out u))
            return new PageAddress(null, null, null, null, null, null);
        var path = u.AbsolutePath;
        if (path.Length > 1) path = path.TrimEnd('/');
        path = string.Join('/', path.Split('/').Select(seg =>
            Uri.UnescapeDataString(seg).Contains('@') ? "[removed]" : seg));
        if (path.Length == 0) path = "/";
        var query = ParseQuery(u.Query);
        string? Q(string name, int max) => query.TryGetValue(name, out var v) && v.Trim().Length > 0 ? Cut(v.Trim(), max) : null;
        var source = Q("utm_source", 100)?.ToLowerInvariant();
        var medium = Q("utm_medium", 100)?.ToLowerInvariant();
        if (medium is null && query.ContainsKey("gclid"))
        {
            medium = "cpc";
            source ??= "google";
        }
        return new PageAddress(Cut(path, 300), source, medium, Q("utm_campaign", 200), Q("utm_term", 200), Q("utm_content", 200),
            Q("gclid", 200), Q("fbclid", 300));
    }

    /// <summary>The referring site's host, or null when there's none or it's the same website (an internal link).</summary>
    public static string? ReferrerHost(string? referrer, string? origin)
    {
        if (string.IsNullOrWhiteSpace(referrer) || !Uri.TryCreate(referrer.Trim(), UriKind.Absolute, out var r) ||
            r.Scheme is not ("http" or "https")) return null;
        var host = r.Host.ToLowerInvariant();
        if (origin is not null && Uri.TryCreate(origin, UriKind.Absolute, out var o) &&
            string.Equals(o.Host, host, StringComparison.OrdinalIgnoreCase)) return null;
        return Cut(host, 200);
    }

    /// <summary>The page group a path is in (from the settings), or null.</summary>
    public static string? GroupOf(string? path, IReadOnlyList<(string Group, string[] Prefixes)> groups)
    {
        if (path is null) return null;
        foreach (var (group, prefixes) in groups)
            foreach (var p in prefixes)
                if (path.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(p.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                    return group;
        return null;
    }

    /// <summary>A page title as kept: email addresses removed, 200 characters at most.</summary>
    public static string? Title(string? title) =>
        string.IsNullOrWhiteSpace(title) ? null : Cut(Email().Replace(title.Trim(), "[removed]"), 200);

    public static string? TimeZone(string? zone) =>
        zone is not null && zone.Length <= 50 && Zone().IsMatch(zone) ? zone : null;

    // ---------- Location ----------

    /// <summary>
    /// Country, region and city from the location headers Vercel's edge adds to every request. Read only when the app
    /// trusts Vercel (<see cref="VercelClientIpMiddleware.TrustKey"/>), so nobody can set them on a direct call. The IP
    /// address itself is never read here or stored.
    /// </summary>
    public static (string? Country, string? Region, string? City) Location(HttpRequest request, IConfiguration c)
    {
        if (!VercelClientIpMiddleware.Trusted(c)) return (null, null, null);
        var country = request.Headers["x-vercel-ip-country"].ToString().Trim().ToUpperInvariant();
        var region = request.Headers["x-vercel-ip-country-region"].ToString().Trim().ToUpperInvariant();
        var city = Uri.UnescapeDataString(request.Headers["x-vercel-ip-city"].ToString().Trim());
        return (country.Length == 2 && country.All(char.IsAsciiLetter) ? country : null,
            region.Length is >= 1 and <= 10 && region.All(char.IsAsciiLetterOrDigit) ? region : null,
            city.Length is >= 1 and <= 100 && !city.Any(char.IsControl) ? city : null);
    }

    /// <summary>The Australian states and territories, for the map.</summary>
    public static readonly string[] AustralianRegions = ["NSW", "VIC", "QLD", "SA", "WA", "TAS", "NT", "ACT"];

    // ---------- Helpers ----------

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString((eq < 0 ? pair : pair[..eq]).Replace('+', ' '));
            var value = eq < 0 ? "" : Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' '));
            result.TryAdd(key, value);
        }
        return result;
    }

    internal static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    [GeneratedRegex("^[A-Za-z0-9_-]{16,40}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"bot\b|bot/|crawl|spider|slurp|headless|lighthouse|pagespeed|python|curl/|wget|httpclient|java/|go-http|okhttp|phantomjs|selenium|puppeteer|playwright|facebookexternalhit|preview|monitor|uptime|scan",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BotAgent();

    [GeneratedRegex(@"[^\s@<>()]+@[^\s@<>()]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"^[A-Za-z_]+(/[A-Za-z0-9_+\-]+){0,2}$")]
    private static partial Regex Zone();
}

/// <summary>A page address as kept: path and UTM tags only.</summary>
/// <param name="Gclid">Google Ads click id, kept so a trial or paying practice can be reported back to Google Ads.</param>
/// <param name="Fbclid">Meta click id, kept for the same reason (sent to Meta as fbc).</param>
public sealed record PageAddress(string? Path, string? UtmSource, string? UtmMedium, string? UtmCampaign, string? UtmTerm,
    string? UtmContent, string? Gclid = null, string? Fbclid = null)
{
    public bool HasUtm => UtmSource is not null || UtmMedium is not null || UtmCampaign is not null;

    /// <summary>The attribution channel, with the referrer for visits without UTM tags.</summary>
    public string Channel(string? referrerHost) =>
        LeadQualification.ChannelFor(UtmSource, UtmMedium, referrerHost is null ? null : "https://" + referrerHost);
}
