using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Content refresh: pages losing search clicks (decay), a queue to update them, and the before/after from Search
// Console once a full 28-day period after the refresh is in. Every figure is Search Console's; nothing is estimated.

public static class RefreshStatuses
{
    public const string Queued = "queued";
    public const string InProgress = "in-progress";

    /// <summary>Updated; waiting for a full Search Console period after the refresh.</summary>
    public const string Refreshed = "refreshed";

    /// <summary>The after figures are in.</summary>
    public const string Measured = "measured";

    public const string Dismissed = "dismissed";
    public static readonly string[] All = [Queued, InProgress, Refreshed, Measured, Dismissed];
    public static readonly string[] Open = [Queued, InProgress];
}

public sealed class ContentRefreshItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";

    /// <summary>Our content item published at this address, when there is one.</summary>
    public Guid? ContentId { get; set; }

    public string? Title { get; set; }
    public string Reason { get; set; } = "";
    public string Status { get; set; } = RefreshStatuses.Queued;
    public string? Note { get; set; }

    // Before: the Search Console period current when queued, and updated when marked refreshed.
    public double? BeforeClicks { get; set; }
    public double? BeforeImpressions { get; set; }
    public double? BeforePosition { get; set; }
    public DateOnly? BeforeFrom { get; set; }
    public DateOnly? BeforeTo { get; set; }

    /// <summary>Clicks in the period before that (what the page used to get).</summary>
    public double? PeakClicks { get; set; }

    public DateTime? RefreshedUtc { get; set; }
    public string? RefreshedBy { get; set; }

    // After: the first full Search Console period that starts on or after the refresh.
    public double? AfterClicks { get; set; }
    public double? AfterImpressions { get; set; }
    public double? AfterPosition { get; set; }
    public DateOnly? AfterFrom { get; set; }
    public DateOnly? AfterTo { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class ContentRefreshItemConfiguration : IEntityTypeConfiguration<ContentRefreshItem>
{
    public void Configure(EntityTypeBuilder<ContentRefreshItem> e)
    {
        e.ToTable("MarketingContentRefresh");
        e.HasKey(x => x.Id);
        e.Property(x => x.Url).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Title).HasMaxLength(300);
        e.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Note).HasMaxLength(1000);
        e.Property(x => x.RefreshedBy).HasMaxLength(200);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Url);
        e.HasIndex(x => x.Status);
    }
}

public sealed record LinkSuggestion(string FromUrl, string? FromTitle, string Anchor, string Why);

public sealed record RefreshMeasure(double? ClicksChange, double? ClicksChangePercent, double? PositionChange, string Summary);

public static partial class ContentRefresh
{
    public const int MaxLinkSuggestions = 5;

    /// <summary>
    /// The after figures, once Search Console has a full period that starts on or after the refresh day (a period that
    /// overlaps the refresh would mix old and new). Returns false while waiting.
    /// </summary>
    public static bool TryMeasure(ContentRefreshItem item, SearchConsoleRow? current)
    {
        if (item.RefreshedUtc is not { } refreshed || current is null) return false;
        if (current.StartDate < DateOnly.FromDateTime(refreshed)) return false;
        item.AfterClicks = current.Clicks;
        item.AfterImpressions = current.Impressions;
        item.AfterPosition = Math.Round(current.Position, 1);
        item.AfterFrom = current.StartDate;
        item.AfterTo = current.EndDate;
        item.Status = RefreshStatuses.Measured;
        return true;
    }

    public static RefreshMeasure? Measure(ContentRefreshItem item)
    {
        if (item.AfterClicks is not { } after || item.BeforeClicks is not { } before) return null;
        var change = after - before;
        double? pct = before > 0 ? Math.Round(change * 100 / before, 1) : null;
        // A lower average position is better, so "improved" is a negative change.
        double? pos = item.AfterPosition is { } a && item.BeforePosition is { } b && a > 0 && b > 0 ? Math.Round(a - b, 1) : null;
        var summary = $"{before:0} → {after:0} clicks per 28 days" + (pct is null ? "" : $" ({pct:+0.#;-0.#;0}%)") +
                      (pos is null ? "" : $", average position {item.BeforePosition:0.0} → {item.AfterPosition:0.0}");
        return new RefreshMeasure(change, pct, pos, summary);
    }

    /// <summary>
    /// Pages from the latest crawl that mention a search the target page is found for, so a link with that wording
    /// would help. The crawl doesn't keep each page's links, so a suggestion may already be in place: staff check.
    /// </summary>
    public static List<LinkSuggestion> LinkSuggestions(string targetUrl, IReadOnlyList<string> queries,
        IReadOnlyList<SeoPage> pages)
    {
        var terms = queries.Where(q => q.Length >= 4).Select(q => q.Trim().ToLowerInvariant()).Distinct().Take(10).ToList();
        if (terms.Count == 0) return [];
        return pages.Where(p => p.StatusCode == 200 && !SearchOpportunities.SameUrl(p.Url, targetUrl))
            .Select(p =>
            {
                var text = $"{p.Title} {p.H1} {p.TextSample}".ToLowerInvariant();
                var hit = terms.FirstOrDefault(t => text.Contains(t));
                return (p, hit);
            })
            .Where(x => x.hit is not null)
            .OrderByDescending(x => x.p.Inlinks).ThenBy(x => x.p.Url)
            .Take(MaxLinkSuggestions)
            .Select(x => new LinkSuggestion(x.p.Url, x.p.Title, x.hit!,
                $"This page mentions “{x.hit}”, a search the refreshed page is found for. Link that wording to it."))
            .ToList();
    }

    /// <summary>Measures refreshed pages whose after period has arrived. Called by the daily upkeep.</summary>
    public static async Task<int> MeasureAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var waiting = await db.Set<ContentRefreshItem>().Where(i => i.Status == RefreshStatuses.Refreshed).ToListAsync(ct);
        if (waiting.Count == 0) return 0;
        var current = await db.Set<SearchConsoleRow>().AsNoTracking()
            .Where(r => r.Period == SearchPeriods.Current && r.Query == null).ToListAsync(ct);
        var measured = 0;
        foreach (var item in waiting)
        {
            var row = current.FirstOrDefault(r => SearchOpportunities.SameUrl(r.Page, item.Url));
            // No row at all once a period has passed means no clicks: that's a real (zero) result.
            if (row is null && item.RefreshedUtc is { } r && current.FirstOrDefault() is { } any &&
                any.StartDate >= DateOnly.FromDateTime(r))
                row = new SearchConsoleRow { Page = item.Url, StartDate = any.StartDate, EndDate = any.EndDate };
            if (!TryMeasure(item, row)) continue;
            item.UpdatedUtc = now;
            measured++;
        }
        await db.SaveChangesAsync(ct);
        return measured;
    }

    /// <summary>Decaying pages not already in the queue, for the command centre.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var rows = await db.Set<SearchConsoleRow>().AsNoTracking().ToListAsync(ct);
        var report = SearchOpportunities.Build(rows);
        var list = new List<RecommendationCandidate>();
        if (!report.HasData) return list;
        var queued = await db.Set<ContentRefreshItem>().AsNoTracking()
            .Where(i => i.Status != RefreshStatuses.Dismissed).Select(i => i.Url).ToListAsync(ct);
        foreach (var d in report.Declining.Where(d => !queued.Any(u => SearchOpportunities.SameUrl(u, d.Page))).Take(5))
            list.Add(new(RecommendationSources.ContentRefresh, $"refresh:{d.Page}:{report.To:yyyy-MM}", "content",
                $"Refresh {CommandCentre.ShortUrl(d.Page)}",
                "Search clicks to this page have dropped; updating it (facts, dates, headings, internal links) usually wins them back.",
                $"{d.PreviousClicks:0} → {d.Clicks:0} clicks ({d.ChangePercent:0}%) between the last two 28-day periods " +
                $"(Search Console, to {report.To:d MMM}).",
                d.PreviousClicks >= 100 ? RecommendationImpacts.High : RecommendationImpacts.Medium, "low", false, true,
                "#/marketing/seo/refresh"));
        return list;
    }

    internal static void SnapshotBefore(ContentRefreshItem item, IReadOnlyList<SearchConsoleRow> pageRows)
    {
        var cur = pageRows.FirstOrDefault(r => r.Period == SearchPeriods.Current && SearchOpportunities.SameUrl(r.Page, item.Url));
        var prev = pageRows.FirstOrDefault(r => r.Period == SearchPeriods.Previous && SearchOpportunities.SameUrl(r.Page, item.Url));
        var any = pageRows.FirstOrDefault(r => r.Period == SearchPeriods.Current);
        if (cur is null && any is null) return; // no Search Console data yet: leave the before empty
        item.BeforeClicks = cur?.Clicks ?? 0;
        item.BeforeImpressions = cur?.Impressions ?? 0;
        item.BeforePosition = cur is null ? null : Math.Round(cur.Position, 1);
        item.BeforeFrom = (cur ?? any)!.StartDate;
        item.BeforeTo = (cur ?? any)!.EndDate;
        item.PeakClicks = prev?.Clicks;
    }
}

// ---------- Endpoints ----------

public sealed record RefreshQueueRequest(string? Url, string? Reason);

public sealed record RefreshStatusRequest(string? Status, string? Note);

public static partial class MarketingEndpoints
{
    private static void MapContentRefreshEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/content-refresh", GetContentRefresh);
        manage.MapPost("/content-refresh", QueueContentRefresh);
        manage.MapPost("/content-refresh/{id:guid}/status", SetContentRefreshStatus);
    }

    private static async Task<IResult> GetContentRefresh(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<SearchConsoleRow>().AsNoTracking().ToListAsync(ct);
        var report = SearchOpportunities.Build(rows);
        var items = await db.Set<ContentRefreshItem>().AsNoTracking().OrderByDescending(i => i.UpdatedUtc).Take(200).ToListAsync(ct);
        var published = await db.Set<ContentDraft>().AsNoTracking().Where(d => d.PublishedUrl != null)
            .Select(d => new { d.Id, d.Title, d.PublishedUrl }).ToListAsync(ct);
        var pages = await db.Set<SeoPage>().AsNoTracking().ToListAsync(ct);
        var queries = rows.Where(r => r.Period == SearchPeriods.Current && r.Query != null).ToList();

        object Content(string url) => published.FirstOrDefault(p => SearchOpportunities.SameUrl(p.PublishedUrl!, url)) is { } c
            ? new { c.Id, c.Title }
            : null!;

        return Results.Ok(new
        {
            hasData = report.HasData,
            report.From, report.To,
            decaying = report.Declining.Select(d => new
            {
                d.Page, d.Clicks, d.PreviousClicks, d.ChangePercent, d.Position, d.PreviousPosition,
                content = Content(d.Page),
                queued = items.Any(i => i.Status != RefreshStatuses.Dismissed && SearchOpportunities.SameUrl(i.Url, d.Page)),
            }),
            items = items.Select(i => new
            {
                i.Id, i.Url, i.ContentId, i.Title, i.Reason, i.Status, i.Note, i.BeforeClicks, i.BeforeImpressions,
                i.BeforePosition, i.BeforeFrom, i.BeforeTo, i.PeakClicks, i.RefreshedUtc, i.RefreshedBy, i.AfterClicks,
                i.AfterImpressions, i.AfterPosition, i.AfterFrom, i.AfterTo, i.CreatedBy, i.CreatedUtc, i.UpdatedUtc,
                measure = ContentRefresh.Measure(i),
                links = RefreshStatuses.Open.Contains(i.Status)
                    ? ContentRefresh.LinkSuggestions(i.Url,
                        queries.Where(q => SearchOpportunities.SameUrl(q.Page, i.Url)).OrderByDescending(q => q.Impressions)
                            .Select(q => q.Query!).ToList(), pages)
                    : [],
            }),
            hasCrawl = pages.Count > 0,
            note = "Clicks and positions are Search Console's 28-day totals and averages. The after figures use the first " +
                   "full period that starts after the refresh, so they appear about a month later.",
        });
    }

    private static async Task<IResult> QueueContentRefresh(RefreshQueueRequest request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var url = Clean(request.Url, 2000);
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            return Bad("Enter the page's full address (https://…).");
        var existing = await db.Set<ContentRefreshItem>()
            .Where(i => RefreshStatuses.Open.Contains(i.Status) || i.Status == RefreshStatuses.Refreshed).ToListAsync(ct);
        if (existing.Any(i => SearchOpportunities.SameUrl(i.Url, url))) return Problem(409, "That page is already in the refresh queue.");
        var now = Now(clock);
        var item = new ContentRefreshItem
        {
            Url = url, Reason = Clean(request.Reason, 1000) ?? "Queued by staff.", CreatedBy = StaffName(user),
            CreatedUtc = now, UpdatedUtc = now,
        };
        var content = await db.Set<ContentDraft>().AsNoTracking().Where(d => d.PublishedUrl != null)
            .Select(d => new { d.Id, d.Title, d.PublishedUrl }).ToListAsync(ct);
        if (content.FirstOrDefault(c => SearchOpportunities.SameUrl(c.PublishedUrl!, url)) is { } c)
        {
            item.ContentId = c.Id;
            item.Title = c.Title.Length > 300 ? c.Title[..300] : c.Title;
        }
        ContentRefresh.SnapshotBefore(item, await db.Set<SearchConsoleRow>().AsNoTracking().Where(r => r.Query == null).ToListAsync(ct));
        db.Set<ContentRefreshItem>().Add(item);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, "marketing.refresh.queued", url, AuditStatus.Success, null);
        return Results.Ok(new { item.Id });
    }

    private static async Task<IResult> SetContentRefreshStatus(Guid id, RefreshStatusRequest request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var item = await db.Set<ContentRefreshItem>().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return NotFound("refresh");
        var status = request.Status?.Trim().ToLowerInvariant();
        if (status is not (RefreshStatuses.Queued or RefreshStatuses.InProgress or RefreshStatuses.Refreshed or RefreshStatuses.Dismissed))
            return Bad("Choose queued, in-progress, refreshed or dismissed.");
        var now = Now(clock);
        if (status == RefreshStatuses.Refreshed && item.Status != RefreshStatuses.Refreshed)
        {
            // The before is the latest full period before the refresh.
            ContentRefresh.SnapshotBefore(item, await db.Set<SearchConsoleRow>().AsNoTracking().Where(r => r.Query == null).ToListAsync(ct));
            item.RefreshedUtc = now;
            item.RefreshedBy = StaffName(user);
            item.AfterClicks = item.AfterImpressions = item.AfterPosition = null;
            item.AfterFrom = item.AfterTo = null;
        }
        item.Status = status;
        if (Clean(request.Note, 1000) is { } note) item.Note = note;
        item.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, "marketing.refresh." + status, item.Url, AuditStatus.Success, null);
        return Results.Ok(new { item.Id, item.Status });
    }
}
