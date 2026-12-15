using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Settings for the SEO agent's crawler (all optional):
/// Seo:SampleMode (false; true serves a built-in demo site instead of the internet, and marks everything "sample"),
/// Seo:MaxPages (200, 1 to 500), Seo:DelayMs (750, between requests), Seo:TimeoutSeconds (10, per request),
/// Seo:MaxBytes (2000000, per response), Seo:MaxRedirects (5), Seo:UserAgent.
/// </summary>
public sealed class SeoOptions
{
    public const string HttpClientName = "marketing-seo";
    public const string DefaultUserAgent = "KavaniiSeoAudit/1.0 (+advise-only site audit)";

    public bool SampleMode { get; init; }
    public int MaxPages { get; init; } = DefaultMaxPages;
    public const int DefaultMaxPages = 200;
    public int DelayMs { get; init; } = 750;
    public int TimeoutSeconds { get; init; } = 10;
    public int MaxBytes { get; init; } = 2_000_000;
    public int MaxRedirects { get; init; } = 5;
    public string UserAgent { get; init; } = DefaultUserAgent;

    /// <summary>The robots.txt token we answer to (also matched by "*" groups).</summary>
    public const string RobotsToken = "kavaniiseoaudit";

    public static SeoOptions From(IConfiguration c) => new()
    {
        SampleMode = c.GetValue("Seo:SampleMode", false),
        MaxPages = Math.Clamp(c.GetValue("Seo:MaxPages", DefaultMaxPages), 1, 500),
        DelayMs = Math.Clamp(c.GetValue("Seo:DelayMs", 750), 0, 30_000),
        TimeoutSeconds = Math.Clamp(c.GetValue("Seo:TimeoutSeconds", 10), 1, 60),
        MaxBytes = Math.Clamp(c.GetValue("Seo:MaxBytes", 2_000_000), 10_000, 20_000_000),
        MaxRedirects = Math.Clamp(c.GetValue("Seo:MaxRedirects", 5), 0, 10),
        UserAgent = string.IsNullOrWhiteSpace(c["Seo:UserAgent"]) ? DefaultUserAgent : c["Seo:UserAgent"]!.Trim(),
    };
}

/// <summary>One HTTP response, one hop (redirects are not followed here).</summary>
public sealed record SeoHttpResponse(int StatusCode, string? Location, string? ContentType, string Body,
    string? XRobotsTag = null, bool Truncated = false);

/// <summary>
/// Sends one GET without following redirects. The real one goes to the internet (guarded at connect time too); tests
/// and sample mode swap in a fake site.
/// </summary>
public interface ISeoHttp
{
    Task<SeoHttpResponse> GetAsync(Uri url, CancellationToken ct);
}

/// <summary>Resolves a host name to addresses, so the guard can refuse private ones. Tests swap it.</summary>
public interface ISeoHostResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

public sealed class DnsSeoHostResolver : ISeoHostResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}

/// <summary>
/// The SSRF guard: only http(s) on the usual ports, no credentials in the URL, and only public addresses (no
/// private, loopback, link-local, carrier-grade NAT, multicast, documentation or other reserved ranges, IPv4 or IPv6).
/// </summary>
public static class SeoUrlGuard
{
    /// <summary>Why the URL itself isn't allowed (before any lookup), or null.</summary>
    public static string? CheckUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return "It isn't a full web address.";
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return "Only http and https addresses are allowed.";
        if (!string.IsNullOrEmpty(uri.UserInfo)) return "Addresses with a user name or password aren't allowed.";
        if (!uri.IsDefaultPort) return "Only the standard web ports (80 and 443) are allowed.";
        if (string.IsNullOrWhiteSpace(uri.IdnHost)) return "It has no host name.";
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 &&
            IPAddress.TryParse(uri.IdnHost.Trim('[', ']'), out var ip) && IsBlocked(ip))
            return "That address is private or reserved.";
        var host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal"))
            return "That address is private or reserved.";
        return null;
    }

    /// <summary>Checks the URL and every address its host resolves to. Null when it's safe to fetch.</summary>
    public static async Task<string?> CheckAsync(Uri uri, ISeoHostResolver resolver, CancellationToken ct)
    {
        if (CheckUri(uri) is { } problem) return problem;
        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6) return null;
        IPAddress[] addresses;
        try { addresses = await resolver.ResolveAsync(uri.IdnHost, ct); }
        catch (SocketException) { return "That host name couldn't be found."; }
        if (addresses.Length == 0) return "That host name couldn't be found.";
        return addresses.Any(IsBlocked) ? "That address is private or reserved." : null;
    }

    public static bool IsBlocked(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] switch
            {
                0 or 10 or 127 => true,
                100 => b[1] >= 64 && b[1] <= 127, // 100.64.0.0/10 carrier-grade NAT
                169 => b[1] == 254, // link-local (cloud metadata)
                172 => b[1] >= 16 && b[1] <= 31,
                192 => (b[1] == 168) || (b[1] == 0 && (b[2] == 0 || b[2] == 2)) || (b[1] == 88 && b[2] == 99),
                198 => b[1] is 18 or 19 || (b[1] == 51 && b[2] == 100),
                203 => b[1] == 0 && b[2] == 113,
                >= 224 => true, // multicast, reserved, broadcast
                _ => false,
            };
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)) return true;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6Teredo) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 unique local
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return true; // 2001:db8::/32 documentation
            if (b[0] == 0x20 && b[1] == 0x02) return true; // 6to4 can wrap private IPv4
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B) return true; // 64:ff9b::/96 NAT64
            if (b.Take(12).All(x => x == 0)) return true; // ::/96 IPv4-compatible and unspecified
            if (b[0] == 0x01 && b[1] == 0x00 && b.Skip(2).Take(6).All(x => x == 0)) return true; // 100::/64 discard
            return (b[0] & 0xE0) != 0x20; // only 2000::/3 is global unicast
        }
        return true;
    }
}

/// <summary>What fetching a URL (following redirects, each hop checked) gave.</summary>
public sealed record SeoFetchResult(Uri RequestedUrl, Uri FinalUrl, int StatusCode, string? ContentType, string Body,
    string? XRobotsTag, IReadOnlyList<string> Redirects, string? Blocked, string? Error)
{
    public bool Ok => Blocked is null && Error is null;

    public bool IsHtml => ContentType is null || ContentType.Contains("html", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Fetches pages for the audit and backlink checks: guard on every hop, capped redirects and size.</summary>
public sealed class SeoFetcher(ISeoHttp http, ISeoHostResolver resolver, SeoOptions options)
{
    public bool IsSample => options.SampleMode;

    public SeoOptions Options => options;

    public const string RedirectLoopError = "It redirects in a loop.";

    /// <summary>
    /// Fetches <paramref name="url"/>, following redirects (each hop checked by the guard). With
    /// <paramref name="stayOnSite"/>, a redirect to another site isn't followed: the result's final URL is that address.
    /// </summary>
    public async Task<SeoFetchResult> FetchAsync(Uri url, CancellationToken ct, string? stayOnSite = null)
    {
        var redirects = new List<string>();
        var current = url;
        for (var hop = 0; ; hop++)
        {
            // Sample mode never leaves the server, so there's nothing to resolve; the URL rules still apply.
            var blocked = options.SampleMode ? SeoUrlGuard.CheckUri(current) : await SeoUrlGuard.CheckAsync(current, resolver, ct);
            if (blocked is not null)
                return new SeoFetchResult(url, current, 0, null, "", null, redirects,
                    hop == 0 ? blocked : $"It redirects to {current}, which we won't visit: {blocked}", null);
            SeoHttpResponse response;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
                response = await http.GetAsync(current, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Failed(url, current, redirects, "It took too long to answer.");
            }
            catch (HttpRequestException e) when (e.InnerException is SeoBlockedException b)
            {
                return new SeoFetchResult(url, current, 0, null, "", null, redirects, b.Message, null);
            }
            catch (HttpRequestException)
            {
                return Failed(url, current, redirects, "It couldn't be reached.");
            }

            if (response.StatusCode is >= 300 and < 400 && response.Location is { } location)
            {
                if (!Uri.TryCreate(current, location, out var next))
                    return Failed(url, current, redirects, "It redirects to an address that isn't valid.");
                if (next.ToString() == url.ToString() || redirects.Contains(next.ToString()))
                {
                    redirects.Add(next.ToString());
                    return Failed(url, next, redirects, RedirectLoopError);
                }
                redirects.Add(next.ToString());
                if (stayOnSite is not null && !SeoCrawler.SameSite(next, stayOnSite))
                    return new SeoFetchResult(url, next, response.StatusCode, response.ContentType, "", null, redirects, null, null);
                if (hop >= options.MaxRedirects)
                    return Failed(url, next, redirects, $"It redirects more than {options.MaxRedirects} times.");
                current = next;
                continue;
            }
            return new SeoFetchResult(url, current, response.StatusCode, response.ContentType, response.Body,
                response.XRobotsTag, redirects, null, null);
        }
    }

    private static SeoFetchResult Failed(Uri url, Uri current, List<string> redirects, string error) =>
        new(url, current, 0, null, "", null, redirects, null, error);
}

public sealed class SeoBlockedException(string message) : Exception(message);

/// <summary>
/// The real fetcher: no automatic redirects, no proxy, no cookies, a size cap, and a connect callback that refuses
/// private addresses at connect time too (so a DNS answer can't change between the check and the connection).
/// </summary>
public sealed class HttpSeoClient(IHttpClientFactory factory, SeoOptions options) : ISeoHttp
{
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? [literal]
                : await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0 || addresses.Any(SeoUrlGuard.IsBlocked))
                throw new SeoBlockedException("That address is private or reserved.");
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };

    public async Task<SeoHttpResponse> GetAsync(Uri url, CancellationToken ct)
    {
        var client = factory.CreateClient(SeoOptions.HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(options.UserAgent);
        request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,text/plain;q=0.8");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var contentType = response.Content.Headers.ContentType?.MediaType;
        var location = response.Headers.Location?.ToString();
        var robots = response.Headers.TryGetValues("X-Robots-Tag", out var values) ? string.Join(", ", values) : null;
        var textual = contentType is null || contentType.Contains("html") || contentType.Contains("xml") ||
                      contentType.StartsWith("text/");
        if (!textual) return new SeoHttpResponse((int)response.StatusCode, location, contentType, "", robots);

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[options.MaxBytes];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0) break;
            total += read;
        }
        var truncated = total == buffer.Length && await stream.ReadAsync(new byte[1], ct) > 0;
        Encoding encoding;
        try
        {
            encoding = response.Content.Headers.ContentType?.CharSet is { Length: > 0 } cs
                ? Encoding.GetEncoding(cs.Trim('"'))
                : Encoding.UTF8;
        }
        catch (ArgumentException) { encoding = Encoding.UTF8; }
        return new SeoHttpResponse((int)response.StatusCode, location, contentType, encoding.GetString(buffer, 0, total),
            robots, truncated);
    }
}
