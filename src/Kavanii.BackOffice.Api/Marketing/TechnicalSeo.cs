using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Site structure from one crawl: click depth from the home page, internal links to each page, orphan pages and
/// sitemap entries that shouldn't be there. Only what the crawl saw: nothing is guessed about pages it didn't reach.
/// </summary>
public static class SeoStructure
{
    /// <summary>Pages more clicks than this from the home page are flagged.</summary>
    public const int MaxDepth = 3;

    public static (List<SeoCrawledPage> Pages, List<SeoIssue> Issues) Analyse(IReadOnlyList<SeoCrawledPage> pages,
        IReadOnlyList<(string From, List<Uri> Links)> outgoing, IReadOnlyDictionary<string, string> finalOf,
        IReadOnlyDictionary<string, int> status, IReadOnlySet<string> sitemapKeys, string homeKey, bool complete)
    {
        string Resolve(string k)
        {
            for (var i = 0; i < 10 && finalOf.TryGetValue(k, out var f) && f != k; i++) k = f;
            return k;
        }

        var home = Resolve(homeKey);
        var edges = new Dictionary<string, List<string>>();
        foreach (var (from, links) in outgoing)
            edges[from] = links.Select(l => Resolve(SeoCrawler.Normalise(l))).Where(t => t != from).Distinct().ToList();

        var inlinks = new Dictionary<string, int>();
        foreach (var targets in edges.Values)
            foreach (var t in targets) inlinks[t] = inlinks.GetValueOrDefault(t) + 1;

        var depth = new Dictionary<string, int> { [home] = 0 };
        var queue = new Queue<string>([home]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!edges.TryGetValue(current, out var targets)) continue;
            foreach (var t in targets)
                if (depth.TryAdd(t, depth[current] + 1)) queue.Enqueue(t);
        }

        var inSitemap = sitemapKeys.Select(Resolve).ToHashSet();
        var shaped = pages.Select(p => p with
        {
            Depth = depth.TryGetValue(p.Url, out var d) ? d : null,
            Inlinks = inlinks.GetValueOrDefault(p.Url),
            InSitemap = inSitemap.Contains(p.Url),
        }).ToList();

        var issues = new List<SeoIssue>();
        foreach (var p in shaped.Where(p => p.Facts is not null && p.StatusCode == 200 && p.Url != home))
        {
            if (complete && p.Inlinks == 0)
                issues.Add(new SeoIssue(SeoChecks.OrphanPage, SeoSeverities.Medium, p.Url,
                    "No other page on the site links here" + (p.InSitemap ? " (it's only in the sitemap)" : "") +
                    ". Visitors can't reach it and search engines treat it as unimportant."));
            else if (p.Depth > MaxDepth)
                issues.Add(new SeoIssue(SeoChecks.DeepPage, SeoSeverities.Low, p.Url,
                    $"This page is {p.Depth} clicks from the home page. Pages more than {MaxDepth} clicks deep are crawled less " +
                    "often and rank worse."));
        }

        var byUrl = shaped.ToDictionary(p => p.Url);
        foreach (var key in sitemapKeys)
        {
            if (!status.TryGetValue(key, out var code)) continue; // not fetched (crawl limit): say nothing
            var final = Resolve(key);
            if (final != key)
                issues.Add(new SeoIssue(SeoChecks.SitemapBadUrl, SeoSeverities.Medium, key,
                    $"The sitemap lists this address, but it redirects to {final}. List the final address instead.", "redirect"));
            else if (code is 0 or >= 400)
                issues.Add(new SeoIssue(SeoChecks.SitemapBadUrl, SeoSeverities.High, key,
                    "The sitemap lists this address, but it " + (code == 0 ? "couldn't be loaded." : $"answers with an error (status {code}).") +
                    " Remove it from the sitemap or fix the page.", "error"));
            else if (byUrl.TryGetValue(key, out var page) && page.Facts is { } f)
            {
                if (f.MetaRobots?.Contains("noindex", StringComparison.OrdinalIgnoreCase) == true)
                    issues.Add(new SeoIssue(SeoChecks.SitemapBadUrl, SeoSeverities.Medium, key,
                        "The sitemap lists this page, but the page says \"noindex\". The sitemap should list only pages you want found.",
                        "noindex"));
                else if (f.Canonical is not null && Uri.TryCreate(f.Canonical, UriKind.Absolute, out var c) &&
                         SeoCrawler.Normalise(c) != key)
                    issues.Add(new SeoIssue(SeoChecks.SitemapBadUrl, SeoSeverities.Low, key,
                        $"The sitemap lists this page, but its canonical points to {SeoCrawler.Normalise(c)}. List the canonical address.",
                        "canonical"));
            }
        }
        return (shaped, issues);
    }
}

/// <summary>What a finding costs the site, and how to fix it: shown with every finding.</summary>
public static class SeoCheckGuide
{
    public sealed record Guide(string Impact, string Fix);

    public static Guide For(string check) => check switch
    {
        SeoChecks.RobotsBlocksAll or SeoChecks.RobotsUnreachable => new(
            "The whole site can drop out of search.",
            "Fix robots.txt so it loads and allows crawling (remove \"Disallow: /\" for all agents)."),
        SeoChecks.RobotsMissing => new("Minor: search engines miss the pointer to your sitemap.",
            "Add /robots.txt with a \"Sitemap:\" line."),
        SeoChecks.SitemapMissing or SeoChecks.SitemapInvalid => new(
            "New and deep pages are found slowly or not at all.",
            "Publish a valid XML sitemap at /sitemap.xml and submit it in Search Console."),
        SeoChecks.SitemapBadUrl => new("Search engines waste crawls and trust the sitemap less.",
            "List only final, indexable, canonical addresses that load."),
        SeoChecks.TitleMissing or SeoChecks.TitleLong or SeoChecks.TitleShort or SeoChecks.TitleDuplicate => new(
            "The title is the headline in Google: a weak one costs clicks.",
            "Write a unique 30–60 character title with the main keyword first."),
        SeoChecks.MetaMissing or SeoChecks.MetaLong or SeoChecks.MetaShort or SeoChecks.MetaDuplicate => new(
            "A weak snippet lowers click-through from search.",
            "Write a unique 120–155 character description that says what the page offers."),
        SeoChecks.H1Missing or SeoChecks.H1Multiple => new("A muddled topic makes the page harder to rank.",
            "Give the page one H1 that names its topic."),
        SeoChecks.CanonicalMissing => new("Duplicate addresses can split ranking signals.",
            "Add <link rel=\"canonical\"> pointing to the page's own address."),
        SeoChecks.CanonicalOffsite or SeoChecks.CanonicalOther => new(
            "Google may index the other address instead of this page.",
            "Point the canonical at this page unless it really is a duplicate."),
        SeoChecks.Noindex => new("The page can't appear in Google at all.",
            "Remove noindex from the meta robots tag or X-Robots-Tag header if the page should be found."),
        SeoChecks.ImageAlt => new("Images can't be found in image search and the page is less accessible.",
            "Add short, descriptive alt text to each meaningful image."),
        SeoChecks.ThinContent => new("Pages with little text rarely rank.",
            "Add useful detail: answers, examples, pricing, FAQs."),
        SeoChecks.JsonLdMissing => new("No rich results (stars, FAQs, business details) in search.",
            "Add JSON-LD structured data (Organization, SoftwareApplication, Article or FAQPage). Pages published from the Growth studio now include it automatically; republish older ones to add it."),
        SeoChecks.NeedsJavaScript => new(
            "Search and AI crawlers that don't run JavaScript may see an empty page, so it can't rank or be quoted.",
            "Serve the main text in the HTML (server-side rendering or pre-rendering), not only after scripts run."),
        SeoChecks.AiSearchBlocked => new("The site can't be shown or linked in ChatGPT search, Perplexity and similar answers.",
            "In robots.txt, remove the Disallow for OAI-SearchBot and PerplexityBot (or add \"Allow: /\" for them)."),
        SeoChecks.AiPolicyInconsistent => new("You give content to AI training but get no links or mentions back.",
            "Decide one policy: allow search crawlers, and block training crawlers (GPTBot, Google-Extended) if you prefer."),
        SeoChecks.AiOptOut => new("AI assistants that respect it won't use the page in answers.",
            "Remove noai or noimageai from the meta robots tag or X-Robots-Tag header if the page should be quoted."),
        SeoChecks.AiLlmsMissing => new("AI assistants get no short guide to the site and may pick the wrong pages.",
            "Publish /llms.txt (Growth can draft one for approval in AI visibility)."),
        SeoChecks.AiNoStructuredData => new("AI assistants and search engines have less to go on about who you are and what each page is.",
            "Add JSON-LD (Organization, SoftwareApplication, Article, FAQPage). Studio-published pages include it automatically."),
        SeoChecks.ViewportMissing => new("The page may fail Google's mobile checks.",
            "Add <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">."),
        SeoChecks.LangMissing => new("Minor: search engines and screen readers guess the language.",
            "Add lang=\"en-AU\" to the html tag."),
        SeoChecks.OpenGraphMissing => new("Shares on social and chat look plain and get fewer clicks.",
            "Add og:title, og:description and og:image."),
        SeoChecks.BrokenLink => new("Visitors hit dead ends and link value is wasted.",
            "Update the link to a working page, or remove it."),
        SeoChecks.PageError or SeoChecks.Blocked => new("The page can't be indexed and visitors can't use it.",
            "Fix the page, or redirect it (301) to the closest working page."),
        SeoChecks.RedirectChain => new("Each hop slows the page and can lose ranking value.",
            "Link and redirect straight to the final address."),
        SeoChecks.RedirectLoop => new("Nobody, including Google, can open the address.",
            "Change the redirect so it ends on a page that loads."),
        SeoChecks.OffsiteRedirect => new("Ranking value goes to another site.",
            "Check the redirect is intended; otherwise point it at a page on this site."),
        SeoChecks.OrphanPage => new("Unlinked pages are rarely crawled and rank poorly.",
            "Link to the page from related pages or the menu, or remove it if it's obsolete."),
        SeoChecks.DeepPage => new("Deep pages are crawled less often and get less ranking value.",
            $"Link to it from the home page or a top-level page so it's {SeoStructure.MaxDepth} clicks or fewer away."),
        SeoChecks.NoHttps => new("Browsers mark the site \"Not secure\" and Google prefers HTTPS.",
            "Serve the site over HTTPS and redirect http:// to https://."),
        SeoChecks.SslInvalid => new("Browsers show a security warning and most visitors leave.",
            "Renew or reissue the certificate so it matches the domain and chains to a trusted authority."),
        SeoChecks.SslExpiring => new("When it expires, browsers block the site with a warning.",
            "Renew the certificate (or check auto-renewal is working) before it expires."),
        SeoChecks.SlowPage => new("Slow pages lose visitors and rank lower on mobile.",
            "Compress and resize images, defer non-essential scripts and cache static files."),
        SeoChecks.PoorVitals => new("Real visitors have a poor experience; Google uses this as a ranking signal.",
            "Fix the metric shown: LCP (faster server, smaller hero image), INP (less JavaScript), CLS (set image sizes)."),
        _ => new("May reduce how well the page ranks.", "See the message for what to change."),
    };
}

/// <summary>PageSpeed Insights results for one page (Google's measurement: lab score and, when Google has it, real-user data).</summary>
public sealed class SeoPageSpeed
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }
    public string Url { get; set; } = "";

    /// <summary>"mobile".</summary>
    public string Strategy { get; set; } = "mobile";

    /// <summary>Lighthouse performance score, 0–100.</summary>
    public int? Score { get; set; }

    public int? LcpMs { get; set; }
    public int? InpMs { get; set; }
    public decimal? Cls { get; set; }

    /// <summary>True when LCP, INP and CLS are Google's real-user (field) data; false when they're lab measurements.</summary>
    public bool FieldData { get; set; }

    /// <summary>FAST, AVERAGE or SLOW (field data only).</summary>
    public string? Overall { get; set; }

    public DateTime CheckedUtc { get; set; }
}

public sealed class SeoPageSpeedConfiguration : IEntityTypeConfiguration<SeoPageSpeed>
{
    public void Configure(EntityTypeBuilder<SeoPageSpeed> b)
    {
        b.ToTable("SeoPageSpeed");
        b.HasKey(x => x.Id);
        b.Property(x => x.Url).HasMaxLength(2000);
        b.Property(x => x.Strategy).HasMaxLength(16);
        b.Property(x => x.Overall).HasMaxLength(16);
        b.Property(x => x.Cls).HasPrecision(6, 3);
        b.HasIndex(x => new { x.SiteId, x.Url });
    }
}

public sealed record SeoCertificate(DateTime ExpiresUtc, string Issuer, bool Valid, string? Problem);

public sealed record SeoSpeed(string Url, int? Score, int? LcpMs, int? InpMs, decimal? Cls, bool FieldData, string? Overall);

/// <summary>Site-level probes the crawler can't do: the TLS certificate and Google PageSpeed. Tests and sample mode swap it.</summary>
public interface ISeoSiteProbe
{
    Task<SeoCertificate?> CertificateAsync(Uri site, CancellationToken ct);

    Task<SeoSpeed?> PageSpeedAsync(Uri page, CancellationToken ct);
}

/// <summary>Sample mode: no network, so no certificate or speed data (never made up).</summary>
public sealed class NoSeoSiteProbe : ISeoSiteProbe
{
    public Task<SeoCertificate?> CertificateAsync(Uri site, CancellationToken ct) => Task.FromResult<SeoCertificate?>(null);

    public Task<SeoSpeed?> PageSpeedAsync(Uri page, CancellationToken ct) => Task.FromResult<SeoSpeed?>(null);
}

/// <summary>
/// The real probe. The certificate check connects only to public addresses (the same guard as the crawler).
/// PageSpeed calls Google's public API with Seo:PageSpeedApiKey when set (it works without one at a low quota).
/// </summary>
public sealed class LiveSeoSiteProbe(IHttpClientFactory factory, ISeoHostResolver resolver, IConfiguration config,
    ILogger<LiveSeoSiteProbe> logger) : ISeoSiteProbe
{
    public const string HttpClientName = "pagespeed";

    public async Task<SeoCertificate?> CertificateAsync(Uri site, CancellationToken ct)
    {
        if (site.Scheme != Uri.UriSchemeHttps) return null;
        try
        {
            var addresses = await resolver.ResolveAsync(site.IdnHost, ct);
            if (addresses.Length == 0 || addresses.Any(SeoUrlGuard.IsBlocked)) return null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(addresses, site.Port, timeout.Token);
            X509Certificate2? cert = null;
            var errors = SslPolicyErrors.None;
            await using var ssl = new SslStream(tcp.GetStream(), false, (_, c, _, e) =>
            {
                if (c is not null) cert = new X509Certificate2(c);
                errors = e;
                return true; // we only read the certificate; nothing is sent
            });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = site.IdnHost }, timeout.Token);
            if (cert is null) return null;
            string? problem = errors switch
            {
                SslPolicyErrors.None => null,
                _ when errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch) => "the certificate doesn't match the domain",
                _ when errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors) => "the certificate isn't trusted (chain error)",
                _ => "the certificate couldn't be verified",
            };
            return new SeoCertificate(cert.NotAfter.ToUniversalTime(), cert.GetNameInfo(X509NameType.SimpleName, true),
                problem is null, problem);
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or
                                      System.Security.Authentication.AuthenticationException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogInformation("Certificate check for {Host} failed: {Error}", site.IdnHost, e.Message);
            return null;
        }
    }

    public async Task<SeoSpeed?> PageSpeedAsync(Uri page, CancellationToken ct)
    {
        var key = config["Seo:PageSpeedApiKey"];
        var url = "https://www.googleapis.com/pagespeedonline/v5/runPagespeed?category=performance&strategy=mobile&url=" +
                  Uri.EscapeDataString(page.ToString()) + (string.IsNullOrWhiteSpace(key) ? "" : "&key=" + Uri.EscapeDataString(key));
        try
        {
            using var response = await factory.CreateClient(HttpClientName).GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("PageSpeed for {Url} answered {Status}.", page, (int)response.StatusCode);
                return null;
            }
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return TechnicalSeo.ParsePageSpeed(page.ToString(), doc.RootElement);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogInformation("PageSpeed for {Url} failed: {Error}", page, e.Message);
            return null;
        }
    }
}

public static class TechnicalSeo
{
    // Google's Core Web Vitals thresholds ("poor" is above these).
    public const int LcpPoorMs = 4000;
    public const int InpPoorMs = 500;
    public const decimal ClsPoor = 0.25m;
    public const int SlowScore = 50;

    /// <summary>Reads a PageSpeed Insights v5 response: field data when Google has it, else the lab measurements.</summary>
    public static SeoSpeed ParsePageSpeed(string url, JsonElement root)
    {
        int? score = null;
        if (root.TryGetProperty("lighthouseResult", out var lh) &&
            lh.TryGetProperty("categories", out var cats) && cats.TryGetProperty("performance", out var perf) &&
            perf.TryGetProperty("score", out var s) && s.ValueKind == JsonValueKind.Number)
            score = (int)Math.Round(s.GetDouble() * 100);

        if (root.TryGetProperty("loadingExperience", out var le) && le.TryGetProperty("metrics", out var m) &&
            m.ValueKind == JsonValueKind.Object && m.EnumerateObject().Any())
        {
            int? P(string name) => m.TryGetProperty(name, out var x) && x.TryGetProperty("percentile", out var p) &&
                                   p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
            var cls = P("CUMULATIVE_LAYOUT_SHIFT_SCORE");
            return new SeoSpeed(url, score, P("LARGEST_CONTENTFUL_PAINT_MS"), P("INTERACTION_TO_NEXT_PAINT"),
                cls is null ? null : cls.Value / 100m, true,
                le.TryGetProperty("overall_category", out var o) ? o.GetString() : null);
        }

        double? Lab(string audit) => lh.ValueKind == JsonValueKind.Object && lh.TryGetProperty("audits", out var a) &&
                                     a.TryGetProperty(audit, out var x) && x.TryGetProperty("numericValue", out var v) &&
                                     v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        var lcp = Lab("largest-contentful-paint");
        var clsLab = Lab("cumulative-layout-shift");
        return new SeoSpeed(url, score, lcp is null ? null : (int)Math.Round(lcp.Value), null,
            clsLab is null ? null : Math.Round((decimal)clsLab.Value, 3), false, null);
    }

    public static IEnumerable<SeoIssue> CertificateIssues(Uri site, SeoCertificate? cert, DateTime now)
    {
        if (site.Scheme != Uri.UriSchemeHttps)
        {
            yield return new SeoIssue(SeoChecks.NoHttps, SeoSeverities.High, site.ToString(),
                "The site is registered with http://, not https://. Browsers mark it \"Not secure\".");
            yield break;
        }
        if (cert is null) yield break; // couldn't check: say nothing rather than guess
        if (!cert.Valid)
            yield return new SeoIssue(SeoChecks.SslInvalid, SeoSeverities.High, site.ToString(),
                $"The security certificate has a problem: {cert.Problem}. Browsers will warn visitors.");
        var days = (int)Math.Floor((cert.ExpiresUtc - now).TotalDays);
        if (days < 0)
            yield return new SeoIssue(SeoChecks.SslExpiring, SeoSeverities.High, site.ToString(),
                $"The security certificate expired on {cert.ExpiresUtc:d MMM yyyy}. Browsers are blocking the site.");
        else if (days <= 30)
            yield return new SeoIssue(SeoChecks.SslExpiring, days <= 14 ? SeoSeverities.High : SeoSeverities.Medium,
                site.ToString(), $"The security certificate expires in {days} day{(days == 1 ? "" : "s")} " +
                                 $"({cert.ExpiresUtc:d MMM yyyy}, issued by {cert.Issuer}). Renew it before then.");
    }

    public static IEnumerable<SeoIssue> SpeedIssues(SeoSpeed speed)
    {
        var source = speed.FieldData ? "real visitors (Google's field data)" : "Google's lab test";
        var poor = new List<string>();
        if (speed.LcpMs > LcpPoorMs) poor.Add($"LCP {speed.LcpMs / 1000m:0.0}s (poor above {LcpPoorMs / 1000}s)");
        if (speed.InpMs > InpPoorMs) poor.Add($"INP {speed.InpMs}ms (poor above {InpPoorMs}ms)");
        if (speed.Cls > ClsPoor) poor.Add($"CLS {speed.Cls:0.00} (poor above {ClsPoor:0.00})");
        if (poor.Count > 0)
            yield return new SeoIssue(SeoChecks.PoorVitals, SeoSeverities.High, speed.Url,
                $"Core Web Vitals are poor for {source} on mobile: {string.Join(", ", poor)}.");
        if (speed.Score < SlowScore)
            yield return new SeoIssue(SeoChecks.SlowPage, SeoSeverities.Medium, speed.Url,
                $"PageSpeed scores this page {speed.Score}/100 on mobile. Below {SlowScore} is slow.");
    }

    /// <summary>The pages worth a PageSpeed test: home first, then the most linked-to pages.</summary>
    public static List<string> SpeedTargets(IReadOnlyList<SeoCrawledPage> pages, string home, int max) =>
        pages.Where(p => p.StatusCode == 200 && p.Facts is not null)
            .OrderByDescending(p => p.Url == home).ThenByDescending(p => p.Inlinks).ThenBy(p => p.Url)
            .Select(p => p.Url).Take(max).ToList();
}
