using System.Text;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// Internal links for new articles: when AI writes an SEO article, two or three related pages on our own site are picked
// (by shared words) and given to the AI to link to. The same pages fill the item's internal links list. The page also
// suggests older pages that should link back to the new one. Advice only: nothing edits the website.

/// <summary>A page on our site that a new article could link to (or that could link to it).</summary>
public sealed record LinkCandidate(string Url, string Title, string Anchor, string Reason);

public static partial class InternalLinkRules
{
    public const int Wanted = 2;
    public const int MaxPicked = 3;

    [GeneratedRegex(@"\]\(\s*([^)\s]+)", RegexOptions.None, 1000)] private static partial Regex MarkdownLink();

    private static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "your", "you", "that", "this", "from", "what", "how", "why", "are", "can", "will", "best",
        "guide", "tips", "about", "into", "more", "most", "when", "which", "does", "their", "they", "them", "than", "then",
        "have", "has", "had", "our", "out", "not", "but", "all", "any", "get", "use", "using", "way", "ways", "practice",
        "practices", "clinic", "clinics", "blog", "page", "post",
    };

    /// <summary>Lower-case words of 3+ letters without the filler words, lightly stemmed (a trailing "s" goes).</summary>
    public static HashSet<string> Terms(string? text)
    {
        var set = new HashSet<string>();
        foreach (Match m in Regex.Matches((text ?? "").ToLowerInvariant(), "[a-z0-9]{3,}", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            var w = m.Value;
            if (Stop.Contains(w)) continue;
            set.Add(Stem(w));
        }
        return set;
    }

    public static string Stem(string w) => w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss") ? w[..^1] : w;

    /// <summary>The address (first word) of each line of an internal-links list.</summary>
    public static IEnumerable<string> ListedUrls(string? internalLinks) =>
        (internalLinks ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(l => l.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "")
            .Where(u => u.Length > 0);

    /// <summary>Links to pages on our own site: the listed ones plus Markdown links in the text that stay on the site.</summary>
    public static int Count(string? internalLinks, string? body)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var u in ListedUrls(internalLinks)) keys.Add(Key(u));
        foreach (Match m in MarkdownLink().Matches(body ?? ""))
        {
            var url = m.Groups[1].Value.Trim('<', '>');
            if (IsInternal(url)) keys.Add(Key(url));
        }
        return keys.Count;
    }

    public static bool IsInternal(string url)
    {
        if (url.StartsWith('/') && !url.StartsWith("//")) return true;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Host.Contains("kavanii", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>One page, whatever the host or query: its lower-case path without the trailing slash.</summary>
    public static string Key(string url)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url.Split('?', '#')[0];
        return path.TrimEnd('/').ToLowerInvariant();
    }

    /// <summary>The internal-links list written to the item: one page per line, address then anchor.</summary>
    public static string? Format(IEnumerable<LinkCandidate> links)
    {
        var text = string.Join('\n', links.Select(l => $"{l.Url} — {l.Anchor}"));
        return text.Length == 0 ? null : text.Length > 4000 ? text[..4000] : text;
    }

    /// <summary>The paragraph added to the AI brief.</summary>
    public static string Brief(IReadOnlyList<LinkCandidate> links)
    {
        if (links.Count == 0) return "";
        var sb = new StringBuilder("\n\nInternal links: link to these existing Kavanii pages from the body, once each, as Markdown links " +
                                   "with natural anchor text inside a sentence (not \"click here\"). Use each address exactly as written. " +
                                   "List the same addresses in internalLinks.\n");
        foreach (var l in links) sb.Append($"- {l.Url} (page: {l.Title}; anchor idea: \"{l.Anchor}\")\n");
        return sb.ToString();
    }

    private static string AnchorFrom(string? keyword, string title)
    {
        var a = !string.IsNullOrWhiteSpace(keyword) ? keyword!.Trim() : title.Trim();
        return a.Length > 60 ? a[..60].TrimEnd() : a;
    }

    /// <summary>The pages that could be linked to: published pieces, the keyword register, the website's blog and the last crawl.</summary>
    private sealed record Page(string Url, string Title, string? Keyword);

    private static async Task<List<Page>> PoolAsync(BackOfficeDbContext db, WebsiteSettings website, CancellationToken ct)
    {
        var pages = new List<Page>();
        var published = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => i.PublishedUrl != null && i.PublishedUtc != null &&
                        (i.Channel == StudioChannels.SeoArticle || i.Channel == StudioChannels.LandingPage))
            .Select(i => new { i.PublishedUrl, i.PageTitle, i.Headline, i.TargetKeyword }).ToListAsync(ct);
        pages.AddRange(published.Select(i => new Page(i.PublishedUrl!, i.PageTitle ?? i.Headline ?? i.TargetKeyword ?? "", i.TargetKeyword)));

        var register = await db.Set<KeywordPage>().AsNoTracking().Where(k => k.TargetUrl != null || k.RankingUrl != null)
            .Select(k => new { k.Keyword, k.TargetUrl, k.RankingUrl }).ToListAsync(ct);
        pages.AddRange(register.Select(k => new Page(k.TargetUrl ?? k.RankingUrl!, k.Keyword, k.Keyword)));

        var s = await db.Set<BlogScheduleSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == BlogScheduleSettings.SingletonId, ct);
        var site = website.SiteUrl?.TrimEnd('/') ?? "";
        foreach (var slug in (s?.WebsitePosts ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            pages.Add(new Page($"{site}{website.BlogUrlPrefix}/{slug}", slug.Replace('-', ' '), null));

        var runs = (await db.Set<SeoAuditRun>().AsNoTracking().Where(r => r.Status == "done" && !r.IsSample)
                .Select(r => new { r.Id, r.SiteId, r.StartedUtc }).ToListAsync(ct))
            .GroupBy(r => r.SiteId).Select(g => g.OrderByDescending(r => r.StartedUtc).First().Id).ToList();
        if (runs.Count > 0)
        {
            var crawled = await db.Set<SeoPage>().AsNoTracking()
                .Where(p => runs.Contains(p.RunId) && p.StatusCode == 200 && p.Title != null).Take(500)
                .Select(p => new { p.Url, p.Title }).ToListAsync(ct);
            pages.AddRange(crawled.Select(p => new Page(p.Url, p.Title!, null)));
        }
        return pages.Where(p => p.Url.Length is > 0 and <= 500 && Key(p.Url).Length > 0).ToList();
    }

    /// <summary>
    /// The best-matching pages for some text (a keyword and topic), at most <paramref name="take"/>, never the page itself.
    /// Only pages that share at least one word qualify. Real pages only: nothing is made up.
    /// </summary>
    public static async Task<List<LinkCandidate>> PickAsync(BackOfficeDbContext db, WebsiteSettings website, string? query,
        string? keyword, string? ownUrl, CancellationToken ct, int take = MaxPicked)
    {
        var wanted = Terms(query);
        if (wanted.Count == 0) return [];
        var own = ownUrl is null ? null : Key(ownUrl);
        var kw = keyword?.Trim().ToLowerInvariant();
        var scored = new List<(Page Page, int Score)>();
        var seen = new HashSet<string>();
        foreach (var page in await PoolAsync(db, website, ct))
        {
            var key = Key(page.Url);
            if (key == own || !seen.Add(key)) continue;
            var theirs = Terms($"{page.Title} {page.Keyword} {key.Replace('/', ' ').Replace('-', ' ')}");
            var shared = wanted.Intersect(theirs).Count();
            if (shared == 0) continue;
            var score = shared * 2 + (kw is { Length: > 0 } && page.Keyword is { } pk && pk.Equals(kw, StringComparison.OrdinalIgnoreCase) ? 3 : 0);
            scored.Add((page, score));
        }
        return scored.OrderByDescending(x => x.Score).Take(Math.Clamp(take, 1, 5))
            .Select(x => new LinkCandidate(x.Page.Url, x.Page.Title, AnchorFrom(x.Page.Keyword, x.Page.Title),
                "Shares words with this article")).ToList();
    }

    /// <summary>
    /// Older pages that should link to this article, each with an anchor to use. Advice only: someone adds the link on
    /// the website. Pages already linking here can't be seen from here, so the list is of likely fits.
    /// </summary>
    public static async Task<List<LinkCandidate>> BacklinkAdviceAsync(BackOfficeDbContext db, WebsiteSettings website, StudioItem item,
        CancellationToken ct)
    {
        var anchor = AnchorFrom(item.TargetKeyword, item.PageTitle ?? item.Headline ?? "this article");
        var picks = await PickAsync(db, website, $"{item.TargetKeyword} {item.PageTitle ?? item.Headline}", item.TargetKeyword,
            item.PublishedUrl, ct);
        return picks.Select(p => p with { Anchor = anchor, Reason = $"Covers a related topic ({p.Title}). Add a link to the new article where it fits." }).ToList();
    }
}
