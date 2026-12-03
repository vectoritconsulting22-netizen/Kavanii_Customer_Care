using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// A Search Console row kept for the opportunity reports: one page (Query null) or one query on one page, for the
/// current 28 days or the 28 before. Replaced each day; every number is exactly what Search Console returned.
/// </summary>
public sealed class SearchConsoleRow
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>current or previous.</summary>
    public string Period { get; set; } = SearchPeriods.Current;

    public string? Query { get; set; }
    public string Page { get; set; } = "";
    public double Clicks { get; set; }
    public double Impressions { get; set; }
    public double Ctr { get; set; }

    /// <summary>Search Console's average position (not a rank).</summary>
    public double Position { get; set; }

    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public DateTime FetchedUtc { get; set; }
}

public static class SearchPeriods
{
    public const string Current = "current";
    public const string Previous = "previous";
    public const int Days = 28;
}

/// <summary>The keyword-to-page register: which page should rank for a keyword, and which one actually does.</summary>
public sealed class KeywordPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Keyword { get; set; } = "";

    /// <summary>The page we want to rank (set by staff), if any.</summary>
    public string? TargetUrl { get; set; }

    /// <summary>The page Search Console shows most for this keyword (most impressions), if any.</summary>
    public string? RankingUrl { get; set; }

    public double? Position { get; set; }
    public double? Impressions { get; set; }
    public double? Clicks { get; set; }

    /// <summary>How many of our pages showed for it with a real share of impressions (2+ suggests cannibalisation).</summary>
    public int PagesShowing { get; set; }

    public string? Note { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? CheckedUtc { get; set; }
}

public sealed class SearchConsoleRowConfiguration : IEntityTypeConfiguration<SearchConsoleRow>
{
    public void Configure(EntityTypeBuilder<SearchConsoleRow> e)
    {
        e.ToTable("MarketingSearchConsoleRow");
        e.HasKey(x => x.Id);
        e.Property(x => x.Period).HasMaxLength(10).IsRequired();
        e.Property(x => x.Query).HasMaxLength(400);
        e.Property(x => x.Page).HasMaxLength(500).IsRequired();
        e.HasIndex(x => new { x.Period, x.Query });
    }
}

public sealed class KeywordPageConfiguration : IEntityTypeConfiguration<KeywordPage>
{
    public void Configure(EntityTypeBuilder<KeywordPage> e)
    {
        e.ToTable("MarketingKeywordPage");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Keyword).IsUnique();
        e.Property(x => x.TargetUrl).HasMaxLength(500);
        e.Property(x => x.RankingUrl).HasMaxLength(500);
        e.Property(x => x.Note).HasMaxLength(500);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed record LowCtrPage(string Page, double Impressions, double Clicks, double Ctr, double Position, double ExpectedCtr);

public sealed record StrikingQuery(string Query, string Page, double Impressions, double Clicks, double Position);

public sealed record DecliningPage(string Page, double Clicks, double PreviousClicks, double ChangePercent, double Position,
    double PreviousPosition);

public sealed record CannibalQuery(string Query, double Impressions, IReadOnlyList<CannibalPage> Pages);

public sealed record CannibalPage(string Page, double Impressions, double Clicks, double Position);

public sealed record SearchOpportunityReport(bool HasData, DateOnly? From, DateOnly? To, DateTime? FetchedUtc,
    IReadOnlyList<LowCtrPage> LowCtr, IReadOnlyList<StrikingQuery> StrikingDistance, IReadOnlyList<DecliningPage> Declining,
    IReadOnlyList<CannibalQuery> Cannibalisation, IReadOnlyList<string> Notes);

public static partial class SearchOpportunities
{
    public const double MinImpressionsLowCtr = 100;
    public const double MinImpressionsStriking = 30;
    public const double MinPreviousClicksDecline = 20;
    public const double DeclinePercent = 30;
    public const double MinImpressionsCannibal = 10;

    /// <summary>
    /// A typical click-through rate for an average position (a rough industry curve, used only to spot pages well below
    /// it; it isn't Kavanii data).
    /// </summary>
    public static double ExpectedCtr(double position) => position switch
    {
        < 1.5 => 0.28,
        < 2.5 => 0.15,
        < 3.5 => 0.11,
        < 4.5 => 0.08,
        < 5.5 => 0.065,
        < 6.5 => 0.05,
        < 7.5 => 0.04,
        < 8.5 => 0.033,
        < 10.5 => 0.025,
        < 20.5 => 0.01,
        _ => 0.005,
    };

    public static readonly string[] Notes =
    [
        "All numbers are Search Console's, for the last 28 days of final data against the 28 before. Positions are averages, not ranks.",
        "Low click-through compares each page with a typical rate for its average position (an industry rule of thumb, not Kavanii data).",
        "Striking distance: searches where a page averages position 4 to 20, close enough to page one that improving the page can move it.",
    ];

    public static SearchOpportunityReport Build(IReadOnlyList<SearchConsoleRow> rows)
    {
        if (rows.Count == 0) return new(false, null, null, null, [], [], [], [], Notes);
        var current = rows.Where(r => r.Period == SearchPeriods.Current).ToList();
        var pages = current.Where(r => r.Query is null).ToList();
        var pairs = current.Where(r => r.Query is not null).ToList();
        var previousPages = rows.Where(r => r.Period == SearchPeriods.Previous && r.Query is null)
            .GroupBy(r => r.Page).ToDictionary(g => g.Key, g => g.First());

        var lowCtr = pages.Where(p => p.Impressions >= MinImpressionsLowCtr && p.Position <= 20 && p.Ctr < ExpectedCtr(p.Position) / 2)
            .OrderByDescending(p => p.Impressions * (ExpectedCtr(p.Position) - p.Ctr))
            .Select(p => new LowCtrPage(p.Page, p.Impressions, p.Clicks, Math.Round(p.Ctr, 4), Math.Round(p.Position, 1),
                ExpectedCtr(p.Position)))
            .Take(25).ToList();
        var striking = pairs.Where(p => p.Position is >= 4 and <= 20 && p.Impressions >= MinImpressionsStriking)
            .OrderByDescending(p => p.Impressions / p.Position)
            .Select(p => new StrikingQuery(p.Query!, p.Page, p.Impressions, p.Clicks, Math.Round(p.Position, 1)))
            .Take(40).ToList();
        var declining = pages.Select(p => (p, prev: previousPages.GetValueOrDefault(p.Page)))
            .Where(x => x.prev is { Clicks: >= MinPreviousClicksDecline } && x.p.Clicks <= x.prev.Clicks * (1 - DeclinePercent / 100))
            .Select(x => new DecliningPage(x.p.Page, x.p.Clicks, x.prev!.Clicks,
                Math.Round((x.p.Clicks - x.prev.Clicks) * 100 / x.prev.Clicks, 1), Math.Round(x.p.Position, 1),
                Math.Round(x.prev.Position, 1)))
            .Concat(previousPages.Values.Where(prev => prev.Clicks >= MinPreviousClicksDecline && pages.All(p => p.Page != prev.Page))
                .Select(prev => new DecliningPage(prev.Page, 0, prev.Clicks, -100, 0, Math.Round(prev.Position, 1))))
            .OrderBy(d => d.ChangePercent).ThenByDescending(d => d.PreviousClicks).Take(25).ToList();
        var cannibal = pairs.GroupBy(p => p.Query!).Select(g =>
            {
                var total = g.Sum(x => x.Impressions);
                var showing = g.Where(x => x.Impressions >= MinImpressionsCannibal && x.Impressions >= total * 0.2)
                    .OrderByDescending(x => x.Impressions).ToList();
                return (query: g.Key, total, showing);
            })
            .Where(x => x.showing.Count >= 2)
            .OrderByDescending(x => x.total)
            .Select(x => new CannibalQuery(x.query, x.total, x.showing
                .Select(p => new CannibalPage(p.Page, p.Impressions, p.Clicks, Math.Round(p.Position, 1))).ToList()))
            .Take(25).ToList();
        var any = current.FirstOrDefault() ?? rows[0];
        return new(true, any.StartDate, any.EndDate, rows.Max(r => r.FetchedUtc), lowCtr, striking, declining, cannibal, Notes);
    }

    /// <summary>Same address, ignoring case and a trailing slash.</summary>
    public static bool SameUrl(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The page Search Console shows most for a keyword, from the stored rows (null when it doesn't show).</summary>
    public static (string Page, double Impressions, double Clicks, double Position, int PagesShowing)? RankingPage(
        IEnumerable<SearchConsoleRow> pairsForKeyword)
    {
        var list = pairsForKeyword.ToList();
        if (list.Count == 0) return null;
        var total = list.Sum(x => x.Impressions);
        var top = list.OrderByDescending(x => x.Impressions).First();
        var showing = list.Count(x => x.Impressions >= MinImpressionsCannibal && x.Impressions >= total * 0.2);
        return (top.Page, top.Impressions, top.Clicks, Math.Round(top.Position, 1), Math.Max(1, showing));
    }

    /// <summary>
    /// Fetches the last 28 days of final data (and the 28 before) by page and by query and page, replacing what's stored,
    /// then refreshes the keyword-to-page register. Called by the daily upkeep when Search Console is connected.
    /// </summary>
    public static async Task<int> RefreshAsync(BackOfficeDbContext db, GoogleReportsClient reports, MarketingSettings settings,
        DateTime now, CancellationToken ct)
    {
        var end = DateOnly.FromDateTime(now).AddDays(-3);
        var start = end.AddDays(-(SearchPeriods.Days - 1));
        var prevEnd = start.AddDays(-1);
        var prevStart = prevEnd.AddDays(-(SearchPeriods.Days - 1));
        var pages = await reports.SearchAnalyticsKeysAsync(settings, ["page"], start, end, 1000, ct);
        var prevPages = await reports.SearchAnalyticsKeysAsync(settings, ["page"], prevStart, prevEnd, 1000, ct);
        var pairs = await reports.SearchAnalyticsKeysAsync(settings, ["query", "page"], start, end, 5000, ct);

        await db.Set<SearchConsoleRow>().ExecuteDeleteAsync(ct);
        SearchConsoleRow Row(SearchKeysRow r, string period, string? query, string page, DateOnly from, DateOnly to) => new()
        {
            Period = period, Query = Cut(query, 400), Page = Cut(page, 500)!, Clicks = r.Clicks, Impressions = r.Impressions,
            Ctr = r.Ctr, Position = r.Position, StartDate = from, EndDate = to, FetchedUtc = now,
        };
        foreach (var r in pages) db.Set<SearchConsoleRow>().Add(Row(r, SearchPeriods.Current, null, r.Keys[0], start, end));
        foreach (var r in prevPages) db.Set<SearchConsoleRow>().Add(Row(r, SearchPeriods.Previous, null, r.Keys[0], prevStart, prevEnd));
        foreach (var r in pairs.Where(r => r.Keys.Count >= 2))
            db.Set<SearchConsoleRow>().Add(Row(r, SearchPeriods.Current, r.Keys[0].Trim().ToLowerInvariant(), r.Keys[1], start, end));
        await db.SaveChangesAsync(ct);
        await RefreshRegisterAsync(db, now, ct);
        return pages.Count + prevPages.Count + pairs.Count;
    }

    /// <summary>
    /// Fills the register's "ranking page" for every keyword in it and every tracked keyword, from the stored rows. A
    /// keyword Search Console doesn't show for gets no ranking page (never a guess).
    /// </summary>
    public static async Task RefreshRegisterAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var tracked = await db.Set<KeywordTrack>().AsNoTracking().Select(k => new { k.Keyword, k.TargetPage }).ToListAsync(ct);
        var register = await db.Set<KeywordPage>().ToDictionaryAsync(k => k.Keyword, ct);
        foreach (var t in tracked)
        {
            var key = t.Keyword.Trim().ToLowerInvariant();
            if (register.ContainsKey(key)) continue;
            var row = new KeywordPage { Keyword = key, TargetUrl = t.TargetPage, UpdatedBy = "System", UpdatedUtc = now };
            db.Set<KeywordPage>().Add(row);
            register[key] = row;
        }
        var keys = register.Keys.ToList();
        var pairs = (await db.Set<SearchConsoleRow>().AsNoTracking()
                .Where(r => r.Period == SearchPeriods.Current && r.Query != null && keys.Contains(r.Query)).ToListAsync(ct))
            .ToLookup(r => r.Query!);
        foreach (var k in register.Values)
        {
            var top = RankingPage(pairs[k.Keyword]);
            k.RankingUrl = top?.Page;
            k.Position = top?.Position;
            k.Impressions = top?.Impressions;
            k.Clicks = top?.Clicks;
            k.PagesShowing = top?.PagesShowing ?? 0;
            k.CheckedUtc = now;
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Before writing a new page for a keyword: the existing page that already shows for it (from the register or Search
    /// Console), so staff can update that instead. Null when nothing shows for it.
    /// </summary>
    public static async Task<ExistingPage?> ExistingPageAsync(BackOfficeDbContext db, string? keyword, CancellationToken ct)
    {
        var key = keyword?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(key)) return null;
        var reg = await db.Set<KeywordPage>().AsNoTracking().FirstOrDefaultAsync(k => k.Keyword == key, ct);
        if (reg?.TargetUrl is { } target && reg.RankingUrl is null)
            return new ExistingPage(key, target, null, null, "It's the page chosen for this keyword in the register.");
        if (reg?.RankingUrl is { } url)
            return new ExistingPage(key, url, reg.Position, reg.Impressions,
                $"It already shows in Google for “{key}” (average position {reg.Position:0.0}, {reg.Impressions:0} impressions in 28 days).");
        var top = RankingPage(await db.Set<SearchConsoleRow>().AsNoTracking()
            .Where(r => r.Period == SearchPeriods.Current && r.Query == key).ToListAsync(ct));
        return top is { } t
            ? new ExistingPage(key, t.Page, t.Position, t.Impressions,
                $"It already shows in Google for “{key}” (average position {t.Position:0.0}, {t.Impressions:0} impressions in 28 days).")
            : null;
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

public sealed record ExistingPage(string Keyword, string Url, double? Position, double? Impressions, string Why);

public static partial class SearchOpportunities
{
    /// <summary>The strongest few opportunities, for the command centre.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var rows = await db.Set<SearchConsoleRow>().AsNoTracking().ToListAsync(ct);
        var report = Build(rows);
        var list = new List<RecommendationCandidate>();
        if (!report.HasData) return list;
        var month = $"{now:yyyy-MM}";
        foreach (var p in report.LowCtr.Take(5))
            list.Add(new(RecommendationSources.SearchOpportunity, $"low-ctr:{p.Page}:{month}", "seo",
                $"Rewrite the title and description of {CommandCentre.ShortUrl(p.Page)}",
                "It shows in Google a lot but few people click: a clearer title and description should earn more clicks.",
                $"{p.Impressions:0} impressions, {p.Clicks:0} clicks ({p.Ctr:P1}) at average position {p.Position:0.0}; " +
                $"typical for that position is about {p.ExpectedCtr:P0}. Search Console, {report.From:d MMM} to {report.To:d MMM}.",
                RecommendationImpacts.High, "low", false, true, "#/marketing/seo/opportunities"));
        foreach (var q in report.StrikingDistance.Take(5))
            list.Add(new(RecommendationSources.SearchOpportunity, $"striking:{q.Query}:{month}", "seo",
                $"Improve {CommandCentre.ShortUrl(q.Page)} for “{q.Query}”",
                "This page is close to page one for a real search; updating it (content, headings, internal links) is cheaper than a new page.",
                $"Average position {q.Position:0.0}, {q.Impressions:0} impressions, {q.Clicks:0} clicks in 28 days (Search Console).",
                RecommendationImpacts.Medium, "low", false, true, "#/marketing/seo/opportunities"));
        foreach (var c in report.Cannibalisation.Take(3))
            list.Add(new(RecommendationSources.SearchOpportunity, $"cannibal:{c.Query}:{month}", "seo",
                $"Choose one page for “{c.Query}”",
                "Several of our pages compete for the same search, which splits their strength. Pick one in the keyword register and link the others to it.",
                string.Join("; ", c.Pages.Select(p => $"{CommandCentre.ShortUrl(p.Page)}: {p.Impressions:0} impressions, position {p.Position:0.0}")),
                RecommendationImpacts.Medium, "low", false, true, "#/marketing/seo/opportunities"));
        return list;
    }
}

// ---------- Endpoints ----------

public sealed record KeywordPageRequest(string? Keyword, string? TargetUrl, string? Note);

public static partial class MarketingEndpoints
{
    private static void MapSearchOpportunityEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/seo/opportunities", GetSearchOpportunities);
        view.MapGet("/seo/register", GetKeywordRegister);
        view.MapGet("/seo/existing-page", GetExistingPage);
        manage.MapPut("/seo/register", PutKeywordPage);
        manage.MapDelete("/seo/register/{id:guid}", DeleteKeywordPage);
        manage.MapPost("/seo/opportunities/refresh", RefreshSearchOpportunities);
    }

    private static async Task<IResult> GetSearchOpportunities(BackOfficeDbContext db, MarketingSettings settings, CancellationToken ct)
    {
        var rows = await db.Set<SearchConsoleRow>().AsNoTracking().ToListAsync(ct);
        return Results.Ok(new { connected = settings.SearchConsole.Connected, report = SearchOpportunities.Build(rows) });
    }

    private static async Task<IResult> RefreshSearchOpportunities(ClaimsPrincipal user, BackOfficeDbContext db,
        GoogleReportsClient reports, MarketingSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        await Google(async () =>
        {
            var count = await SearchOpportunities.RefreshAsync(db, reports, settings, Now(clock), ct);
            await audit.WriteStaffAsync(user, "marketing.search-console", null, AuditStatus.Success, $"{count} rows refreshed");
            var rows = await db.Set<SearchConsoleRow>().AsNoTracking().ToListAsync(ct);
            return Results.Ok(new { connected = true, report = SearchOpportunities.Build(rows) });
        });

    private static async Task<IResult> GetKeywordRegister(BackOfficeDbContext db, CancellationToken ct)
    {
        var items = await db.Set<KeywordPage>().AsNoTracking().OrderBy(k => k.Keyword).ToListAsync(ct);
        return Results.Ok(new
        {
            items = items.Select(k => new
            {
                k.Id, k.Keyword, k.TargetUrl, k.RankingUrl, k.Position, k.Impressions, k.Clicks, k.PagesShowing, k.Note,
                k.UpdatedBy, k.UpdatedUtc, k.CheckedUtc,
                mismatch = k.TargetUrl is not null && k.RankingUrl is not null && !SameUrl(k.TargetUrl, k.RankingUrl),
                cannibalised = k.PagesShowing >= 2,
            }),
        });
    }

    private static async Task<IResult> GetExistingPage(string? keyword, BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(new { existing = await SearchOpportunities.ExistingPageAsync(db, keyword, ct) });

    private static async Task<IResult> PutKeywordPage(KeywordPageRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var keyword = Clean(r?.Keyword, 200)?.ToLowerInvariant();
        if (keyword is null) return Bad("Enter the keyword.");
        var target = Clean(r!.TargetUrl, 500);
        if (target is not null && !Uri.TryCreate(target, UriKind.Absolute, out _)) return Bad("Enter the full page address, starting https://.");
        var row = await db.Set<KeywordPage>().FirstOrDefaultAsync(k => k.Keyword == keyword, ct);
        if (row is null) db.Set<KeywordPage>().Add(row = new KeywordPage { Keyword = keyword });
        row.TargetUrl = target;
        row.Note = Clean(r.Note, 500);
        row.UpdatedBy = StaffName(user);
        row.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await SearchOpportunities.RefreshRegisterAsync(db, Now(clock), ct);
        return Results.Ok(row);
    }

    private static async Task<IResult> DeleteKeywordPage(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var n = await db.Set<KeywordPage>().Where(k => k.Id == id).ExecuteDeleteAsync(ct);
        return n == 0 ? NotFound("keyword") : Results.NoContent();
    }

    internal static bool SameUrl(string a, string b) => SearchOpportunities.SameUrl(a, b);
}
