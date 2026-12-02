using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Customers;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One fetched page (any status; the body is empty for non-2xx answers). Status 0 is never returned.</summary>
public sealed record WebPage(Uri Url, int Status, string? ContentType, string Body);

/// <summary>The URL (or a redirect, or the address it resolves to) isn't one we may read: not http(s), or private.</summary>
public sealed class WebFetchBlockedException(string message) : Exception(message);

/// <summary>Reads one page from the public web. Injectable so tests never touch the internet.</summary>
public interface IWebPageFetcher
{
    /// <summary>Fetches <paramref name="url"/>, following redirects (each hop re-checked). Throws <see cref="WebFetchBlockedException"/> when blocked.</summary>
    Task<WebPage> FetchAsync(Uri url, CancellationToken ct);
}

/// <summary>Resolves a host name to its addresses (DNS). Injectable for tests.</summary>
public interface IHostAddressResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

public sealed class DnsHostAddressResolver : IHostAddressResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>SSRF rules: only http and https on the standard ports, and never private, loopback, link-local or reserved addresses.</summary>
public static class UrlSafety
{
    /// <summary>Why the URL itself can't be fetched (before DNS), or null when it may be.</summary>
    public static string? CheckUrl(Uri url)
    {
        if (!url.IsAbsoluteUri) return "Only full web addresses can be read.";
        if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) return "Only http and https web addresses can be read.";
        if (!string.IsNullOrEmpty(url.UserInfo)) return "Web addresses with a user name or password aren't read.";
        if (!url.IsDefaultPort && url.Port is not (80 or 443)) return "Only standard web ports (80 and 443) are read.";
        if (url.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
            return IPAddress.TryParse(url.Host.Trim('[', ']'), out var ip) && !IsBlocked(ip)
                ? null
                : "That web address points to a private network.";
        var host = url.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (url.HostNameType != UriHostNameType.Dns || !host.Contains('.') || host == "localhost" ||
            host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal") || host.EndsWith(".lan") ||
            host.EndsWith(".home.arpa"))
            return "That web address points to a private network.";
        return null;
    }

    /// <summary>True for addresses we must never connect to: private, loopback, link-local, carrier-grade NAT, multicast, documentation, reserved.</summary>
    public static bool IsBlocked(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] switch
            {
                0 or 10 or 127 => true,
                100 => b[1] is >= 64 and <= 127, // 100.64.0.0/10 carrier-grade NAT
                169 => b[1] == 254, // link-local (cloud metadata lives here)
                172 => b[1] is >= 16 and <= 31,
                192 => (b[1] == 168) || (b[1] == 0 && b[2] is 0 or 2) || (b[1] == 88 && b[2] == 99),
                198 => b[1] is 18 or 19 || (b[1] == 51 && b[2] == 100),
                203 => b[1] == 0 && b[2] == 113,
                >= 224 => true, // multicast, reserved, broadcast
                _ => false,
            };
        }
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return true;
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return true;
        if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo) return true;
        var v6 = ip.GetAddressBytes();
        if ((v6[0] & 0xFE) == 0xFC) return true; // fc00::/7 unique local
        if (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0D && v6[3] == 0xB8) return true; // 2001:db8::/32 documentation
        if (v6[0] == 0x20 && v6[1] == 0x02) return IsBlocked(new IPAddress(v6[2..6])); // 6to4 carries an IPv4 address
        if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B) return IsBlocked(new IPAddress(v6[12..16])); // NAT64
        if (v6.Take(12).All(x => x == 0)) return true; // IPv4-compatible and other ::/96 forms
        return (v6[0] & 0xE0) != 0x20; // only 2000::/3 is global unicast
    }
}

/// <summary>
/// Reads public web pages safely: http(s) only, every hop (including each redirect) checked against private and
/// reserved addresses before it's requested, and again at connect time (so DNS can't be switched under us); at most
/// <see cref="MaxRedirects"/> redirects, <see cref="MaxBytes"/> bytes and <see cref="PageTimeout"/> per page.
/// </summary>
public sealed class SafeWebPageFetcher(IHttpClientFactory http, IHostAddressResolver resolver) : IWebPageFetcher
{
    public const int MaxRedirects = 4;
    public const int MaxBytes = 512 * 1024;
    public static readonly TimeSpan PageTimeout = TimeSpan.FromSeconds(10);
    public const string UserAgent = "KavaniiBot/1.0 (contact finder; respects robots.txt)";

    public async Task<WebPage> FetchAsync(Uri url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PageTimeout);
        var client = http.CreateClient(MarketingSetup.WebHttpClient);
        var current = url;
        for (var hop = 0; ; hop++)
        {
            await CheckAsync(current, timeout.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            request.Headers.TryAddWithoutValidation("Accept", "text/html,text/plain;q=0.9,*/*;q=0.1");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            var status = (int)response.StatusCode;
            if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
            {
                if (hop >= MaxRedirects) throw new WebFetchBlockedException("The site redirected too many times.");
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
                continue;
            }
            var type = response.Content.Headers.ContentType?.MediaType;
            if (status is < 200 or > 299 || type is not null && !type.StartsWith("text/") && type != "application/xhtml+xml")
                return new WebPage(current, status, type, "");
            return new WebPage(current, status, type, await ReadLimitedAsync(response.Content, timeout.Token));
        }
    }

    private async Task CheckAsync(Uri url, CancellationToken ct)
    {
        if (UrlSafety.CheckUrl(url) is { } reason) throw new WebFetchBlockedException(reason);
        if (IPAddress.TryParse(url.Host.Trim('[', ']'), out _)) return;
        IPAddress[] addresses;
        try { addresses = await resolver.ResolveAsync(url.IdnHost, ct); }
        catch (SocketException) { throw new HttpRequestException("The site's address couldn't be found."); }
        if (addresses.Length == 0) throw new HttpRequestException("The site's address couldn't be found.");
        if (addresses.Any(UrlSafety.IsBlocked)) throw new WebFetchBlockedException("That web address points to a private network.");
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxBytes];
        var total = 0;
        while (total < MaxBytes)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, MaxBytes - total), ct);
            if (read == 0) break;
            total += read;
        }
        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    /// <summary>The production handler: no automatic redirects, no proxy, and a connect-time address check.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        MaxResponseHeadersLength = 64,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0 || addresses.Any(UrlSafety.IsBlocked))
                throw new WebFetchBlockedException("That web address points to a private network.");
            var address = addresses[0];
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}

/// <summary>What the contact finder found on a practice's own website.</summary>
public sealed record ContactFindResult(string Outcome, string Note, IReadOnlyList<string> Emails,
    IReadOnlyList<string> Phones, IReadOnlyList<string> PagesRead)
{
    /// <summary>The best email: one on the site's own domain if there is one, else the first published.</summary>
    public string? BestEmail(string? website)
    {
        var domain = MarketingRules.Domain(website);
        return Emails.FirstOrDefault(e => domain is not null && e.EndsWith("@" + domain)) ?? Emails.FirstOrDefault();
    }

    public string? BestPhone => Phones.FirstOrDefault();
}

/// <summary>
/// Finds the contact details a practice publishes on its own website: reads the home page and up to four contact or
/// about pages on the same site (five pages at most), honouring robots.txt, and keeps only email addresses and
/// Australian phone numbers that appear on those pages. Nothing is guessed.
/// </summary>
public sealed partial class ContactFinder(IWebPageFetcher fetcher)
{
    public const int MaxExtraPages = 4;
    public const string RobotsAgent = "kavaniibot";

    public async Task<ContactFindResult> FindAsync(string? website, CancellationToken ct)
    {
        var pages = new List<string>();
        if (string.IsNullOrWhiteSpace(website)) return Result(ContactCheckOutcomes.NoWebsite, "There's no website to check.");
        var text = website.Trim();
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var home)) return Result(ContactCheckOutcomes.Failed, "The website address isn't valid.");
        if (UrlSafety.CheckUrl(home) is { } bad) return Result(ContactCheckOutcomes.Blocked, bad);

        try
        {
            var robots = await RobotsAsync(home, ct);
            if (robots is null)
                return Result(ContactCheckOutcomes.Blocked, "The site's robots.txt couldn't be read, so we didn't read the site.");
            if (!robots.Allows(home.PathAndQuery))
                return Result(ContactCheckOutcomes.Blocked, "The site's robots.txt asks robots not to read it.");

            var first = await fetcher.FetchAsync(home, ct);
            if (first.Status is < 200 or > 299 || first.Body.Length == 0)
                return Result(ContactCheckOutcomes.Failed, $"The home page couldn't be read (status {first.Status}).");
            pages.Add(first.Url.AbsoluteUri);
            var bodies = new List<string> { first.Body };
            var site = SiteKey(first.Url);

            foreach (var link in ContactLinks(first.Body, first.Url, site))
            {
                if (pages.Count > MaxExtraPages) break;
                if (pages.Contains(link.AbsoluteUri) || !robots.Allows(link.PathAndQuery)) continue;
                try
                {
                    var page = await fetcher.FetchAsync(link, ct);
                    if (SiteKey(page.Url) != site || page.Status is < 200 or > 299 || page.Body.Length == 0) continue;
                    pages.Add(page.Url.AbsoluteUri);
                    bodies.Add(page.Body);
                }
                catch (WebFetchBlockedException) { }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            }

            var emails = bodies.SelectMany(ExtractEmails).Distinct().ToList();
            var phones = new List<string>();
            var seen = new HashSet<string>();
            foreach (var p in bodies.SelectMany(ExtractPhones))
                if (seen.Add(PhoneNumbers.Normalise(p)!)) phones.Add(p);
            var outcome = emails.Count + phones.Count > 0 ? ContactCheckOutcomes.Found : ContactCheckOutcomes.NothingFound;
            var note = outcome == ContactCheckOutcomes.Found
                ? $"Read {pages.Count} page{(pages.Count == 1 ? "" : "s")}: found {emails.Count} email{(emails.Count == 1 ? "" : "s")} and {phones.Count} phone number{(phones.Count == 1 ? "" : "s")}."
                : $"Read {pages.Count} page{(pages.Count == 1 ? "" : "s")}: no published email or Australian phone number.";
            return new ContactFindResult(outcome, note, emails, phones, pages);
        }
        catch (WebFetchBlockedException e) { return Result(ContactCheckOutcomes.Blocked, e.Message); }
        catch (HttpRequestException) { return Result(ContactCheckOutcomes.Failed, "The website couldn't be reached."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(ContactCheckOutcomes.Failed, "The website took too long to answer.");
        }

        ContactFindResult Result(string outcome, string note) => new(outcome, note, [], [], pages);
    }

    /// <summary>The site's robots rules: null when robots.txt couldn't be reached (then nothing is read), allow-all when it doesn't exist.</summary>
    private async Task<RobotsRules?> RobotsAsync(Uri home, CancellationToken ct)
    {
        WebPage robots;
        try { robots = await fetcher.FetchAsync(new Uri(home, "/robots.txt"), ct); }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return null; }
        // RFC 9309: a 4xx answer means there are no rules; a 5xx answer means assume everything is disallowed.
        if (robots.Status is >= 400 and < 500) return RobotsRules.AllowAll;
        if (robots.Status is < 200 or > 299) return null;
        return RobotsRules.Parse(robots.Body, RobotsAgent);
    }

    private static string SiteKey(Uri url)
    {
        var host = url.IdnHost.ToLowerInvariant();
        return host.StartsWith("www.") ? host[4..] : host;
    }

    private static readonly string[] SkipExtensions = [".pdf", ".jpg", ".jpeg", ".png", ".gif", ".svg", ".webp", ".zip", ".doc", ".docx", ".mp4", ".css", ".js", ".xml", ".ico"];

    /// <summary>Same-site links that look like contact or about pages, best first.</summary>
    public static IEnumerable<Uri> ContactLinks(string html, Uri baseUrl, string site)
    {
        var found = new List<(Uri Url, int Rank)>();
        foreach (Match m in AnchorRegex().Matches(html))
        {
            var href = WebUtility.HtmlDecode(m.Groups["href"].Value).Trim();
            if (href.Length == 0 || href.StartsWith('#') || href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) || href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!Uri.TryCreate(baseUrl, href, out var url) || url.Scheme is not ("http" or "https")) continue;
            if (SiteKey(url) != site) continue;
            var path = url.AbsolutePath.ToLowerInvariant();
            if (SkipExtensions.Any(path.EndsWith)) continue;
            var label = (path + " " + StripTags(m.Groups["text"].Value)).ToLowerInvariant();
            var rank = label.Contains("contact") ? 3 : label.Contains("about") ? 2
                : label.Contains("team") || label.Contains("location") || label.Contains("find-us") || label.Contains("find us") ? 1 : 0;
            if (rank == 0) continue;
            var clean = new UriBuilder(url) { Fragment = "" }.Uri;
            if (clean.AbsoluteUri.TrimEnd('/') == baseUrl.AbsoluteUri.TrimEnd('/')) continue;
            if (found.All(f => f.Url.AbsoluteUri != clean.AbsoluteUri)) found.Add((clean, rank));
        }
        return found.OrderByDescending(f => f.Rank).ThenBy(f => f.Url.AbsoluteUri.Length).Select(f => f.Url).Take(MaxExtraPages);
    }

    private static readonly string[] IgnoredEmailDomains =
        ["example.com", "example.com.au", "example.org", "sentry.io", "wixpress.com", "sentry-next.wixpress.com", "domain.com", "email.com", "yourdomain.com"];

    private static readonly string[] FileEndings = [".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".css", ".js"];

    /// <summary>Email addresses published on the page (mailto links and visible text). Lower case, no duplicates.</summary>
    public static IEnumerable<string> ExtractEmails(string html)
    {
        var candidates = new List<string>();
        foreach (Match m in MailtoRegex().Matches(html))
            candidates.Add(Uri.UnescapeDataString(WebUtility.HtmlDecode(m.Groups[1].Value)));
        foreach (Match m in EmailRegex().Matches(VisibleText(html))) candidates.Add(m.Value);
        return candidates.Select(e => e.Trim().Trim('.').ToLowerInvariant())
            .Where(e => EmailRegex().IsMatch(e) && EmailRegex().Match(e).Value.Length == e.Length)
            .Where(e => !FileEndings.Any(e.EndsWith) && !IgnoredEmailDomains.Contains(e[(e.IndexOf('@') + 1)..]))
            .Distinct();
    }

    /// <summary>Australian phone numbers published on the page (tel: links first, then visible text), as written.</summary>
    public static IEnumerable<string> ExtractPhones(string html)
    {
        var candidates = new List<string>();
        foreach (Match m in TelRegex().Matches(html)) candidates.Add(Uri.UnescapeDataString(WebUtility.HtmlDecode(m.Groups[1].Value)));
        foreach (Match m in AuPhoneRegex().Matches(VisibleText(html))) candidates.Add(m.Value);
        foreach (var c in candidates)
        {
            var text = WhiteSpace().Replace(c.Trim(), " ");
            if (IsAustralian(PhoneNumbers.Normalise(text))) yield return text;
        }
    }

    /// <summary>A normalised Australian landline, mobile, or 1300/1800 number.</summary>
    public static bool IsAustralian(string? digits) =>
        digits is { Length: 10 } && (digits[0] == '0' && digits[1] is '2' or '3' or '4' or '7' or '8' ||
                                     digits.StartsWith("1300") || digits.StartsWith("1800"));

    private static string VisibleText(string html) =>
        WebUtility.HtmlDecode(StripTags(ScriptOrStyle().Replace(html, " ")));

    private static string StripTags(string html) => Tags().Replace(html, " ");

    [GeneratedRegex(@"<a\b[^>]*?\bhref\s*=\s*[""'](?<href>[^""']*)[""'][^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex AnchorRegex();

    [GeneratedRegex(@"href\s*=\s*[""']\s*mailto:([^""'?>\s]+)", RegexOptions.IgnoreCase, 2000)]
    private static partial Regex MailtoRegex();

    [GeneratedRegex(@"href\s*=\s*[""']\s*tel:([^""'>]+)", RegexOptions.IgnoreCase, 2000)]
    private static partial Regex TelRegex();

    [GeneratedRegex(@"[a-z0-9][a-z0-9._%+\-]{0,63}@[a-z0-9](?:[a-z0-9\-]{0,62}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9\-]{0,62}[a-z0-9])?)*\.[a-z]{2,24}", RegexOptions.IgnoreCase, 2000)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<![\d+])(?:(?:\+61|\(?0)[\s.\-]?\(?[2378]\)?[\s.\-]?\d{4}[\s.\-]?\d{4}|(?:\+61[\s.\-]?|0)4\d{2}[\s.\-]?\d{3}[\s.\-]?\d{3}|1[38]00[\s.\-]?\d{3}[\s.\-]?\d{3})(?!\d)", RegexOptions.None, 2000)]
    private static partial Regex AuPhoneRegex();

    [GeneratedRegex(@"<(script|style|noscript)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 2000)]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.None, 2000)]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();
}

/// <summary>robots.txt rules for one user agent (RFC 9309): longest matching rule wins, Allow wins a tie; * and $ supported.</summary>
public sealed class RobotsRules
{
    private readonly List<(bool Allow, string Pattern)> _rules;

    private RobotsRules(List<(bool, string)> rules) => _rules = rules;

    public static RobotsRules AllowAll { get; } = new([]);

    public static RobotsRules Parse(string text, string agent)
    {
        var groups = new List<(List<string> Agents, List<(bool, string)> Rules)>();
        (List<string> Agents, List<(bool, string)> Rules)? current = null;
        var lastWasAgent = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (current is null || !lastWasAgent)
                {
                    current = ([], []);
                    groups.Add(current.Value);
                }
                current.Value.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            if (current is null) continue;
            if (key == "disallow" && value.Length > 0) current.Value.Rules.Add((false, value));
            else if (key == "allow" && value.Length > 0) current.Value.Rules.Add((true, value));
        }
        var mine = groups.Where(g => g.Agents.Any(a => a != "*" && agent.StartsWith(a))).SelectMany(g => g.Rules).ToList();
        if (mine.Count == 0 && !groups.Any(g => g.Agents.Any(a => a != "*" && agent.StartsWith(a))))
            mine = groups.Where(g => g.Agents.Contains("*")).SelectMany(g => g.Rules).ToList();
        return new RobotsRules(mine);
    }

    public bool Allows(string pathAndQuery)
    {
        var path = string.IsNullOrEmpty(pathAndQuery) ? "/" : pathAndQuery;
        (bool Allow, int Length)? best = null;
        foreach (var (allow, pattern) in _rules)
        {
            if (!Matches(pattern, path)) continue;
            if (best is null || pattern.Length > best.Value.Length || pattern.Length == best.Value.Length && allow)
                best = (allow, pattern.Length);
        }
        return best?.Allow ?? true;
    }

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var body = anchored ? pattern[..^1] : pattern;
        var regex = "^" + string.Join(".*", body.Split('*').Select(Regex.Escape)) + (anchored ? "$" : "");
        return Regex.IsMatch(path, regex, RegexOptions.None, TimeSpan.FromMilliseconds(200));
    }
}
