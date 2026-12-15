using System.Security.Claims;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public static class SeoDataSources
{
    /// <summary>Command centre: a tracked keyword fell out of Google's top 10.</summary>
    public const string RankDrop = "rank-drop";

    /// <summary>Command centre: a competitor is on page one for a keyword we don't track.</summary>
    public const string CompetitorGap = "competitor-gap";
}

public sealed record RankCompetitor(string Domain, int? Rank, bool Tracked);

public sealed record KeywordCluster(string Name, IReadOnlyList<string> Keywords, int? Volume, string? Intent);

public sealed record RankRunResult(int Checked, int Skipped, string? Message);

/// <summary>What we do with DataForSEO's data: store it, group it, check ranks, compare with competitors.</summary>
public static class SeoDataRules
{
    public static readonly string[] Devices = ["desktop", "mobile"];
    public const int MetricsStaleDays = 30;
    public const int RankDropDays = 14;
    public const int MaxKeywordsPerCall = 700;
    public const int CompetitorKeywordLimit = 200;
    public const int GapLimit = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Lower-case host without "www.", from a URL or a bare domain.</summary>
    public static string? Domain(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        if (!v.Contains("://")) v = "https://" + v;
        if (!Uri.TryCreate(v, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host)) return null;
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.") ? host[4..] : host;
    }

    public static bool SameSite(string? domain, string host) =>
        domain is not null && (domain == host || domain.EndsWith("." + host, StringComparison.Ordinal));

    public static List<RankCompetitor> ParseCompetitors(string json)
    {
        try { return JsonSerializer.Deserialize<List<RankCompetitor>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Our domains: the SEO sites, plus the hosts of tracked keywords' target pages.</summary>
    public static async Task<List<string>> OurDomainsAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var hosts = await db.Set<SeoSite>().AsNoTracking().Select(s => s.Host).ToListAsync(ct);
        var targets = await db.Set<KeywordTrack>().AsNoTracking().Where(k => k.TargetPage != null).Select(k => k.TargetPage).ToListAsync(ct);
        return hosts.Select(Domain).Concat(targets.Select(Domain)).OfType<string>().Distinct().ToList();
    }

    // ---------- Clusters (our own grouping) ----------

    private static readonly HashSet<string> StopWords =
    [
        "a", "an", "and", "the", "for", "of", "in", "on", "to", "with", "my", "near", "me", "best", "top", "how", "what", "is",
        "vs", "au", "australia", "online", "free", "app", "software",
    ];

    /// <summary>
    /// Groups keywords by the most common significant word they share (at least two keywords). Our own grouping by
    /// shared words, not DataForSEO's; keywords that share nothing go under "Other".
    /// </summary>
    public static List<KeywordCluster> Clusters(IReadOnlyList<string> keywords, IReadOnlyDictionary<string, KeywordMetric> metrics)
    {
        static IEnumerable<string> Words(string k) =>
            k.ToLowerInvariant().Split([' ', '-', '/'], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => w.Length > 2 && !StopWords.Contains(w)).Distinct();

        var remaining = keywords.Select(k => k.ToLowerInvariant()).Distinct().ToList();
        var clusters = new List<KeywordCluster>();
        while (remaining.Count > 0)
        {
            var best = remaining.SelectMany(Words).GroupBy(w => w).Select(g => (Word: g.Key, Count: g.Count()))
                .Where(x => x.Count >= 2).OrderByDescending(x => x.Count).ThenBy(x => x.Word).FirstOrDefault();
            if (best.Word is null) break;
            var members = remaining.Where(k => Words(k).Contains(best.Word)).ToList();
            clusters.Add(Summarise(best.Word, members, metrics));
            remaining = remaining.Except(members).ToList();
        }
        if (remaining.Count > 0) clusters.Add(Summarise("Other", remaining, metrics));
        return clusters;
    }

    private static KeywordCluster Summarise(string name, List<string> members, IReadOnlyDictionary<string, KeywordMetric> metrics)
    {
        var known = members.Select(m => metrics.GetValueOrDefault(m)).OfType<KeywordMetric>().ToList();
        var volumes = known.Where(m => m.SearchVolume is not null).ToList();
        var intent = known.Where(m => m.Intent is not null).GroupBy(m => m.Intent).OrderByDescending(g => g.Count())
            .Select(g => g.Key).FirstOrDefault();
        return new KeywordCluster(name, members.OrderBy(m => m).ToList(),
            volumes.Count == 0 ? null : volumes.Sum(m => m.SearchVolume!.Value), intent);
    }

    // ---------- Keyword metrics ----------

    /// <summary>Keywords we care about: tracked, plus suggestions not rejected.</summary>
    public static async Task<List<string>> KeywordsAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var tracked = await db.Set<KeywordTrack>().AsNoTracking().Select(k => k.Keyword).ToListAsync(ct);
        var suggested = await db.Set<SeoKeywordSuggestion>().AsNoTracking()
            .Where(s => s.Status != SeoSuggestionStatuses.Rejected).Select(s => s.Keyword).ToListAsync(ct);
        return tracked.Concat(suggested).Select(k => k.Trim().ToLowerInvariant()).Where(k => k.Length is > 0 and <= 80)
            .Distinct().ToList();
    }

    /// <summary>Fetches volume, CPC, competition, trend, difficulty and intent and stores them. Returns how many were updated.</summary>
    public static async Task<int> RefreshMetricsAsync(BackOfficeDbContext db, DataForSeoClient client, IReadOnlyList<string> keywords,
        DateTime now, CancellationToken ct)
    {
        var updated = 0;
        foreach (var batch in keywords.Chunk(MaxKeywordsPerCall))
        {
            var volumes = await client.SearchVolumeAsync(batch, ct);
            var difficulty = await client.DifficultyAsync(batch, ct);
            var intent = await client.IntentAsync(batch, ct);
            var existing = await db.Set<KeywordMetric>().Where(m => batch.Contains(m.Keyword)).ToDictionaryAsync(m => m.Keyword, ct);
            foreach (var kw in batch)
            {
                var v = volumes.FirstOrDefault(x => x.Keyword == kw);
                var hasD = difficulty.TryGetValue(kw, out var d);
                var hasI = intent.TryGetValue(kw, out var i);
                if (v is null && !hasD && !hasI) continue;
                if (!existing.TryGetValue(kw, out var m))
                {
                    m = new KeywordMetric { Keyword = kw };
                    db.Set<KeywordMetric>().Add(m);
                }
                m.SearchVolume = v?.SearchVolume;
                m.Cpc = v?.Cpc;
                m.Competition = v?.Competition;
                m.CompetitionIndex = v?.CompetitionIndex;
                m.MonthlyJson = v is { Monthly.Count: > 0 }
                    ? JsonSerializer.Serialize(v.Monthly.Select(x => new { month = x.Month, volume = x.Volume }))
                    : null;
                m.Difficulty = hasD ? d : null;
                m.Intent = hasI ? i : null;
                m.Source = "dataforseo";
                m.FetchedUtc = now;
                updated++;
            }
            await db.SaveChangesAsync(ct);
        }
        return updated;
    }

    // ---------- Rank tracking ----------

    public static async Task<int> RankChecksThisMonthAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var from = DataForSeoClient.MonthStart(now);
        return await db.Set<RankCheck>().AsNoTracking().CountAsync(r => r.CheckedUtc >= from, ct);
    }

    /// <summary>
    /// Checks today's Google Australia rank for each tracked keyword on desktop and mobile (skipping ones already checked
    /// today), within the monthly request cap.
    /// </summary>
    public static async Task<RankRunResult> CheckRanksAsync(BackOfficeDbContext db, DataForSeoClient client, DateTime now,
        CancellationToken ct, IReadOnlyCollection<Guid>? only = null)
    {
        var ours = await OurDomainsAsync(db, ct);
        if (ours.Count == 0) return new(0, 0, "Add your website under SEO → Sites (or a target page on a keyword) so we know which result is ours.");
        var today = DateOnly.FromDateTime(now);
        var keywords = await db.Set<KeywordTrack>().AsNoTracking().Where(k => only == null || only.Contains(k.Id))
            .OrderBy(k => k.Keyword).ToListAsync(ct);
        var done = (await db.Set<RankCheck>().AsNoTracking().Where(r => r.Date == today).Select(r => new { r.KeywordId, r.Device })
            .ToListAsync(ct)).Select(r => (r.KeywordId, r.Device)).ToHashSet();
        var competitors = (await db.Set<Competitor>().AsNoTracking().OrderBy(c => c.Name).Select(c => c.Website).ToListAsync(ct))
            .Select(Domain).OfType<string>().Distinct().ToList();
        var left = client.Settings.MaxRankChecksPerMonth - await RankChecksThisMonthAsync(db, now, ct);
        int checkedCount = 0, skipped = 0;
        foreach (var k in keywords)
            foreach (var device in Devices)
            {
                if (done.Contains((k.Id, device))) continue;
                if (left <= 0) { skipped++; continue; }
                var serp = await client.SerpAsync(k.Keyword, device, ct);
                left--;
                db.Set<RankCheck>().Add(ToCheck(k, device, serp, ours, competitors, today, now));
                await db.SaveChangesAsync(ct);
                checkedCount++;
            }
        return new(checkedCount, skipped, skipped > 0
            ? $"{skipped} checks skipped: the monthly cap of {client.Settings.MaxRankChecksPerMonth} rank checks is reached."
            : null);
    }

    public static RankCheck ToCheck(KeywordTrack k, string device, SerpResult serp, IReadOnlyList<string> ours,
        IReadOnlyList<string> competitors, DateOnly today, DateTime now)
    {
        var mine = serp.Organic.FirstOrDefault(o => ours.Any(h => SameSite(o.Domain, h)));
        var others = new List<RankCompetitor>();
        foreach (var c in competitors)
            others.Add(new RankCompetitor(c, serp.Organic.FirstOrDefault(o => SameSite(o.Domain, c))?.RankGroup, true));
        foreach (var o in serp.Organic.Where(o => !ours.Any(h => SameSite(o.Domain, h)) && !competitors.Any(c => SameSite(o.Domain, c)))
                     .DistinctBy(o => o.Domain).Take(3))
            others.Add(new RankCompetitor(o.Domain, o.RankGroup, false));
        var features = string.Join(",", serp.Features);
        return new RankCheck
        {
            KeywordId = k.Id, Keyword = k.Keyword, Device = device, Date = today, Rank = mine?.RankGroup,
            RankAbsolute = mine?.RankAbsolute, Url = mine?.Url, Features = features.Length > 500 ? features[..500] : features,
            CompetitorsJson = JsonSerializer.Serialize(others.Take(15), Json), CheckedUtc = now,
        };
    }

    // ---------- Competitors ----------

    public static async Task<int> RefreshCompetitorKeywordsAsync(BackOfficeDbContext db, DataForSeoClient client, Competitor c,
        DateTime now, CancellationToken ct)
    {
        var domain = Domain(c.Website) ?? throw new DataForSeoException("Add the competitor's website first.");
        var ranked = await client.RankedKeywordsAsync(domain, CompetitorKeywordLimit, ct);
        var old = await db.Set<CompetitorKeyword>().Where(k => k.CompetitorId == c.Id).ToListAsync(ct);
        db.Set<CompetitorKeyword>().RemoveRange(old);
        foreach (var r in ranked.DistinctBy(r => r.Keyword))
            db.Set<CompetitorKeyword>().Add(new CompetitorKeyword
            {
                CompetitorId = c.Id, Domain = domain, Keyword = r.Keyword.Length > 200 ? r.Keyword[..200] : r.Keyword, Rank = r.Rank,
                Url = r.Url is { Length: > 2000 } u ? u[..2000] : r.Url, SearchVolume = r.SearchVolume, Cpc = r.Cpc, FetchedUtc = now,
            });
        await db.SaveChangesAsync(ct);
        return ranked.Count;
    }

    /// <summary>Adds linking domains our competitors have and we don't as backlink ideas (kind "gap"), once per domain.</summary>
    public static async Task<int> BacklinkGapAsync(BackOfficeDbContext db, DataForSeoClient client, SeoSite site, DateTime now,
        CancellationToken ct)
    {
        var competitors = (await db.Set<Competitor>().AsNoTracking().OrderBy(c => c.Name).Select(c => c.Website).ToListAsync(ct))
            .Select(Domain).OfType<string>().Where(d => !SameSite(d, site.Host)).Distinct().Take(20).ToList();
        if (competitors.Count == 0) throw new DataForSeoException("Add competitors with websites first.");
        var gap = await client.DomainIntersectionAsync(competitors, site.Host, GapLimit, ct);
        var known = (await db.Set<SeoBacklink>().AsNoTracking().Where(b => b.SiteId == site.Id && b.Domain != null)
            .Select(b => b.Domain!).ToListAsync(ct)).ToHashSet();
        var added = 0;
        foreach (var g in gap.Where(g => !SameSite(g.Domain, site.Host)))
        {
            if (!known.Add(g.Domain)) continue;
            db.Set<SeoBacklink>().Add(new SeoBacklink
            {
                SiteId = site.Id, Kind = "gap", Title = $"Get a link from {g.Domain}",
                Guidance = $"Links to {string.Join(", ", g.LinksTo)} but not to us (DataForSEO, {now:d MMM yyyy}). " +
                           "Look at what they link to and whether we have something as useful. Never pay for a followed link.",
                Domain = g.Domain, Status = SeoBacklinkStatuses.Idea, CreatedUtc = now, UpdatedUtc = now,
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        return added;
    }

    // ---------- Daily job ----------

    /// <summary>Daily: rank checks for tracked keywords within the cap; metrics when older than 30 days. Reads only.</summary>
    public static async Task<string?> DailyAsync(IServiceProvider sp, DateTime now, CancellationToken ct)
    {
        var client = sp.GetRequiredService<DataForSeoClient>();
        if (!client.Settings.Connected) return null;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        try
        {
            var stale = now.AddDays(-MetricsStaleDays);
            var fresh = (await db.Set<KeywordMetric>().AsNoTracking().Where(m => m.FetchedUtc >= stale).Select(m => m.Keyword)
                .ToListAsync(ct)).ToHashSet();
            var due = (await KeywordsAsync(db, ct)).Where(k => !fresh.Contains(k)).ToList();
            if (due.Count > 0) await RefreshMetricsAsync(db, client, due, now, ct);
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DataForSeo");
            string? message;
            try { message = (await CheckRanksAsync(db, client, now, ct)).Message; }
            catch (DataForSeoException e) when (e.LimitReached) { message = e.Message; }
            if (message is not null) log.LogInformation("{Message}", message);
            // Weekly AI Overview checks and the monthly backlink snapshot: each stops by itself when its limit is used.
            message ??= await AiOverviewTracking.WeeklyAsync(db, client, now, log, ct);
            message ??= await BacklinkIndex.MonthlyAsync(db, client, now, log, ct);
            return message;
        }
        catch (Exception e) when (e is DataForSeoException or HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DataForSeo").LogWarning("The daily DataForSEO run stopped: {Error}", e.Message);
            return e.Message;
        }
    }

    // ---------- Command centre ----------

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var since = DateOnly.FromDateTime(now.AddDays(-RankDropDays));
        var recent = await db.Set<RankCheck>().AsNoTracking().Where(r => r.Date >= since).ToListAsync(ct);
        foreach (var g in recent.GroupBy(r => (r.KeywordId, r.Device)))
        {
            var ordered = g.OrderByDescending(r => r.Date).ToList();
            var latest = ordered[0];
            if (latest.Rank is <= 10) continue;
            var before = ordered.Skip(1).FirstOrDefault(r => r.Rank is <= 10);
            if (before is null) continue;
            list.Add(new(SeoDataSources.RankDrop, $"rank:{latest.KeywordId}:{latest.Device}", "seo",
                $"Win back page one for “{latest.Keyword}” ({latest.Device})",
                "A tracked keyword fell out of Google's top 10 in Australia. Check what now outranks us and refresh the page.",
                $"Position {before.Rank} on {before.Date:d MMM}, " + (latest.Rank is { } r ? $"{r}" : "not in the top 100") +
                $" on {latest.Date:d MMM} (DataForSEO, Google Australia, {latest.Device}).",
                RecommendationImpacts.High, "low", false, true, "#/marketing/seo/keywords", Urgency: 1));
        }

        var tracked = (await db.Set<KeywordTrack>().AsNoTracking().Select(k => k.Keyword).ToListAsync(ct))
            .Select(k => k.Trim().ToLowerInvariant()).ToHashSet();
        var rejected = (await db.Set<SeoKeywordSuggestion>().AsNoTracking().Where(s => s.Status == SeoSuggestionStatuses.Rejected)
            .Select(s => s.Keyword).ToListAsync(ct)).ToHashSet();
        var gaps = await db.Set<CompetitorKeyword>().AsNoTracking().Where(k => k.Rank <= 10 && k.SearchVolume > 0).ToListAsync(ct);
        var month = $"{now:yyyy-MM}";
        foreach (var g in gaps.Where(k => !tracked.Contains(k.Keyword) && !rejected.Contains(k.Keyword))
                     .GroupBy(k => k.Keyword).OrderByDescending(g => g.Max(k => k.SearchVolume)).Take(5))
        {
            var best = g.OrderBy(k => k.Rank).First();
            list.Add(new(SeoDataSources.CompetitorGap, $"competitor-gap:{g.Key}:{month}", "seo",
                $"Consider targeting “{g.Key}”",
                "A competitor is on page one for this search and we don't track it. If it fits Kavanii, add it to the register and plan a page.",
                $"{string.Join(", ", g.Select(k => $"{k.Domain} at {k.Rank}"))}; about {best.SearchVolume:N0} searches a month in Australia " +
                $"(DataForSEO, {best.FetchedUtc:d MMM}).",
                RecommendationImpacts.Medium, "medium", false, true, "#/marketing/seo/keywords"));
        }
        list.AddRange(await AiOverviewTracking.CandidatesAsync(db, now, ct));
        return list;
    }
}

public sealed record SeoDataGapRequest(Guid? SiteId);

public sealed record SeoDataRanksRequest(Guid? KeywordId);

public static partial class MarketingEndpoints
{
    private static void MapSeoDataEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/seo/data", SeoData);
        view.MapGet("/seo/data/competitors", SeoDataCompetitors);
        view.MapGet("/seo/data/competitors/{id:guid}/keywords", SeoDataCompetitorKeywords);
        view.MapGet("/seo/data/backlink-gap", SeoDataBacklinkGap);
        manage.MapPost("/seo/data/metrics/refresh", SeoDataRefreshMetrics);
        manage.MapPost("/seo/data/ranks/refresh", SeoDataRefreshRanks);
        manage.MapPost("/seo/data/competitors/{id:guid}/keywords/refresh", SeoDataRefreshCompetitor);
        manage.MapPost("/seo/data/backlink-gap", SeoDataRunBacklinkGap);
        MapAiOverviewEndpoints(view, manage);
        MapBacklinkIndexEndpoints(view, manage);
    }

    private const string ClusterNote = "Clusters are our own grouping by shared words, not DataForSEO's.";

    private const string RankNote = "True rank is DataForSEO's live check of Google Australia (organic, top 100) on the day. " +
                                    "Search Console's average position is a different, averaged figure and stays separate.";

    private static async Task<IResult> SeoDataCall(Func<Task<IResult>> call)
    {
        try { return await call(); }
        catch (NotConnectedException e) { return NotConnected(e.Status); }
        catch (DataForSeoException e) { return Problem(StatusCodes.Status502BadGateway, e.Message); }
        catch (HttpRequestException) { return Problem(StatusCodes.Status502BadGateway, "Couldn't reach DataForSEO. Try again later."); }
        catch (TaskCanceledException) { return Problem(StatusCodes.Status504GatewayTimeout, "DataForSEO took too long to answer."); }
    }

    private static async Task<List<object>> FeatureUsage(BackOfficeDbContext db, DataForSeoClient client, DateTime now, CancellationToken ct)
    {
        var from = DataForSeoClient.MonthStart(now);
        var spent = (await db.Set<SeoDataCall>().AsNoTracking().Where(c => c.Utc >= from && c.Feature != null)
            .Select(c => new { c.Feature, c.CostUsd }).ToListAsync(ct)).GroupBy(c => c.Feature!).ToDictionary(g => g.Key, g => g.Sum(c => c.CostUsd));
        return DataForSeoFeatures.All.Select(f => (object)new
        {
            key = f, label = DataForSeoFeatures.Label(f), limitUsd = client.Settings.LimitUsd(f), spentUsd = Math.Round(spent.GetValueOrDefault(f), 4),
            settingKey = DataForSeoSettings.LimitKey(f),
        }).ToList();
    }

    private static async Task<IResult> SeoData(BackOfficeDbContext db, DataForSeoClient client, TimeProvider clock, CancellationToken ct)
    {
        var s = client.Settings;
        var now = Now(clock);
        var tracked = await db.Set<KeywordTrack>().AsNoTracking().OrderBy(k => k.Keyword).ToListAsync(ct);
        var all = await SeoDataRules.KeywordsAsync(db, ct);
        var metrics = await db.Set<KeywordMetric>().AsNoTracking().Where(m => all.Contains(m.Keyword)).ToDictionaryAsync(m => m.Keyword, ct);
        var since = DateOnly.FromDateTime(now.AddDays(-90));
        var checks = await db.Set<RankCheck>().AsNoTracking().Where(r => r.Date >= since).OrderBy(r => r.Date).ToListAsync(ct);
        object? Metric(string kw) => metrics.TryGetValue(kw.Trim().ToLowerInvariant(), out var m)
            ? new
            {
                m.SearchVolume, m.Cpc, m.Competition, m.CompetitionIndex, m.Difficulty, m.Intent, m.Source, m.FetchedUtc,
                Monthly = m.MonthlyJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(m.MonthlyJson),
            }
            : null;
        object? Latest(IEnumerable<RankCheck> rows) => rows.LastOrDefault() is { } r
            ? new { r.Date, r.Rank, r.RankAbsolute, r.Url, Features = r.Features.Split(',', StringSplitOptions.RemoveEmptyEntries),
                Competitors = SeoDataRules.ParseCompetitors(r.CompetitorsJson), r.CheckedUtc }
            : null;
        var trackedSet = tracked.Select(t => t.Keyword.Trim().ToLowerInvariant()).ToHashSet();
        return Results.Ok(new
        {
            connected = s.Connected,
            status = s.Status.Message,
            budgetUsd = s.MonthlyBudgetUsd,
            spentUsd = s.Connected ? Math.Round(await client.SpentThisMonthUsdAsync(ct), 4) : 0,
            features = await FeatureUsage(db, client, now, ct),
            rankChecks = await SeoDataRules.RankChecksThisMonthAsync(db, now, ct),
            maxRankChecks = s.MaxRankChecksPerMonth,
            rankNote = RankNote,
            clusterNote = ClusterNote,
            keywords = tracked.Select(k =>
            {
                var mine = checks.Where(c => c.KeywordId == k.Id).ToList();
                return new
                {
                    k.Id, k.Keyword, k.TargetPage, gscPosition = k.CurrentPosition, metric = Metric(k.Keyword),
                    desktop = Latest(mine.Where(c => c.Device == "desktop")),
                    mobile = Latest(mine.Where(c => c.Device == "mobile")),
                    history = mine.Select(c => new { c.Date, c.Device, c.Rank }),
                };
            }),
            suggestions = all.Where(k => !trackedSet.Contains(k)).Select(k => new { keyword = k, metric = Metric(k) }),
            clusters = metrics.Count == 0 ? [] : SeoDataRules.Clusters(all, metrics),
        });
    }

    private static Task<IResult> SeoDataRefreshMetrics(BackOfficeDbContext db, DataForSeoClient client, TimeProvider clock,
        ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        var keywords = await SeoDataRules.KeywordsAsync(db, ct);
        if (keywords.Count == 0) return Bad("Track or approve some keywords first.");
        var n = await SeoDataRules.RefreshMetricsAsync(db, client, keywords, Now(clock), ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.KeywordSuggestion, null, AuditStatus.Success, $"dataforseo metrics ({n})");
        return Results.Ok(new { updated = n });
    });

    private static Task<IResult> SeoDataRefreshRanks(SeoDataRanksRequest? r, BackOfficeDbContext db, DataForSeoClient client,
        TimeProvider clock, ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        var result = await SeoDataRules.CheckRanksAsync(db, client, Now(clock), ct, r?.KeywordId is { } id ? [id] : null);
        await audit.WriteStaffAsync(user, SeoAuditActions.KeywordSuggestion, null, AuditStatus.Success, $"dataforseo ranks ({result.Checked})");
        return Results.Ok(result);
    });

    private static async Task<IResult> SeoDataCompetitors(BackOfficeDbContext db, CancellationToken ct)
    {
        var competitors = await db.Set<Competitor>().AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var counts = await db.Set<CompetitorKeyword>().AsNoTracking().GroupBy(k => k.CompetitorId)
            .Select(g => new { Id = g.Key, Count = g.Count(), Fetched = g.Max(k => k.FetchedUtc) }).ToListAsync(ct);
        return Results.Ok(new
        {
            items = competitors.Select(c =>
            {
                var n = counts.FirstOrDefault(x => x.Id == c.Id);
                return new { c.Id, c.Name, domain = SeoDataRules.Domain(c.Website), keywords = n?.Count ?? 0, fetchedUtc = n?.Fetched };
            }),
        });
    }

    private static async Task<IResult> SeoDataCompetitorKeywords(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.Set<Competitor>().AnyAsync(c => c.Id == id, ct)) return NotFound("competitor");
        var tracked = (await db.Set<KeywordTrack>().AsNoTracking().Select(k => k.Keyword).ToListAsync(ct))
            .Select(k => k.Trim().ToLowerInvariant()).ToHashSet();
        var rows = await db.Set<CompetitorKeyword>().AsNoTracking().Where(k => k.CompetitorId == id).ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.OrderBy(k => k.Rank ?? 999).ThenByDescending(k => k.SearchVolume)
                .Select(k => new { k.Keyword, k.Rank, k.Url, k.SearchVolume, k.Cpc, k.FetchedUtc, tracked = tracked.Contains(k.Keyword) }),
        });
    }

    private static Task<IResult> SeoDataRefreshCompetitor(Guid id, BackOfficeDbContext db, DataForSeoClient client, TimeProvider clock,
        ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        var c = await db.Set<Competitor>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("competitor");
        if (SeoDataRules.Domain(c.Website) is null) return Bad("Add the competitor's website first.");
        var n = await SeoDataRules.RefreshCompetitorKeywordsAsync(db, client, c, Now(clock), ct);
        await audit.WriteStaffAsync(user, "marketing.competitor", $"competitor {id}", AuditStatus.Success, $"dataforseo keywords ({n})");
        return Results.Ok(new { keywords = n });
    });

    private static async Task<IResult> SeoDataBacklinkGap(Guid? siteId, BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<SeoBacklink>().AsNoTracking().Where(b => b.Kind == "gap" && (siteId == null || b.SiteId == siteId))
            .OrderByDescending(b => b.CreatedUtc).Take(300).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(b => new { b.Id, b.SiteId, b.Domain, b.Title, b.Guidance, b.Status, b.CreatedUtc }) });
    }

    private static Task<IResult> SeoDataRunBacklinkGap(SeoDataGapRequest r, BackOfficeDbContext db, DataForSeoClient client,
        TimeProvider clock, ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        var site = r.SiteId is { } id
            ? await db.Set<SeoSite>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct)
            : await db.Set<SeoSite>().AsNoTracking().OrderBy(s => s.CreatedUtc).FirstOrDefaultAsync(ct);
        if (site is null) return r.SiteId is null ? Bad("Add your website under SEO → Sites first.") : NotFound("site");
        var added = await SeoDataRules.BacklinkGapAsync(db, client, site, Now(clock), ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.Backlink, $"site {site.Id}", AuditStatus.Success, $"dataforseo gap ({added})");
        return Results.Ok(new { added });
    });
}
