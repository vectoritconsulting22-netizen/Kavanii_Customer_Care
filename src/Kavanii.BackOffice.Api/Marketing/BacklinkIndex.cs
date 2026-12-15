using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Backlink index from DataForSEO's Backlinks API: a monthly (or on demand) snapshot of who links to each site. Every number
// is DataForSEO's, stored with when it was fetched. The "review" list is advice only: nothing is disavowed for you.

/// <summary>One fetch of the backlink profile of a site on a day.</summary>
public sealed class BacklinkSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }
    public string Host { get; set; } = "";
    public DateOnly Date { get; set; }
    public long TotalBacklinks { get; set; }
    public int ReferringDomains { get; set; }

    /// <summary>DataForSEO rank of the site, 0 to 100.</summary>
    public int? Rank { get; set; }

    /// <summary>DataForSEO's spam score for the whole profile (0 to 100).</summary>
    public int? SpamScore { get; set; }

    /// <summary>Referring domains first seen in the 30 days before the snapshot; null when that request wasn't made.</summary>
    public int? NewDomains30 { get; set; }

    public int? LostDomains30 { get; set; }
    public DateTime FetchedUtc { get; set; }
}

/// <summary>A referring domain in a snapshot: the top ones by rank, the new ones, the lost ones and the high spam score ones.</summary>
public sealed class BacklinkDomain
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SnapshotId { get; set; }
    public string Domain { get; set; } = "";
    public int? Rank { get; set; }
    public long Backlinks { get; set; }
    public int? SpamScore { get; set; }
    public DateTime? FirstSeen { get; set; }
    public DateTime? LostDate { get; set; }

    /// <summary>"live" or "lost".</summary>
    public string Status { get; set; } = "live";
}

public sealed class BacklinkIndexConfiguration : IEntityTypeConfiguration<BacklinkSnapshot>, IEntityTypeConfiguration<BacklinkDomain>
{
    public void Configure(EntityTypeBuilder<BacklinkSnapshot> e)
    {
        e.ToTable("SeoBacklinkSnapshot");
        e.HasKey(x => x.Id);
        e.Property(x => x.Host).HasMaxLength(253).IsRequired();
        e.HasIndex(x => new { x.SiteId, x.Date }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<BacklinkDomain> e)
    {
        e.ToTable("SeoBacklinkDomain");
        e.HasKey(x => x.Id);
        e.Property(x => x.Domain).HasMaxLength(253).IsRequired();
        e.Property(x => x.Status).HasMaxLength(10).IsRequired();
        e.HasIndex(x => x.SnapshotId);
    }
}

public sealed record BacklinkSummary(long Backlinks, int ReferringDomains, int? Rank, int? SpamScore);

public sealed record RefDomain(string Domain, int? Rank, long Backlinks, int? SpamScore, DateTime? FirstSeen, DateTime? LostDate);

public sealed record RefDomainPage(IReadOnlyList<RefDomain> Items, int Total);

public sealed partial class DataForSeoClient
{
    private static string Utc(DateTime d) => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " +00:00";

    public async Task<BacklinkSummary?> BacklinkSummaryAsync(string target, CancellationToken ct)
    {
        var body = new JsonArray(new JsonObject { ["target"] = target, ["rank_scale"] = "one_hundred", ["include_subdomains"] = true });
        var o = (await PostAsync("backlinks/summary/live", body, DataForSeoFeatures.Backlinks, ct)).OfType<JsonObject>().FirstOrDefault();
        if (o is null) return null;
        return new BacklinkSummary((long)(Dec(o["backlinks"]) ?? 0), Int(o["referring_domains"]) ?? 0, Int(o["rank"]),
            Int(o["backlinks_spam_score"]));
    }

    /// <summary>
    /// Referring domains (backlinks/referring_domains/live). <paramref name="status"/> is "live" or "lost"; filters are DataForSEO
    /// filter arrays such as ["first_seen", "&gt;", "2026-11-15 00:00:00 +00:00"].
    /// </summary>
    public async Task<RefDomainPage> ReferringDomainsAsync(string target, string status, int limit, string orderBy, JsonArray? filters,
        CancellationToken ct)
    {
        var o = new JsonObject
        {
            ["target"] = target, ["limit"] = Math.Clamp(limit, 1, 1000), ["backlinks_status_type"] = status, ["rank_scale"] = "one_hundred",
            ["order_by"] = new JsonArray(orderBy),
        };
        if (filters is not null) o["filters"] = filters;
        var result = (await PostAsync("backlinks/referring_domains/live", new JsonArray(o), DataForSeoFeatures.Backlinks, ct))
            .OfType<JsonObject>().FirstOrDefault();
        var items = new List<RefDomain>();
        if (result?["items"] is JsonArray arr)
            foreach (var i in arr.OfType<JsonObject>())
                if (SeoDataRules.Domain(Str(i["domain"])) is { } d)
                    items.Add(new RefDomain(d, Int(i["rank"]), (long)(Dec(i["backlinks"]) ?? 0), Int(i["backlinks_spam_score"]),
                        When(i["first_seen"]), When(i["lost_date"])));
        return new RefDomainPage(items, Int(result?["total_count"]) ?? items.Count);
    }

    private static DateTime? When(JsonNode? n) =>
        Str(n) is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d : null;

    public static JsonArray Filter(string field, string op, string value) => new(field, op, value);

    public static JsonArray Filter(string field, string op, int value) => new(field, op, value);

    public static string FilterDate(DateTime d) => Utc(d);
}

public static class BacklinkIndex
{
    /// <summary>At or above this domain spam score a referring domain goes on the review list. DataForSEO's score runs 0 to 100.</summary>
    public const int ReviewSpamScore = 50;

    public const int TopDomains = 300;
    public const int ListLimit = 100;

    public static async Task<BacklinkSnapshot> SnapshotAsync(BackOfficeDbContext db, DataForSeoClient client, SeoSite site, DateTime now,
        CancellationToken ct)
    {
        var summary = await client.BacklinkSummaryAsync(site.Host, ct)
                      ?? throw new DataForSeoException("DataForSEO had no backlink data for " + site.Host + ".");
        var since = now.AddDays(-30);
        var domains = new Dictionary<(string, string), RefDomain>();
        void Add(IEnumerable<RefDomain> items, string status)
        {
            foreach (var d in items) domains.TryAdd((d.Domain, status), d);
        }

        int? newCount = null, lostCount = null;
        try
        {
            var top = await client.ReferringDomainsAsync(site.Host, "live", TopDomains, "rank,desc", null, ct);
            Add(top.Items, "live");
            var fresh = await client.ReferringDomainsAsync(site.Host, "live", ListLimit, "first_seen,desc",
                DataForSeoClient.Filter("first_seen", ">", DataForSeoClient.FilterDate(since)), ct);
            Add(fresh.Items, "live");
            newCount = fresh.Total;
            var lost = await client.ReferringDomainsAsync(site.Host, "lost", ListLimit, "lost_date,desc",
                DataForSeoClient.Filter("lost_date", ">", DataForSeoClient.FilterDate(since)), ct);
            Add(lost.Items, "lost");
            lostCount = lost.Total;
            var spammy = await client.ReferringDomainsAsync(site.Host, "live", ListLimit, "backlinks_spam_score,desc",
                DataForSeoClient.Filter("backlinks_spam_score", ">=", ReviewSpamScore), ct);
            Add(spammy.Items, "live");
        }
        catch (DataForSeoException e) when (e.LimitReached)
        {
            // The month's backlinks limit ran out part-way: keep what we have. Missing counts stay empty, never guessed.
        }

        var date = DateOnly.FromDateTime(now);
        var snap = await db.Set<BacklinkSnapshot>().FirstOrDefaultAsync(s => s.SiteId == site.Id && s.Date == date, ct);
        if (snap is null)
        {
            snap = new BacklinkSnapshot { SiteId = site.Id, Date = date };
            db.Set<BacklinkSnapshot>().Add(snap);
        }
        else db.Set<BacklinkDomain>().RemoveRange(await db.Set<BacklinkDomain>().Where(d => d.SnapshotId == snap.Id).ToListAsync(ct));
        snap.Host = site.Host;
        snap.TotalBacklinks = summary.Backlinks;
        snap.ReferringDomains = summary.ReferringDomains;
        snap.Rank = summary.Rank;
        snap.SpamScore = summary.SpamScore;
        snap.NewDomains30 = newCount;
        snap.LostDomains30 = lostCount;
        snap.FetchedUtc = now;
        foreach (var ((domain, status), d) in domains)
            db.Set<BacklinkDomain>().Add(new BacklinkDomain
            {
                SnapshotId = snap.Id, Domain = domain, Rank = d.Rank, Backlinks = d.Backlinks, SpamScore = d.SpamScore,
                FirstSeen = d.FirstSeen, LostDate = d.LostDate, Status = status,
            });
        await db.SaveChangesAsync(ct);
        return snap;
    }

    /// <summary>The monthly run: one snapshot per site (up to 3) when none has been taken this month and the limit has room.</summary>
    public static async Task<string?> MonthlyAsync(BackOfficeDbContext db, DataForSeoClient client, DateTime now, ILogger log, CancellationToken ct)
    {
        if (!client.Settings.Connected) return null;
        var month = DateOnly.FromDateTime(DataForSeoClient.MonthStart(now));
        var sites = await db.Set<SeoSite>().AsNoTracking().OrderBy(s => s.CreatedUtc).Take(3).ToListAsync(ct);
        var have = (await db.Set<BacklinkSnapshot>().AsNoTracking().Where(s => s.Date >= month).Select(s => s.SiteId).ToListAsync(ct)).ToHashSet();
        foreach (var site in sites.Where(s => !have.Contains(s.Id)))
        {
            if (!await client.CanSpendAsync(DataForSeoFeatures.Backlinks, ct)) return "The backlinks limit for this month is used up.";
            try { await SnapshotAsync(db, client, site, now, ct); }
            catch (DataForSeoException e)
            {
                log.LogWarning("The backlink snapshot for {Host} stopped: {Error}", site.Host, e.Message);
                return e.Message;
            }
        }
        return null;
    }

    /// <summary>Domains to look at: a high spam score, in the latest snapshot. Advice only.</summary>
    public static List<BacklinkDomain> ReviewList(IEnumerable<BacklinkDomain> domains) =>
        domains.Where(d => d.Status == "live" && d.SpamScore >= ReviewSpamScore).OrderByDescending(d => d.SpamScore).ThenBy(d => d.Domain).ToList();

    public static string DisavowFile(string host, IEnumerable<BacklinkDomain> review, DateTime now)
    {
        var b = new StringBuilder();
        b.Append("# Disavow file for ").Append(host).Append(", made ").Append(now.ToString("d MMM yyyy", CultureInfo.InvariantCulture)).Append('\n');
        b.Append("# From DataForSEO spam scores of ").Append(ReviewSpamScore).Append(" or more. A high score is a hint, not proof.\n");
        b.Append("# Google says most sites never need to disavow. Only upload this to Google if you're sure these links are paid or spam.\n");
        foreach (var d in review) b.Append("domain:").Append(d.Domain).Append('\n');
        return b.ToString();
    }
}

public sealed record BacklinkSnapshotRequest(Guid? SiteId);

public static partial class MarketingEndpoints
{
    private static void MapBacklinkIndexEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/seo/backlink-index", BacklinkIndexOverview);
        view.MapGet("/seo/backlink-index/disavow", BacklinkIndexDisavow);
        manage.MapPost("/seo/backlink-index/snapshot", BacklinkIndexSnapshot);
    }

    private static async Task<SeoSite?> IndexSite(BackOfficeDbContext db, Guid? siteId, CancellationToken ct) =>
        siteId is { } id
            ? await db.Set<SeoSite>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct)
            : await db.Set<SeoSite>().AsNoTracking().OrderBy(s => s.CreatedUtc).FirstOrDefaultAsync(ct);

    private static async Task<IResult> BacklinkIndexOverview(Guid? siteId, BackOfficeDbContext db, DataForSeoClient client, CancellationToken ct)
    {
        var s = client.Settings;
        var site = await IndexSite(db, siteId, ct);
        var feature = new
        {
            key = DataForSeoFeatures.Backlinks, label = DataForSeoFeatures.Label(DataForSeoFeatures.Backlinks),
            limitUsd = s.LimitUsd(DataForSeoFeatures.Backlinks),
            spentUsd = s.Connected ? Math.Round(await client.FeatureSpentThisMonthUsdAsync(DataForSeoFeatures.Backlinks, ct), 4) : 0,
        };
        var offline = "Connect DataForSEO under Settings to see every site that links to you, new and lost links and spam scores. " +
                      "Until then the tracker below holds the links you record by hand.";
        if (site is null || !s.Connected)
            return Results.Ok(new { connected = s.Connected, status = s.Status.Message, message = s.Connected ? "Add your website under SEO → Sites first." : offline,
                feature, siteId = site?.Id, snapshots = Array.Empty<object>(), latest = (object?)null });
        var snaps = await db.Set<BacklinkSnapshot>().AsNoTracking().Where(x => x.SiteId == site.Id).OrderBy(x => x.Date).ToListAsync(ct);
        var last = snaps.LastOrDefault();
        var domains = last is null ? [] : await db.Set<BacklinkDomain>().AsNoTracking().Where(d => d.SnapshotId == last.Id).ToListAsync(ct);
        var gapKnown = (await db.Set<SeoBacklink>().AsNoTracking().Where(b => b.SiteId == site.Id && b.Domain != null && b.Status == SeoBacklinkStatuses.Live)
            .Select(b => b.Domain!).ToListAsync(ct)).ToHashSet();
        object Row(BacklinkDomain d) => new { d.Domain, d.Rank, d.Backlinks, d.SpamScore, d.FirstSeen, d.LostDate, tracked = gapKnown.Contains(d.Domain) };
        var since = (last?.FetchedUtc ?? DateTime.UtcNow).AddDays(-30);
        return Results.Ok(new
        {
            connected = true, status = s.Status.Message, message = (string?)null, feature, siteId = site.Id, host = site.Host,
            note = "Every figure here is DataForSEO's, as of the snapshot date. Rank and spam score run from 0 to 100.",
            reviewThreshold = BacklinkIndex.ReviewSpamScore,
            snapshots = snaps.Select(x => new { x.Date, x.TotalBacklinks, x.ReferringDomains, x.Rank, x.SpamScore, x.NewDomains30, x.LostDomains30, x.FetchedUtc }),
            latest = last is null ? null : new
            {
                last.Date, last.TotalBacklinks, last.ReferringDomains, last.Rank, last.SpamScore, last.NewDomains30, last.LostDomains30, last.FetchedUtc,
                top = domains.Where(d => d.Status == "live").OrderByDescending(d => d.Rank ?? -1).ThenByDescending(d => d.Backlinks).Take(25).Select(Row),
                newest = domains.Where(d => d.Status == "live" && d.FirstSeen >= since).OrderByDescending(d => d.FirstSeen).Take(25).Select(Row),
                lost = domains.Where(d => d.Status == "lost").OrderByDescending(d => d.LostDate).Take(25).Select(Row),
                review = BacklinkIndex.ReviewList(domains).Take(50).Select(Row),
            },
        });
    }

    private static async Task<IResult> BacklinkIndexDisavow(Guid? siteId, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var site = await IndexSite(db, siteId, ct);
        if (site is null) return Bad("Add your website under SEO → Sites first.");
        var last = await db.Set<BacklinkSnapshot>().AsNoTracking().Where(x => x.SiteId == site.Id).OrderByDescending(x => x.Date).FirstOrDefaultAsync(ct);
        if (last is null) return Bad("Take a backlink snapshot first.");
        var review = BacklinkIndex.ReviewList(await db.Set<BacklinkDomain>().AsNoTracking().Where(d => d.SnapshotId == last.Id).ToListAsync(ct));
        return Results.Ok(new { fileName = $"disavow-{site.Host}.txt", count = review.Count, text = BacklinkIndex.DisavowFile(site.Host, review, Now(clock)) });
    }

    private static Task<IResult> BacklinkIndexSnapshot(BacklinkSnapshotRequest? r, BackOfficeDbContext db, DataForSeoClient client,
        TimeProvider clock, ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        if (!client.Settings.Connected) throw new NotConnectedException(client.Settings.Status);
        var site = await IndexSite(db, r?.SiteId, ct);
        if (site is null) return r?.SiteId is null ? Bad("Add your website under SEO → Sites first.") : NotFound("site");
        var snap = await BacklinkIndex.SnapshotAsync(db, client, site, Now(clock), ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.Backlink, $"site {site.Id}", AuditStatus.Success, "backlink snapshot");
        return Results.Ok(new { snap.Date, snap.ReferringDomains, snap.TotalBacklinks });
    });
}
