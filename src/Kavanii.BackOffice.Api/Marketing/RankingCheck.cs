using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Ranking check: how a draft article or landing page compares with the pages that rank for its keyword. Advisory only:
// the score and the fixes never block approval. The top 10 Google Australia results come from DataForSEO and the pages
// are read politely with the SSRF-safe SEO fetcher (robots.txt respected). Without DataForSEO only the draft's own
// on-page checks run, and nothing about competitors is shown. Results are cached per keyword.

/// <summary>The top results for a keyword and what we read from their pages. One row per keyword, kept for a week.</summary>
public sealed class SerpAnalysis
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Lower case, unique.</summary>
    public string Keyword { get; set; } = "";

    public DateTime FetchedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }

    /// <summary>Organic results DataForSEO returned (up to 10).</summary>
    public int ResultsFound { get; set; }

    /// <summary>Pages we could read.</summary>
    public int PagesRead { get; set; }

    public int? MedianWords { get; set; }
    public int FaqPages { get; set; }

    /// <summary>JSON of <see cref="SerpPageInfo"/> list.</summary>
    public string ResultsJson { get; set; } = "[]";

    /// <summary>JSON of <see cref="SerpTopic"/> list: terms in the headings of 3 or more pages.</summary>
    public string TopicsJson { get; set; } = "[]";
}

/// <summary>The latest ranking check of one studio item.</summary>
public sealed class DraftRankingCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public int ItemVersion { get; set; }
    public string Keyword { get; set; } = "";
    public int Score { get; set; }

    /// <summary>The comparison with the top pages was part of the score.</summary>
    public bool ComparisonUsed { get; set; }

    /// <summary>Why there's no comparison (DataForSEO missing, budget used, limit reached), or null.</summary>
    public string? ComparisonNote { get; set; }

    /// <summary>JSON of <see cref="RankingLine"/> list.</summary>
    public string ChecksJson { get; set; } = "[]";

    /// <summary>JSON of <see cref="RankingFix"/> list.</summary>
    public string FixesJson { get; set; } = "[]";

    /// <summary>JSON of <see cref="RankingCompare"/>, or null.</summary>
    public string? CompareJson { get; set; }

    public Guid? SerpAnalysisId { get; set; }

    /// <summary>The blog schedule ran it when it drafted the post.</summary>
    public bool Auto { get; set; }

    public string CheckedBy { get; set; } = "";
    public DateTime CheckedUtc { get; set; }
}

public sealed class RankingCheckConfiguration : IEntityTypeConfiguration<SerpAnalysis>, IEntityTypeConfiguration<DraftRankingCheck>
{
    public void Configure(EntityTypeBuilder<SerpAnalysis> e)
    {
        e.ToTable("MarketingSerpAnalysis");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Keyword).IsUnique();
        e.Property(x => x.ResultsJson).HasMaxLength(12000).IsRequired();
        e.Property(x => x.TopicsJson).HasMaxLength(4000).IsRequired();
    }

    public void Configure(EntityTypeBuilder<DraftRankingCheck> e)
    {
        e.ToTable("MarketingDraftRankingCheck");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.ItemId).IsUnique();
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.Property(x => x.ComparisonNote).HasMaxLength(500);
        e.Property(x => x.ChecksJson).HasMaxLength(8000).IsRequired();
        e.Property(x => x.FixesJson).HasMaxLength(8000).IsRequired();
        e.Property(x => x.CompareJson).HasMaxLength(8000);
        e.Property(x => x.CheckedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed record SerpPageInfo(int Rank, string Url, string Domain, string? Title, int? Words, int Headings, bool Faq, string? Skipped);

public sealed record SerpTopic(string Term, int Pages);

public sealed record RankingLine(string Key, string Label, bool Ok, int Points, int Earned, string Detail);

public sealed record RankingFix(string Key, string Level, string Text, string Why);

public sealed record RankingCompare(int PagesRead, int PagesSkipped, int? MedianWords, int DraftWords, IReadOnlyList<string> Topics,
    IReadOnlyList<string> Missing, int FaqPages, bool DraftHasFaq, DateTime FetchedUtc, bool Cached, IReadOnlyList<SerpPageInfo> Pages);

/// <summary>What the draft looks like to the check.</summary>
public sealed record RankingDraft(string Keyword, string? Title, string? H1, string? Body, string? Meta, string Slug,
    string? Headings, int InternalLinks, IReadOnlyList<string> ImageAlts);

/// <summary>What we learned from the pages that rank (only when at least three could be read).</summary>
public sealed record SerpFacts(int PagesRead, int? MedianWords, IReadOnlyList<SerpTopic> Topics, int FaqPages);

public sealed record RankingEvaluation(int Score, bool ComparisonUsed, IReadOnlyList<RankingLine> Checks, IReadOnlyList<RankingFix> Fixes,
    IReadOnlyList<string> Missing, bool DraftHasFaq, int DraftWords);

public static partial class RankingRules
{
    public const int MinPagesForComparison = 3;
    public const int CommonInPages = 3;
    public const double LengthFull = 0.9;

    [GeneratedRegex(@"<h([23])\b[^>]*>(.*?)</h\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase, 1000)] private static partial Regex Heading();
    [GeneratedRegex(@"\bfaq\b|frequently asked|common questions|questions (and|&) answers", RegexOptions.IgnoreCase, 1000)] private static partial Regex FaqWords();
    [GeneratedRegex(@"!\[([^\]]*)\]\(", RegexOptions.None, 1000)] private static partial Regex MarkdownImage();

    public static bool Mentions(string? text, string keyword)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(keyword)) return false;
        if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase)) return true;
        var want = InternalLinkRules.Terms(keyword);
        return want.Count > 0 && want.IsSubsetOf(InternalLinkRules.Terms(text));
    }

    public static IReadOnlyList<string> HeadingsOf(string? html)
    {
        var list = new List<string>();
        foreach (Match m in Heading().Matches(html ?? ""))
        {
            var t = SeoHtml.Text(m.Groups[2].Value);
            if (t.Length > 0) list.Add(t.Length > 120 ? t[..120] : t);
        }
        return list;
    }

    public static bool CompetitorHasFaq(string html, IReadOnlyList<string> headings) =>
        html.Contains("FAQPage", StringComparison.Ordinal) || headings.Any(h => FaqWords().IsMatch(h)) ||
        headings.Count(h => h.EndsWith('?')) >= 3;

    public static bool DraftHasFaqSection(string? body, string? headings)
    {
        var heads = (body ?? "").Replace("\r", "").Split('\n').Where(l => l.TrimStart().StartsWith('#')).Select(l => l.Trim('#', ' ', '\t'))
            .Concat((headings ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim().TrimStart('#', ' ')))
            .Where(l => l.Length > 0).ToList();
        return heads.Any(h => FaqWords().IsMatch(h)) || heads.Count(h => h.EndsWith('?')) >= 2;
    }

    /// <summary>The H2 and H3 terms of one page, by stem, with the word as it was written.</summary>
    public static Dictionary<string, string> HeadingTerms(IEnumerable<string> headings, IReadOnlySet<string> exclude)
    {
        var map = new Dictionary<string, string>();
        foreach (var h in headings)
            foreach (Match m in Regex.Matches(h.ToLowerInvariant(), "[a-z0-9]{4,}", RegexOptions.None, TimeSpan.FromSeconds(1)))
            {
                var stem = InternalLinkRules.Stem(m.Value);
                if (InternalLinkRules.Terms(m.Value).Count == 0 || exclude.Contains(stem)) continue;
                map.TryAdd(stem, m.Value);
            }
        return map;
    }

    /// <summary>Terms in the headings of at least three pages, most common first (up to 12).</summary>
    public static List<SerpTopic> CommonTopics(IReadOnlyList<IReadOnlyList<string>> headingsPerPage, string keyword)
    {
        if (headingsPerPage.Count < MinPagesForComparison) return [];
        var exclude = InternalLinkRules.Terms(keyword);
        var counts = new Dictionary<string, (string Word, int Pages)>();
        foreach (var page in headingsPerPage)
            foreach (var (stem, word) in HeadingTerms(page, exclude))
                counts[stem] = counts.TryGetValue(stem, out var c) ? (c.Word, c.Pages + 1) : (word, 1);
        return counts.Values.Where(c => c.Pages >= CommonInPages).OrderByDescending(c => c.Pages).ThenBy(c => c.Word)
            .Take(12).Select(c => new SerpTopic(c.Word, c.Pages)).ToList();
    }

    public static int? Median(IEnumerable<int> values)
    {
        var s = values.Order().ToList();
        if (s.Count == 0) return null;
        return s.Count % 2 == 1 ? s[s.Count / 2] : (int)Math.Round((s[s.Count / 2 - 1] + s[s.Count / 2]) / 2.0);
    }

    public static IReadOnlyList<string> ImageAlts(string? body, string? headerAlt, bool hasHeaderImage)
    {
        var alts = new List<string>();
        if (hasHeaderImage) alts.Add(headerAlt ?? "");
        foreach (Match m in MarkdownImage().Matches(body ?? "")) alts.Add(m.Groups[1].Value.Trim());
        return alts;
    }

    /// <summary>Scores the draft out of 100 and lists the fixes, biggest first. Advisory: nothing here blocks anything.</summary>
    public static RankingEvaluation Evaluate(RankingDraft d, SerpFacts? serp)
    {
        var lines = new List<RankingLine>();
        var fixes = new List<(int Lost, RankingFix Fix)>();
        var kw = d.Keyword;

        void Line(string key, string label, int points, int earned, string detail, string? fixText = null, string? why = null, string level = "medium")
        {
            lines.Add(new RankingLine(key, label, earned >= points, points, earned, detail));
            if (earned < points && fixText is not null && why is not null)
                fixes.Add((points - earned, new RankingFix(key, level, fixText, why)));
        }

        var inTitle = Mentions(d.Title, kw);
        Line("keyword-title", "Keyword in the page title", 10, inTitle ? 10 : 0,
            inTitle ? "The page title uses the keyword." : string.IsNullOrWhiteSpace(d.Title) ? "There's no page title." : "The page title doesn't use the keyword.",
            $"Put \"{kw}\" in the page title, near the start.", "The title is the strongest on-page signal and the headline in search results.", "high");
        var inH1 = Mentions(d.H1, kw);
        Line("keyword-h1", "Keyword in the main heading", 8, inH1 ? 8 : 0,
            inH1 ? "The main heading uses the keyword." : "The main heading doesn't use the keyword.",
            $"Use \"{kw}\" in the main heading (H1).", "Search engines read the H1 to learn what the page is about.", "high");
        var intro = FirstParagraph(d.Body);
        var inIntro = Mentions(intro, kw);
        Line("keyword-intro", "Keyword in the first paragraph", 8, inIntro ? 8 : 0,
            inIntro ? "The first paragraph uses the keyword." : "The first paragraph doesn't use the keyword.",
            $"Mention \"{kw}\" in the first paragraph.", "It tells readers and search engines straight away that the page answers the search.");
        var inMeta = Mentions(d.Meta, kw);
        Line("keyword-meta", "Keyword in the meta description", 6, inMeta ? 6 : 0,
            inMeta ? "The meta description uses the keyword." : string.IsNullOrWhiteSpace(d.Meta) ? "There's no meta description." : "The meta description doesn't use the keyword.",
            $"Use \"{kw}\" in the meta description.", "Google bolds matching words in the snippet, which helps people choose the result.", "low");
        var inSlug = Mentions(d.Slug.Replace('-', ' '), kw);
        Line("keyword-slug", "Keyword in the address", 5, inSlug ? 5 : 0,
            inSlug ? $"The address ({d.Slug}) uses the keyword." : $"The address ({d.Slug}) doesn't use the keyword.",
            $"Shorten the address so it includes \"{kw}\".", "A short address with the keyword is easier to read and share.", "low");

        var links = d.InternalLinks;
        Line("internal-links", "Links to other pages on our site", 8, links >= InternalLinkRules.Wanted ? 8 : links == 1 ? 4 : 0,
            links == 0 ? "No internal links." : $"{links} internal link{(links == 1 ? "" : "s")}.",
            $"Add {InternalLinkRules.Wanted - links} more link{(InternalLinkRules.Wanted - links == 1 ? "" : "s")} to related pages on our site, with descriptive anchor text.",
            "Internal links help visitors and search engines find related pages, and stop this page being an orphan.");

        if (d.ImageAlts.Count > 0)
        {
            var missing = d.ImageAlts.Count(a => string.IsNullOrWhiteSpace(a));
            Line("image-alt", "Images have alt text", 5, missing == 0 ? 5 : 0,
                missing == 0 ? "Every image has alt text." : $"{missing} image{(missing == 1 ? " has" : "s have")} no alt text.",
                "Describe each image in its alt text.", "Alt text helps people using screen readers and tells search engines what the image shows.", "low");
        }

        var draftWords = StudioRules.WordCount(d.Body);
        var draftTerms = InternalLinkRules.Terms((d.Headings ?? "") + " " + (d.Body ?? ""));
        var hasFaq = DraftHasFaqSection(d.Body, d.Headings);
        var comparison = serp is { PagesRead: >= MinPagesForComparison };
        var missingTopics = new List<string>();
        if (comparison)
        {
            if (serp!.MedianWords is { } median && median > 0)
            {
                var ratio = (double)draftWords / median;
                var earned = ratio >= LengthFull ? 20 : (int)Math.Round(20 * ratio / LengthFull);
                Line("length", "Length against the top pages", 20, earned,
                    $"{draftWords} words; the middle top-ranking page has about {median}.",
                    $"Add about {Math.Max(0, median - draftWords)} words of useful detail (the top pages have about {median}).",
                    "Pages that rank for this search are usually this long because they cover the topic in full.", "high");
            }
            if (serp.Topics.Count > 0)
            {
                foreach (var t in serp.Topics)
                    if (!draftTerms.Contains(InternalLinkRules.Stem(t.Term))) missingTopics.Add(t.Term);
                var covered = serp.Topics.Count - missingTopics.Count;
                var earned = (int)Math.Round(20.0 * covered / serp.Topics.Count);
                Line("topics", "Topics the top pages cover", 20, earned,
                    $"Covers {covered} of {serp.Topics.Count} topics found in 3 or more top pages.",
                    $"Cover what the top pages cover that you don't: {string.Join(", ", missingTopics.Take(6))}.",
                    "These words appear in the headings of at least three of the pages that rank, so searchers expect them.", "high");
            }
            var faqCommon = serp.PagesRead > 0 && (double)serp.FaqPages / serp.PagesRead >= 0.3;
            Line("faq", "FAQ section", 10, !faqCommon || hasFaq ? 10 : 0,
                hasFaq ? "There's a FAQ section." : faqCommon ? $"{serp.FaqPages} of {serp.PagesRead} top pages have a FAQ; this draft doesn't." : "Few top pages have a FAQ, so it isn't needed.",
                "Add a short FAQ with 3 to 5 real questions and brief answers.", "Many of the top pages answer questions directly, and a FAQ can win extra space in results.");
        }

        var possible = lines.Sum(l => l.Points);
        var score = possible == 0 ? 0 : (int)Math.Round(100.0 * lines.Sum(l => l.Earned) / possible);
        return new RankingEvaluation(score, comparison, lines, fixes.OrderByDescending(f => f.Lost).Select(f => f.Fix).ToList(),
            missingTopics, hasFaq, draftWords);
    }

    public static string FirstParagraph(string? body)
    {
        foreach (var para in (body ?? "").Replace("\r", "").Split("\n\n"))
        {
            var p = para.Trim();
            if (p.Length > 0 && !p.StartsWith('#')) return p;
        }
        return "";
    }
}

/// <summary>What the panel on the item page shows.</summary>
public sealed record RankingOutcome(DraftRankingCheck? Check, string? Problem);

/// <summary>Runs ranking checks: SERP (DataForSEO, cached), competitor pages (polite, robots respected), then the score.</summary>
public sealed class RankingAnalyser(BackOfficeDbContext db, DataForSeoClient dfs, SeoFetcher fetcher, IConfiguration config,
    TimeProvider clock, ILogger<RankingAnalyser> log)
{
    public const int DefaultMaxAnalysesPerMonth = 40;
    public const int DefaultCacheDays = 7;

    /// <summary>DataForSEO is connected, so a comparison can be tried.</summary>
    public bool CanCompare => dfs.Settings.Connected;

    /// <summary>Ranking:MaxSerpAnalysesPerMonth: our own cap on SERP comparisons a month (each is one DataForSEO request).</summary>
    public int MaxAnalysesPerMonth =>
        Math.Clamp(int.TryParse(config["Ranking:MaxSerpAnalysesPerMonth"], out var n) ? n : DefaultMaxAnalysesPerMonth, 0, 1000);

    public int CacheDays => Math.Clamp(int.TryParse(config["Ranking:CacheDays"], out var n) ? n : DefaultCacheDays, 1, 90);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<int> AnalysesThisMonthAsync(CancellationToken ct)
    {
        var from = DataForSeoClient.MonthStart(Now);
        return await db.Set<SerpAnalysis>().CountAsync(a => a.FetchedUtc >= from, ct);
    }

    public static bool Supports(string channel) => channel is StudioChannels.SeoArticle or StudioChannels.LandingPage;

    public static string KeywordKey(string keyword) => keyword.Trim().ToLowerInvariant();

    /// <summary>Checks one item and stores the result (replacing its earlier check). Never throws for provider problems.</summary>
    public async Task<RankingOutcome> RunAsync(StudioItem item, string? keywordOverride, string by, bool auto, CancellationToken ct)
    {
        if (!Supports(item.Channel)) return new RankingOutcome(null, "The ranking check is for SEO articles and landing pages.");
        var keyword = (item.TargetKeyword ?? keywordOverride)?.Trim();
        if (string.IsNullOrWhiteSpace(keyword)) return new RankingOutcome(null, "Add a target keyword first.");
        if (keyword.Length > 200) return new RankingOutcome(null, "The keyword is too long.");

        SerpAnalysis? analysis = null;
        var cached = false;
        string? note = null;
        if (!dfs.Settings.Connected)
            note = "The comparison with the top Google results needs DataForSEO, which isn't connected. These are the draft's own on-page checks only.";
        else
        {
            var key = KeywordKey(keyword);
            var existing = await db.Set<SerpAnalysis>().FirstOrDefaultAsync(a => a.Keyword == key, ct);
            if (existing is not null && existing.ExpiresUtc > Now)
            {
                analysis = existing;
                cached = true;
            }
            else if (await AnalysesThisMonthAsync(ct) >= MaxAnalysesPerMonth)
                note = $"This month's limit of {MaxAnalysesPerMonth} ranking comparisons is used up, so only the on-page checks ran.";
            else
            {
                try { analysis = await FetchAsync(key, existing, ct); }
                catch (DataForSeoException e) { note = e.Message + " Only the on-page checks ran."; }
                catch (HttpRequestException) { note = "Couldn't reach DataForSEO, so only the on-page checks ran."; }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { note = "DataForSEO took too long, so only the on-page checks ran."; }
            }
        }

        var facts = analysis is null ? null : new SerpFacts(analysis.PagesRead, analysis.MedianWords,
            JsonSerializer.Deserialize<List<SerpTopic>>(analysis.TopicsJson, JsonSerializerOptions.Web) ?? [], analysis.FaqPages);
        if (analysis is not null && analysis.PagesRead < RankingRules.MinPagesForComparison)
            note = $"Only {analysis.PagesRead} of the top pages could be read, which isn't enough to compare with. On-page checks only.";

        var draft = await DraftFactsAsync(item, keyword, ct);
        var result = RankingRules.Evaluate(draft, facts);
        var pages = analysis is null ? [] : JsonSerializer.Deserialize<List<SerpPageInfo>>(analysis.ResultsJson, JsonSerializerOptions.Web) ?? [];
        var compare = analysis is null ? null : new RankingCompare(analysis.PagesRead, analysis.ResultsFound - analysis.PagesRead,
            analysis.MedianWords, result.DraftWords, facts!.Topics.Select(t => t.Term).ToList(), result.Missing, analysis.FaqPages,
            result.DraftHasFaq, analysis.FetchedUtc, cached, pages);

        var row = await db.Set<DraftRankingCheck>().FirstOrDefaultAsync(r => r.ItemId == item.Id, ct);
        if (row is null) db.Set<DraftRankingCheck>().Add(row = new DraftRankingCheck { ItemId = item.Id });
        row.ItemVersion = item.Version;
        row.Keyword = keyword;
        row.Score = result.Score;
        row.ComparisonUsed = result.ComparisonUsed;
        row.ComparisonNote = result.ComparisonUsed ? null : note;
        row.ChecksJson = JsonSerializer.Serialize(result.Checks, JsonSerializerOptions.Web);
        row.FixesJson = JsonSerializer.Serialize(result.Fixes, JsonSerializerOptions.Web);
        row.CompareJson = compare is null ? null : JsonSerializer.Serialize(compare, JsonSerializerOptions.Web);
        row.SerpAnalysisId = analysis?.Id;
        row.Auto = auto;
        row.CheckedBy = by;
        row.CheckedUtc = Now;
        await db.SaveChangesAsync(ct);
        return new RankingOutcome(row, null);
    }

    private async Task<RankingDraft> DraftFactsAsync(StudioItem item, string keyword, CancellationToken ct)
    {
        string? alt = null;
        if (item.ImageId is { } id)
            alt = await db.Set<MarketingImage>().AsNoTracking().Where(i => i.Id == id).Select(i => i.AltText).FirstOrDefaultAsync(ct);
        var h1 = item.Headline;
        if (string.IsNullOrWhiteSpace(h1))
            h1 = (item.Body ?? "").Replace("\r", "").Split('\n').FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim();
        var slug = WebsitePublisher.Slug(item.Headline ?? item.PageTitle ?? keyword);
        return new RankingDraft(keyword, item.PageTitle, h1, item.Body, item.MetaDescription, slug, item.Headings,
            InternalLinkRules.Count(item.InternalLinks, item.Body), RankingRules.ImageAlts(item.Body, alt, item.ImageId is not null));
    }

    private async Task<SerpAnalysis> FetchAsync(string keyword, SerpAnalysis? old, CancellationToken ct)
    {
        var serp = await dfs.SerpAsync(keyword, "desktop", ct, feature: DataForSeoFeatures.SerpAnalysis, depth: 10);
        var ownHosts = (await db.Set<SeoSite>().AsNoTracking().Select(s => s.Host).ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = serp.Organic.Where(o => o.RankGroup <= 10 && !ownHosts.Contains(o.Domain.StartsWith("www.") ? o.Domain[4..] : o.Domain))
            .OrderBy(o => o.RankGroup).Take(10).ToList();

        var robotsByHost = new Dictionary<string, SeoRobots>(StringComparer.OrdinalIgnoreCase);
        var infos = new List<SerpPageInfo>();
        var headingsPerPage = new List<IReadOnlyList<string>>();
        var words = new List<int>();
        var faq = 0;
        var requests = 0;
        foreach (var r in results)
        {
            ct.ThrowIfCancellationRequested();
            if (!Uri.TryCreate(r.Url, UriKind.Absolute, out var url))
            {
                infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, null, null, 0, false, "Not a web address."));
                continue;
            }
            if (fetcher.IsSample)
            {
                infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, null, null, 0, false, "Pages aren't read in sample mode."));
                continue;
            }
            async Task Pause()
            {
                if (requests++ > 0 && fetcher.Options.DelayMs > 0) await Task.Delay(fetcher.Options.DelayMs, ct);
            }
            if (!robotsByHost.TryGetValue(url.Host, out var robots))
            {
                await Pause();
                var rf = await fetcher.FetchAsync(new Uri(url, "/robots.txt"), ct);
                robots = rf.Ok && rf.StatusCode == 200 ? SeoRobots.Parse(rf.Body, SeoOptions.RobotsToken)
                    : rf.Ok && rf.StatusCode is >= 400 and < 500 ? SeoRobots.AllowAll : SeoRobots.DisallowAll;
                robotsByHost[url.Host] = robots;
            }
            if (!robots.IsAllowed(url))
            {
                infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, null, null, 0, false, "Its robots.txt asks crawlers to stay away."));
                continue;
            }
            await Pause();
            var page = await fetcher.FetchAsync(url, ct);
            if (!page.Ok || page.StatusCode != 200 || !page.IsHtml)
            {
                infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, null, null, 0, false,
                    page.Blocked ?? page.Error ?? (page.StatusCode == 200 ? "Not a web page." : $"It answered {page.StatusCode}.")));
                continue;
            }
            var facts = SeoHtml.Parse(page.Body, page.FinalUrl);
            var headings = RankingRules.HeadingsOf(page.Body);
            var hasFaq = RankingRules.CompetitorHasFaq(page.Body, headings);
            if (facts.WordCount < 100)
            {
                infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, Cut(facts.Title, 100), facts.WordCount, headings.Count, false,
                    "Almost no text without JavaScript."));
                continue;
            }
            words.Add(facts.WordCount);
            headingsPerPage.Add(headings);
            if (hasFaq) faq++;
            infos.Add(new SerpPageInfo(r.RankGroup, r.Url, r.Domain, Cut(facts.Title, 100), facts.WordCount, headings.Count, hasFaq, null));
        }

        var now = Now;
        if (old is not null) db.Set<SerpAnalysis>().Remove(old);
        var topics = RankingRules.CommonTopics(headingsPerPage, keyword);
        var row = new SerpAnalysis
        {
            Keyword = keyword, FetchedUtc = now, ExpiresUtc = now.AddDays(CacheDays), ResultsFound = results.Count, PagesRead = words.Count,
            MedianWords = RankingRules.Median(words), FaqPages = faq, TopicsJson = JsonSerializer.Serialize(topics, JsonSerializerOptions.Web),
        };
        var json = JsonSerializer.Serialize(infos, JsonSerializerOptions.Web);
        while (json.Length > 12000 && infos.Count > 0)
        {
            infos.RemoveAt(infos.Count - 1);
            json = JsonSerializer.Serialize(infos, JsonSerializerOptions.Web);
        }
        row.ResultsJson = json;
        db.Set<SerpAnalysis>().Add(row);
        await db.SaveChangesAsync(ct);
        log.LogInformation("Ranking comparison for a keyword: {Read} of {Found} pages read.", row.PagesRead, row.ResultsFound);
        return row;
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}

public sealed record RankingRunRequest(string? Keyword);

public static partial class MarketingEndpoints
{
    private static void MapRankingEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/studio/items/{id:guid}/ranking", RankingPanel);
        manage.MapPost("/studio/items/{id:guid}/ranking-check", RunRankingCheck);
    }

    private static async Task<object> RankingPanelDataAsync(BackOfficeDbContext db, RankingAnalyser analyser, IConfiguration config,
        StudioItem item, CancellationToken ct)
    {
        var supported = RankingAnalyser.Supports(item.Channel);
        var check = supported ? await db.Set<DraftRankingCheck>().AsNoTracking().FirstOrDefaultAsync(r => r.ItemId == item.Id, ct) : null;
        var website = WebsiteSettings.From(config);
        object? advice = null;
        if (item.Channel == StudioChannels.SeoArticle)
        {
            var query = $"{item.TargetKeyword} {item.PageTitle ?? item.Headline}";
            var uses = InternalLinkRules.ListedUrls(item.InternalLinks).ToList();
            var backlinks = await InternalLinkRules.BacklinkAdviceAsync(db, website, item, ct);
            advice = new
            {
                internalLinks = uses.Count, wanted = InternalLinkRules.Wanted,
                listed = (item.InternalLinks ?? "").Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                backlinks, hasQuery = query.Trim().Length > 0,
                note = "Advice only. Nothing changes on the website: someone adds these links by hand.",
            };
        }
        var used = supported ? await analyser.AnalysesThisMonthAsync(ct) : 0;
        return new
        {
            supported, keyword = item.TargetKeyword, connected = analyser.CanCompare, comparisonsThisMonth = used,
            comparisonLimit = analyser.MaxAnalysesPerMonth, cacheDays = analyser.CacheDays,
            check = check is null ? null : new
            {
                check.Score, check.Keyword, check.ComparisonUsed, check.ComparisonNote, check.Auto, check.CheckedBy, check.CheckedUtc,
                stale = check.ItemVersion != item.Version, check.ItemVersion,
                checks = JsonSerializer.Deserialize<JsonElement>(check.ChecksJson),
                fixes = JsonSerializer.Deserialize<JsonElement>(check.FixesJson),
                compare = check.CompareJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(check.CompareJson),
            },
            advice,
            note = "The score is advice. It never stops a draft being approved.",
        };
    }

    private static async Task<IResult> RankingPanel(Guid id, BackOfficeDbContext db, RankingAnalyser analyser, IConfiguration config,
        CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        return item is null ? NotFound("content") : Results.Ok(await RankingPanelDataAsync(db, analyser, config, item, ct));
    }

    private static async Task<IResult> RunRankingCheck(Guid id, RankingRunRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        RankingAnalyser analyser, IConfiguration config, AuditLog audit, CancellationToken ct)
    {
        var item = await db.Set<StudioItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("content");
        var outcome = await analyser.RunAsync(item, request?.Keyword, StaffName(user), auto: false, ct);
        if (outcome.Problem is not null) return Bad(outcome.Problem);
        await audit.WriteStaffAsync(user, StudioAuditActions.Studio, $"content {item.Id}", AuditStatus.Success,
            $"ranking check {outcome.Check!.Score}/100" + (outcome.Check.ComparisonUsed ? "" : " (on-page only)"));
        return Results.Ok(await RankingPanelDataAsync(db, analyser, config, item, ct));
    }
}
