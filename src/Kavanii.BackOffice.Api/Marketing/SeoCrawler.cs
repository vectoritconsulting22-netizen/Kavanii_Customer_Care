using System.Net;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>The deterministic checks (no AI). Codes are stored on findings.</summary>
public static class SeoChecks
{
    public const string RobotsMissing = "robots-missing";
    public const string RobotsUnreachable = "robots-unreachable";
    public const string RobotsBlocksAll = "robots-blocks-all";
    public const string SitemapMissing = "sitemap-missing";
    public const string TitleMissing = "title-missing";
    public const string TitleLong = "title-long";
    public const string TitleShort = "title-short";
    public const string TitleDuplicate = "title-duplicate";
    public const string MetaMissing = "meta-missing";
    public const string MetaLong = "meta-long";
    public const string MetaShort = "meta-short";
    public const string MetaDuplicate = "meta-duplicate";
    public const string H1Missing = "h1-missing";
    public const string H1Multiple = "h1-multiple";
    public const string CanonicalMissing = "canonical-missing";
    public const string CanonicalOffsite = "canonical-offsite";
    public const string Noindex = "noindex";
    public const string ImageAlt = "image-alt";
    public const string ThinContent = "thin-content";
    public const string JsonLdMissing = "jsonld-missing";
    public const string ViewportMissing = "viewport-missing";
    public const string LangMissing = "lang-missing";
    public const string OpenGraphMissing = "open-graph-missing";
    public const string BrokenLink = "broken-link";
    public const string PageError = "page-error";
    public const string RedirectChain = "redirect-chain";
    public const string OffsiteRedirect = "offsite-redirect";
    public const string Blocked = "blocked-address";
    public const string RedirectLoop = "redirect-loop";
    public const string CanonicalOther = "canonical-other";
    public const string OrphanPage = "orphan-page";
    public const string DeepPage = "deep-page";
    public const string SitemapInvalid = "sitemap-invalid";
    public const string SitemapBadUrl = "sitemap-bad-url";
    public const string NoHttps = "no-https";
    public const string SslInvalid = "ssl-invalid";
    public const string SslExpiring = "ssl-expiring";
    public const string SlowPage = "slow-page";
    public const string PoorVitals = "poor-core-web-vitals";
    public const string NeedsJavaScript = "needs-javascript";
    public const string AiSearchBlocked = "ai-search-blocked";
    public const string AiPolicyInconsistent = "ai-policy-inconsistent";
    public const string AiOptOut = "ai-opt-out";
    public const string AiLlmsMissing = "ai-llms-missing";
    public const string AiNoStructuredData = "ai-no-structured-data";

    /// <summary>A page with fewer visible words than this and script bundles or an empty app root probably needs JavaScript.</summary>
    public const int JsShellWords = 150;

    /// <summary>The "AI discoverability" group.</summary>
    public static bool IsAiDiscoverability(string check) => check.StartsWith("ai-", StringComparison.Ordinal);

    public const int TitleMax = 60;
    public const int TitleMin = 15;
    public const int MetaMax = 155;
    public const int MetaMin = 50;
    public const int ThinWords = 250;

    /// <summary>Which recommendation field a check flags (title, meta description or H1), if any.</summary>
    public static string? FieldFor(string check) => check switch
    {
        TitleMissing or TitleLong or TitleShort or TitleDuplicate => SeoFields.Title,
        MetaMissing or MetaLong or MetaShort or MetaDuplicate => SeoFields.MetaDescription,
        H1Missing or H1Multiple => SeoFields.H1,
        _ => null,
    };

    /// <summary>Checks fixed by pointing the page's canonical link at the page itself.</summary>
    public static bool IsCanonical(string check) => check is CanonicalMissing or CanonicalOffsite or CanonicalOther;
}

public sealed record SeoIssue(string Check, string Severity, string PageUrl, string Message, string? Extra = null)
{
    public string Key => Extra is null ? $"{Check}|{PageUrl}" : $"{Check}|{PageUrl}|{Extra}";
}

public sealed record SeoLink(Uri Url, string? Rel, string Text);

/// <summary>What one HTML page says about itself.</summary>
public sealed record SeoPageFacts(string? Title, int TitleCount, string? MetaDescription, string? MetaRobots,
    IReadOnlyList<string> H1s, string? Canonical, string? Lang, bool HasViewport, bool HasJsonLd, bool HasOgTitle,
    bool HasOgDescription, int ImagesWithoutAlt, int WordCount, string TextSample, IReadOnlyList<SeoLink> Links,
    int ScriptFiles = 0, bool EmptyAppRoot = false, bool NoscriptWarning = false);

/// <summary>A light, regex-based HTML reader (no JavaScript). Untrusted input: every pattern has a timeout.</summary>
public static partial class SeoHtml
{
    private const int Ms = 1000;

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline, Ms)] private static partial Regex Comments();
    [GeneratedRegex(@"<(script|style|noscript|template)\b([^>]*)>(.*?)</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, Ms)] private static partial Regex Blocks();
    [GeneratedRegex("""<div\b[^>]*\bid\s*=\s*["']?(?:root|app|__next|__nuxt|svelte)["']?[^>]*>\s*</div\s*>""", RegexOptions.IgnoreCase, Ms)] private static partial Regex EmptyRoot();
    [GeneratedRegex(@"<title\b[^>]*>(.*?)</title\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, Ms)] private static partial Regex TitleTag();
    [GeneratedRegex(@"<meta\b([^>]*)>", RegexOptions.IgnoreCase, Ms)] private static partial Regex MetaTag();
    [GeneratedRegex(@"<link\b([^>]*)>", RegexOptions.IgnoreCase, Ms)] private static partial Regex LinkTag();
    [GeneratedRegex(@"<h1\b[^>]*>(.*?)</h1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, Ms)] private static partial Regex H1Tag();
    [GeneratedRegex(@"<html\b([^>]*)>", RegexOptions.IgnoreCase, Ms)] private static partial Regex HtmlTag();
    [GeneratedRegex(@"<img\b([^>]*)>", RegexOptions.IgnoreCase, Ms)] private static partial Regex ImgTag();
    [GeneratedRegex(@"<a\b([^>]*)>(.*?)</a\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, Ms)] private static partial Regex AnchorTag();
    [GeneratedRegex(@"<base\b([^>]*)>", RegexOptions.IgnoreCase, Ms)] private static partial Regex BaseTag();
    [GeneratedRegex("""([a-zA-Z_:][-a-zA-Z0-9_:.]*)\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'=<>`]+))""", RegexOptions.None, Ms)] private static partial Regex Attribute();
    [GeneratedRegex("<[^>]*>", RegexOptions.None, Ms)] private static partial Regex AnyTag();
    [GeneratedRegex(@"\s+", RegexOptions.None, Ms)] private static partial Regex Spaces();
    [GeneratedRegex(@"<loc>\s*(.*?)\s*</loc>", RegexOptions.Singleline | RegexOptions.IgnoreCase, Ms)] private static partial Regex Loc();

    public static Dictionary<string, string> Attributes(string tagInner)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in Attribute().Matches(tagInner))
        {
            var value = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value;
            map.TryAdd(m.Groups[1].Value, WebUtility.HtmlDecode(value).Trim());
        }
        return map;
    }

    public static string Text(string html) =>
        Spaces().Replace(WebUtility.HtmlDecode(AnyTag().Replace(html, " ")), " ").Trim();

    public static SeoPageFacts Parse(string html, Uri pageUrl)
    {
        var clean = Comments().Replace(html, " ");
        var hasJsonLd = false;
        foreach (Match m in Blocks().Matches(clean))
            if (m.Groups[1].Value.Equals("script", StringComparison.OrdinalIgnoreCase) &&
                Attributes(m.Groups[2].Value).GetValueOrDefault("type")?.Equals("application/ld+json", StringComparison.OrdinalIgnoreCase) == true &&
                m.Groups[3].Value.Trim().Length > 0)
                hasJsonLd = true;
        var visible = Blocks().Replace(clean, " ");
        var scriptFiles = 0;
        var noscriptWarning = false;
        foreach (Match m in Blocks().Matches(clean))
        {
            var tag = m.Groups[1].Value.ToLowerInvariant();
            if (tag == "script" && Attributes(m.Groups[2].Value).ContainsKey("src")) scriptFiles++;
            else if (tag == "noscript" && Text(m.Groups[3].Value).Contains("javascript", StringComparison.OrdinalIgnoreCase))
                noscriptWarning = true;
        }
        var emptyRoot = EmptyRoot().IsMatch(clean);

        var titles = TitleTag().Matches(visible).Select(m => Text(m.Groups[1].Value)).ToList();
        string? description = null, robots = null;
        bool viewport = false, ogTitle = false, ogDescription = false;
        foreach (Match m in MetaTag().Matches(visible))
        {
            var a = Attributes(m.Groups[1].Value);
            var name = (a.GetValueOrDefault("name") ?? a.GetValueOrDefault("property") ?? "").ToLowerInvariant();
            var content = a.GetValueOrDefault("content");
            switch (name)
            {
                case "description": description ??= content; break;
                case "robots": robots = robots is null ? content : $"{robots}, {content}"; break;
                case "viewport": viewport = !string.IsNullOrWhiteSpace(content); break;
                case "og:title": ogTitle = !string.IsNullOrWhiteSpace(content); break;
                case "og:description": ogDescription = !string.IsNullOrWhiteSpace(content); break;
            }
        }

        var baseUrl = pageUrl;
        if (BaseTag().Match(visible) is { Success: true } bm &&
            Uri.TryCreate(pageUrl, Attributes(bm.Groups[1].Value).GetValueOrDefault("href") ?? "", out var b))
            baseUrl = b;

        string? canonical = null;
        foreach (Match m in LinkTag().Matches(visible))
        {
            var a = Attributes(m.Groups[1].Value);
            if (a.GetValueOrDefault("rel")?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Contains("canonical", StringComparer.OrdinalIgnoreCase) == true &&
                Uri.TryCreate(baseUrl, a.GetValueOrDefault("href") ?? "", out var c))
            {
                canonical = c.ToString();
                break;
            }
        }

        var h1s = H1Tag().Matches(visible).Select(m => Text(m.Groups[1].Value)).ToList();
        var lang = HtmlTag().Match(visible) is { Success: true } hm ? Attributes(hm.Groups[1].Value).GetValueOrDefault("lang") : null;
        var noAlt = ImgTag().Matches(visible).Count(m => !Attributes(m.Groups[1].Value).ContainsKey("alt"));

        var links = new List<SeoLink>();
        foreach (Match m in AnchorTag().Matches(visible))
        {
            var a = Attributes(m.Groups[1].Value);
            var href = a.GetValueOrDefault("href");
            if (string.IsNullOrWhiteSpace(href) || href.StartsWith('#') ||
                href.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ||
                href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Uri.TryCreate(baseUrl, href, out var target)) continue;
            if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) continue;
            links.Add(new SeoLink(target, a.GetValueOrDefault("rel"), Cut(Text(m.Groups[2].Value), 500)));
        }

        // Body text only (the head's title isn't content).
        var bodyStart = visible.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        var text = Text(bodyStart >= 0 ? visible[bodyStart..] : TitleTag().Replace(visible, " "));
        var words = text.Length == 0 ? 0 : text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

        return new SeoPageFacts(titles.FirstOrDefault(), titles.Count, description, robots, h1s, canonical, lang, viewport,
            hasJsonLd, ogTitle, ogDescription, noAlt, words, Cut(text, 1500), links, scriptFiles, emptyRoot, noscriptWarning);
    }

    public static IReadOnlyList<string> SitemapLocations(string xml) =>
        Loc().Matches(xml).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value.Trim())).Where(s => s.Length > 0).ToList();

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}

/// <summary>robots.txt rules for us: the group naming our token, otherwise the "*" group. Longest match wins; Allow wins ties.</summary>
public sealed class SeoRobots
{
    private readonly List<(bool Allow, string Pattern)> _rules;

    public IReadOnlyList<string> Sitemaps { get; }
    public double? CrawlDelaySeconds { get; }

    private SeoRobots(List<(bool, string)> rules, List<string> sitemaps, double? delay)
    {
        _rules = rules;
        Sitemaps = sitemaps;
        CrawlDelaySeconds = delay;
    }

    public static SeoRobots AllowAll { get; } = new([], [], null);
    public static SeoRobots DisallowAll { get; } = new([(false, "/")], [], null);

    private sealed class Group
    {
        public List<string> Agents { get; } = [];
        public List<(bool, string)> Rules { get; } = [];
        public double? Delay { get; set; }
    }

    public static SeoRobots Parse(string text, string token)
    {
        var groups = new List<Group>();
        var sitemaps = new List<string>();
        Group? current = null;
        var lastWasAgent = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var field = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (field == "user-agent")
            {
                if (current is null || !lastWasAgent)
                {
                    current = new Group();
                    groups.Add(current);
                }
                current.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            switch (field)
            {
                case "allow" or "disallow":
                    // "Disallow:" with nothing after it allows everything.
                    if (current is not null && !(field == "disallow" && value.Length == 0))
                        current.Rules.Add((field == "allow", value));
                    break;
                case "crawl-delay":
                    if (current is not null &&
                        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                        current.Delay = d;
                    break;
                case "sitemap":
                    sitemaps.Add(value);
                    break;
            }
        }
        var mine = groups.Where(g => g.Agents.Any(a => a != "*" && a.Length > 0 && token.Contains(a))).ToList();
        if (mine.Count == 0) mine = groups.Where(g => g.Agents.Contains("*")).ToList();
        return new SeoRobots(mine.SelectMany(g => g.Rules).ToList(), sitemaps, mine.Select(g => g.Delay).FirstOrDefault(d => d is not null));
    }

    public bool IsAllowed(Uri url)
    {
        var path = url.PathAndQuery;
        (bool Allow, int Length)? best = null;
        foreach (var (allow, pattern) in _rules)
        {
            if (!Matches(pattern, path)) continue;
            if (best is null || pattern.Length > best.Value.Length || (pattern.Length == best.Value.Length && allow))
                best = (allow, pattern.Length);
        }
        return best?.Allow ?? true;
    }

    public bool BlocksEverything => !IsAllowed(new Uri("https://x/"));

    private static bool Matches(string pattern, string path)
    {
        var anchored = pattern.EndsWith('$');
        var p = anchored ? pattern[..^1] : pattern;
        var regex = "^" + string.Join(".*", p.Split('*').Select(Regex.Escape)) + (anchored ? "$" : "");
        return Regex.IsMatch(path, regex, RegexOptions.None, TimeSpan.FromMilliseconds(200));
    }
}

public sealed record SeoCrawledPage(string Url, int StatusCode, SeoPageFacts? Facts, int? Depth = null, int Inlinks = 0,
    bool InSitemap = false);

public sealed record SeoCrawlResult(IReadOnlyList<SeoCrawledPage> Pages, IReadOnlyList<SeoIssue> Issues, int SkippedByRobots,
    bool Complete = true);

/// <summary>
/// Crawls one registered site: same host only, robots.txt respected, at most <see cref="SeoOptions.MaxPages"/> pages,
/// a polite delay between requests, no JavaScript. Every fetch goes through the SSRF-guarded <see cref="SeoFetcher"/>.
/// </summary>
public sealed class SeoCrawler(SeoFetcher fetcher, TimeProvider clock)
{
    public static string HostKey(string host) =>
        (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host).TrimEnd('.').ToLowerInvariant();

    public static bool SameSite(Uri url, string siteHost) => HostKey(url.IdnHost) == HostKey(siteHost);

    public static string Normalise(Uri url)
    {
        var b = new UriBuilder(url) { Fragment = "" };
        if (b.Path.Length == 0) b.Path = "/";
        return b.Uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);
    }

    public async Task<SeoCrawlResult> CrawlAsync(Uri start, CancellationToken ct)
    {
        var options = fetcher.Options;
        var siteHost = start.IdnHost;
        var issues = new List<SeoIssue>();
        var origin = new Uri(start.GetLeftPart(UriPartial.Authority) + "/");
        var requests = 0;
        var delay = TimeSpan.FromMilliseconds(options.DelayMs);

        async Task<SeoFetchResult> Fetch(Uri url)
        {
            if (requests++ > 0 && delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
            return await fetcher.FetchAsync(url, ct, siteHost);
        }

        // robots.txt first: it decides what we may fetch.
        var robotsUrl = new Uri(origin, "/robots.txt");
        var robotsFetch = await Fetch(robotsUrl);
        SeoRobots robots;
        if (robotsFetch.Ok && robotsFetch.StatusCode == 200)
        {
            robots = SeoRobots.Parse(robotsFetch.Body, SeoOptions.RobotsToken);
            if (robots.CrawlDelaySeconds is { } cd && cd * 1000 > options.DelayMs)
                delay = TimeSpan.FromSeconds(Math.Min(cd, 10));
            if (robots.BlocksEverything)
                issues.Add(new SeoIssue(SeoChecks.RobotsBlocksAll, SeoSeverities.High, robotsUrl.ToString(),
                    "robots.txt tells search engines not to crawl any page, so the site can't appear in search. " +
                    "We've respected it and stopped here."));
        }
        else if (robotsFetch.Ok && robotsFetch.StatusCode is >= 400 and < 500)
        {
            robots = SeoRobots.AllowAll;
            issues.Add(new SeoIssue(SeoChecks.RobotsMissing, SeoSeverities.Low, robotsUrl.ToString(),
                "There's no robots.txt file. It isn't required, but it's where you point search engines at your sitemap."));
        }
        else
        {
            // Unreachable or a server error: crawlers must assume everything is off limits.
            robots = SeoRobots.DisallowAll;
            issues.Add(new SeoIssue(SeoChecks.RobotsUnreachable, SeoSeverities.High, robotsUrl.ToString(),
                "robots.txt couldn't be read (" + (robotsFetch.Blocked ?? robotsFetch.Error ?? $"status {robotsFetch.StatusCode}") +
                "). Search engines treat that as \"don't crawl\", so we stopped too."));
        }

        // Sitemaps: from robots.txt (same site only), else /sitemap.xml.
        var queue = new Queue<Uri>();
        queue.Enqueue(origin);
        var sitemapKeys = new HashSet<string>();
        var sitemapUrls = robots.Sitemaps
            .Select(s => Uri.TryCreate(origin, s, out var u) ? u : null)
            .Where(u => u is not null && SameSite(u, siteHost)).Cast<Uri>().Take(3).ToList();
        if (sitemapUrls.Count == 0) sitemapUrls.Add(new Uri(origin, "/sitemap.xml"));
        var sitemapFound = false;
        if (!robots.BlocksEverything)
        {
            var pending = new Queue<Uri>(sitemapUrls);
            var sitemapFetches = 0;
            while (pending.Count > 0 && sitemapFetches < 5)
            {
                var sm = pending.Dequeue();
                if (!robots.IsAllowed(sm)) continue;
                sitemapFetches++;
                var r = await Fetch(sm);
                if (!r.Ok || r.StatusCode != 200 || !SameSite(r.FinalUrl, siteHost)) continue;
                sitemapFound = true;
                if (!r.Body.Contains("<urlset", StringComparison.OrdinalIgnoreCase) &&
                    !r.Body.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new SeoIssue(SeoChecks.SitemapInvalid, SeoSeverities.Medium, sm.ToString(),
                        "This sitemap isn't a valid XML sitemap (no <urlset> or <sitemapindex>), so search engines will ignore it."));
                    continue;
                }
                var isIndex = r.Body.Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase);
                foreach (var loc in SeoHtml.SitemapLocations(r.Body))
                    if (Uri.TryCreate(loc, UriKind.Absolute, out var u) && SameSite(u, siteHost))
                    {
                        if (isIndex) pending.Enqueue(u);
                        else
                        {
                            queue.Enqueue(u);
                            sitemapKeys.Add(Normalise(u));
                        }
                    }
            }
            if (!sitemapFound)
                issues.Add(new SeoIssue(SeoChecks.SitemapMissing, SeoSeverities.Medium, sitemapUrls[0].ToString(),
                    "No sitemap.xml was found. A sitemap lists your pages so search engines find them all."));
        }

        // AI discoverability: what robots.txt says to AI crawlers, and whether llms.txt is published.
        if (!robots.BlocksEverything)
        {
            if (robotsFetch.Ok && robotsFetch.StatusCode == 200)
                issues.AddRange(AiRobotsIssues(robotsFetch.Body, robotsUrl.ToString()));
            var llmsUrl = new Uri(origin, "/llms.txt");
            if (robots.IsAllowed(llmsUrl))
            {
                var llms = await Fetch(llmsUrl);
                if (!(llms.Ok && llms.StatusCode == 200 && llms.Body.Trim().Length > 0 &&
                      !llms.Body.TrimStart().StartsWith("<", StringComparison.Ordinal)))
                    issues.Add(new SeoIssue(SeoChecks.AiLlmsMissing, SeoSeverities.Low, llmsUrl.ToString(),
                        "There's no llms.txt file. It's a short guide that tells AI assistants what the site is and which pages matter."));
            }
        }

        var pages = new List<SeoCrawledPage>();
        var status = new Dictionary<string, int>(); // requested or final URL -> status (0 = couldn't be fetched)
        var visited = new HashSet<string>();
        var outgoing = new List<(string From, List<Uri> Links)>();
        var finalOf = new Dictionary<string, string>(); // requested URL -> where it redirected (same site)
        var skipped = 0;

        while (queue.Count > 0 && pages.Count < options.MaxPages && !robots.BlocksEverything)
        {
            var url = queue.Dequeue();
            var key = Normalise(url);
            if (!visited.Add(key)) continue;
            if (!robots.IsAllowed(url)) { skipped++; continue; }

            var r = await Fetch(url);
            if (r.Blocked is not null)
            {
                status[key] = 0;
                issues.Add(new SeoIssue(SeoChecks.Blocked, SeoSeverities.High, key, r.Blocked));
                continue;
            }
            if (r.Redirects.Count > 0 && !SameSite(r.FinalUrl, siteHost))
                issues.Add(new SeoIssue(SeoChecks.OffsiteRedirect, SeoSeverities.High, key,
                    $"This page redirects to another website ({r.FinalUrl.IdnHost}). Check that's intended; we didn't follow it further."));
            else if (r.Redirects.Count > 1)
                issues.Add(new SeoIssue(SeoChecks.RedirectChain, SeoSeverities.Medium, key,
                    $"This address goes through {r.Redirects.Count} redirects ({string.Join(" → ", r.Redirects)}). " +
                    "Link straight to the final page; chains are slower and can lose search value."));
            if (r.Error == SeoFetcher.RedirectLoopError)
            {
                status[key] = 0;
                issues.Add(new SeoIssue(SeoChecks.RedirectLoop, SeoSeverities.High, key,
                    $"This address redirects in a loop ({string.Join(" → ", r.Redirects)}), so nobody can open it. " +
                    "Point the redirect at a page that loads."));
                continue;
            }
            if (r.Error is not null)
            {
                status[key] = 0;
                issues.Add(new SeoIssue(SeoChecks.PageError, SeoSeverities.High, key, $"This page couldn't be loaded: {r.Error}"));
                continue;
            }
            status[key] = r.StatusCode;
            if (!SameSite(r.FinalUrl, siteHost)) continue;
            var finalKey = Normalise(r.FinalUrl);
            status[finalKey] = r.StatusCode;
            if (finalKey != key) finalOf[key] = finalKey;
            if (finalKey != key && !visited.Add(finalKey)) continue;
            if (r.StatusCode >= 400)
            {
                issues.Add(new SeoIssue(SeoChecks.PageError, SeoSeverities.High, finalKey,
                    $"This page answers with an error (status {r.StatusCode}). Fix it, or redirect it to a page that works."));
                pages.Add(new SeoCrawledPage(finalKey, r.StatusCode, null));
                continue;
            }
            if (r.StatusCode != 200 || !r.IsHtml) continue;

            SeoPageFacts facts;
            try { facts = SeoHtml.Parse(r.Body, r.FinalUrl); }
            catch (RegexMatchTimeoutException)
            {
                issues.Add(new SeoIssue(SeoChecks.PageError, SeoSeverities.Medium, finalKey, "This page's HTML was too complex to read."));
                continue;
            }
            pages.Add(new SeoCrawledPage(finalKey, r.StatusCode, facts));
            issues.AddRange(PageIssues(finalKey, facts, r.XRobotsTag, siteHost));
            var internalLinks = facts.Links.Where(l => SameSite(l.Url, siteHost)).Select(l => l.Url).ToList();
            outgoing.Add((finalKey, internalLinks));
            foreach (var l in internalLinks) queue.Enqueue(l);
        }

        // Broken internal links (only to pages we fetched: we never guess).
        foreach (var (from, links) in outgoing)
            foreach (var target in links.Select(Normalise).Distinct())
                if (status.TryGetValue(target, out var code) && (code == 0 || code >= 400))
                    issues.Add(new SeoIssue(SeoChecks.BrokenLink, SeoSeverities.High, from,
                        $"This page links to {target}, which " + (code == 0 ? "couldn't be loaded." : $"answers with an error (status {code}).") +
                        " Update or remove the link.", target));

        var htmlPages = pages.Where(p => p.Facts is not null).ToList();
        if (htmlPages.Count > 0 && htmlPages.All(p => !p.Facts!.HasJsonLd))
            issues.Add(new SeoIssue(SeoChecks.AiNoStructuredData, SeoSeverities.Low, Normalise(origin),
                $"None of the {htmlPages.Count} page{(htmlPages.Count == 1 ? "" : "s")} checked has structured data (JSON-LD). " +
                "AI assistants and search engines use it to understand who you are and what each page is."));
        issues.AddRange(Duplicates(pages, p => p.Facts?.Title, SeoChecks.TitleDuplicate, "title"));
        issues.AddRange(Duplicates(pages, p => p.Facts?.MetaDescription, SeoChecks.MetaDuplicate, "meta description"));
        // Structure needs the whole link graph: only a crawl that reached every page can say a page has no links to it.
        var complete = pages.Count < options.MaxPages;
        var (shaped, structural) = SeoStructure.Analyse(pages, outgoing, finalOf, status, sitemapKeys, Normalise(origin), complete);
        issues.AddRange(structural);
        return new SeoCrawlResult(shaped, issues, skipped, complete);
    }

    /// <summary>
    /// What robots.txt says to AI crawlers. Blocking training crawlers is a choice and isn't a finding; blocking search
    /// crawlers (which show and link your pages in answers) costs visibility.
    /// </summary>
    public static IEnumerable<SeoIssue> AiRobotsIssues(string robotsText, string robotsUrl)
    {
        var verdicts = AiVisibilitySignals.RobotsVerdicts(robotsText);
        var search = AiVisibilitySignals.Crawlers.Where(c => c.Answers).Select(c => c.Bot).ToHashSet();
        var blockedSearch = verdicts.Where(v => !v.Allowed && search.Contains(v.Bot)).Select(v => v.Bot).ToList();
        var allowedTraining = verdicts.Where(v => v.Allowed && !search.Contains(v.Bot)).Select(v => v.Bot).ToList();
        if (blockedSearch.Count > 0)
            yield return new(SeoChecks.AiSearchBlocked, SeoSeverities.Medium, robotsUrl,
                $"robots.txt blocks AI search crawlers ({string.Join(", ", blockedSearch)}). These are the ones that find pages to show and link in AI answers, " +
                "so the site can't be recommended there. (Blocking training crawlers such as GPTBot is a separate choice and doesn't cause this.)");
        if (blockedSearch.Count > 0 && allowedTraining.Count > 0)
            yield return new(SeoChecks.AiPolicyInconsistent, SeoSeverities.Low, robotsUrl,
                $"The rules for AI crawlers don't agree: training crawlers ({string.Join(", ", allowedTraining)}) may read the site, " +
                $"but search crawlers ({string.Join(", ", blockedSearch)}) may not. That gives content to training without any chance of being linked in answers.");
    }

    public static IEnumerable<SeoIssue> PageIssues(string url, SeoPageFacts f, string? xRobots, string siteHost)
    {
        if (string.IsNullOrWhiteSpace(f.Title))
            yield return new(SeoChecks.TitleMissing, SeoSeverities.High, url,
                "This page has no title. The title is the blue link people click in Google, so every page needs one.");
        else if (f.Title.Length > SeoChecks.TitleMax)
            yield return new(SeoChecks.TitleLong, SeoSeverities.Medium, url,
                $"The title is {f.Title.Length} characters. Google usually cuts titles off after about {SeoChecks.TitleMax}.");
        else if (f.Title.Length < SeoChecks.TitleMin)
            yield return new(SeoChecks.TitleShort, SeoSeverities.Low, url,
                $"The title is only {f.Title.Length} characters. Say what the page is about and who it's for.");

        if (string.IsNullOrWhiteSpace(f.MetaDescription))
            yield return new(SeoChecks.MetaMissing, SeoSeverities.Medium, url,
                "This page has no meta description, so Google picks its own snippet. Write one or two sentences that sum the page up.");
        else if (f.MetaDescription.Length > SeoChecks.MetaMax)
            yield return new(SeoChecks.MetaLong, SeoSeverities.Low, url,
                $"The meta description is {f.MetaDescription.Length} characters; it'll likely be cut off after about {SeoChecks.MetaMax}.");
        else if (f.MetaDescription.Length < SeoChecks.MetaMin)
            yield return new(SeoChecks.MetaShort, SeoSeverities.Low, url,
                $"The meta description is only {f.MetaDescription.Length} characters. Use the space to explain the page.");

        if (f.H1s.Count == 0)
            yield return new(SeoChecks.H1Missing, SeoSeverities.Medium, url,
                "This page has no main heading (H1). One clear heading tells people and search engines what the page is about.");
        else if (f.H1s.Count > 1)
            yield return new(SeoChecks.H1Multiple, SeoSeverities.Low, url,
                $"This page has {f.H1s.Count} main headings (H1). Use one, and make the others subheadings.");

        if (f.Canonical is null)
            yield return new(SeoChecks.CanonicalMissing, SeoSeverities.Low, url,
                "There's no canonical link. It tells search engines which address is the main one when a page has several.");
        else if (Uri.TryCreate(f.Canonical, UriKind.Absolute, out var c) && !SameSite(c, siteHost))
            yield return new(SeoChecks.CanonicalOffsite, SeoSeverities.Medium, url,
                $"The canonical link points to another website ({c.IdnHost}), which tells Google to show that site instead.");
        else if (c is not null && Normalise(c) != url)
            yield return new(SeoChecks.CanonicalOther, SeoSeverities.Low, url,
                $"The canonical link points to {Normalise(c)}, not this page, so Google is told to index that page instead. " +
                "That's right for a duplicate; otherwise make the canonical point to the page itself.");

        var robots = $"{f.MetaRobots} {xRobots}";
        if (robots.Contains("noindex", StringComparison.OrdinalIgnoreCase))
            yield return new(SeoChecks.Noindex, SeoSeverities.High, url,
                "This page is marked \"noindex\", so it won't appear in Google. Remove it if the page should be found.");

        if (f.ImagesWithoutAlt > 0)
            yield return new(SeoChecks.ImageAlt, SeoSeverities.Low, url,
                $"{f.ImagesWithoutAlt} image{(f.ImagesWithoutAlt == 1 ? " has" : "s have")} no alt text. Alt text describes images for screen readers and search.");

        if (f.WordCount < SeoChecks.JsShellWords && (f.EmptyAppRoot || f.NoscriptWarning || f.ScriptFiles >= 3))
            yield return new(SeoChecks.NeedsJavaScript, SeoSeverities.Medium, url,
                $"This page shows only about {f.WordCount} words without JavaScript, but loads scripts" +
                (f.EmptyAppRoot ? " into an empty app container" : f.NoscriptWarning ? " and warns visitors to turn JavaScript on" : "") +
                ". Search and AI crawlers often don't run JavaScript, so they may see an empty page. We don't run JavaScript either, so this is what they see.");

        if (robots.Contains("noai", StringComparison.OrdinalIgnoreCase))
            yield return new(SeoChecks.AiOptOut, SeoSeverities.Low, url,
                "This page asks AI systems not to use it (noai or noimageai in the meta robots tag or X-Robots-Tag header). " +
                "That's a choice, but AI assistants that respect it won't use the page in answers.");

        if (f.WordCount < SeoChecks.ThinWords)
            yield return new(SeoChecks.ThinContent, SeoSeverities.Low, url,
                $"This page has about {f.WordCount} words. Pages with little text rarely rank; add useful detail if it's meant to be found.");

        if (!f.HasJsonLd)
            yield return new(SeoChecks.JsonLdMissing, SeoSeverities.Low, url,
                "There's no structured data (JSON-LD). It helps Google understand your business, products and articles. Blog posts and landing pages published from the Growth studio now include it automatically.");

        if (!f.HasViewport)
            yield return new(SeoChecks.ViewportMissing, SeoSeverities.Medium, url,
                "There's no viewport tag, so the page may not display properly on phones. Google ranks mobile-friendly pages.");

        if (string.IsNullOrWhiteSpace(f.Lang))
            yield return new(SeoChecks.LangMissing, SeoSeverities.Low, url,
                "The page doesn't say its language (lang on the html tag). Add lang=\"en-AU\".");

        if (!f.HasOgTitle || !f.HasOgDescription)
            yield return new(SeoChecks.OpenGraphMissing, SeoSeverities.Low, url,
                "Open Graph tags (og:title, og:description) are missing, so shares on social media and chat apps look plain.");
    }

    private static IEnumerable<SeoIssue> Duplicates(List<SeoCrawledPage> pages, Func<SeoCrawledPage, string?> value,
        string check, string what) =>
        pages.Where(p => !string.IsNullOrWhiteSpace(value(p)))
            .GroupBy(p => value(p)!.Trim().ToLowerInvariant())
            .Where(g => g.Count() > 1)
            .SelectMany(g => g.Select(p => new SeoIssue(check, SeoSeverities.Medium, p.Url,
                $"{g.Count() - 1} other page{(g.Count() == 2 ? " has" : "s have")} the same {what} " +
                $"({string.Join(", ", g.Where(o => o != p).Take(3).Select(o => o.Url))}). Make each one unique.")));
}
