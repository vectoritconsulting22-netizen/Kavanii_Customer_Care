using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record MarketingDailyResult(int PlacesRefreshed, int PlacesCleared, int KeywordsSnapshotted,
    int LeadsLinked, int LeadsRescored, string? SearchConsoleError);

/// <summary>
/// Once-a-day marketing upkeep. Not a hosted service: call <see cref="RunDailyAsync"/> from whatever scheduler runs the
/// Back Office's jobs (or the "Run daily upkeep now" button). Safe to run more than once a day.
/// </summary>
public static class MarketingJobs
{
    /// <summary>Most stale places refreshed from Google per run (Place Details calls are billed).</summary>
    public const int MaxPlaceRefreshes = 200;

    public static async Task<MarketingDailyResult> RunDailyAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var settings = sp.GetRequiredService<MarketingSettings>();
        var clock = sp.GetRequiredService<TimeProvider>();
        var now = clock.GetUtcNow().UtcDateTime;

        var (refreshed, cleared) = await RefreshStalePlacesAsync(db, sp.GetRequiredService<PlacesClient>(), settings, now,
            MaxPlaceRefreshes, ct);

        var snapshots = 0;
        string? scError = null;
        if (settings.HasGoogleCredentials)
        {
            try
            {
                snapshots = await SnapshotKeywordsAsync(db, sp.GetRequiredService<GoogleReportsClient>(), settings, now, ct);
                await SearchOpportunities.RefreshAsync(db, sp.GetRequiredService<GoogleReportsClient>(), settings, now, ct);
            }
            catch (GoogleApiException e) { scError = e.Message; }
            catch (HttpRequestException) { scError = "Couldn't reach Search Console."; }
        }

        var linked = await MarketingRules.LinkWonLeadsAsync(db, now, ct);
        linked += await PipelineRules.SyncTrialStagesAsync(db, now, ct);
        var rescored = await RescoreAsync(db, now, ct,
            sp.GetService<LeadQualificationSettings>()?.MqlThreshold ?? LeadQualificationSettings.DefaultThreshold);
        await ContentRefresh.MeasureAsync(db, now, ct);
        try { await UsageCosts.AlertAsync(db, sp.GetRequiredService<Support.IEmailSender>(), now, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Usage").LogWarning(e, "The usage alert couldn't be sent.");
        }
        await SeoDataRules.DailyAsync(sp, now, ct);
        await AdsManager.DailyAsync(sp, now, ct);
        await AdConversionService.DailyAsync(sp, ct);
        await MarketingEndpoints.RefreshCommandAsync(db, now, ct);
        return new MarketingDailyResult(refreshed, cleared, snapshots, linked, rescored, scError);
    }

    /// <summary>
    /// Google lets us keep Place IDs indefinitely but other Places content only briefly (lat/lng at most 30 days). Rows
    /// older than <see cref="MarketingRules.PlaceCacheDays"/> days are re-fetched when Places is connected; otherwise
    /// (or if the refresh fails) their cached details are cleared, keeping only the Place ID and our customer match.
    /// </summary>
    public static async Task<(int Refreshed, int Cleared)> RefreshStalePlacesAsync(BackOfficeDbContext db,
        PlacesClient places, MarketingSettings settings, DateTime now, int max, CancellationToken ct)
    {
        var cutoff = now.AddDays(-MarketingRules.PlaceCacheDays);
        var stale = await db.Set<MarketPlace>()
            .Where(p => p.LastRefreshedUtc != null && p.LastRefreshedUtc < cutoff)
            .OrderBy(p => p.LastRefreshedUtc).Take(Math.Max(max, 1) * 5).ToListAsync(ct);
        int refreshed = 0, cleared = 0;
        foreach (var p in stale)
        {
            PlaceResult? fresh = null;
            if (settings.PlacesApiKey is not null && refreshed < max)
            {
                try { fresh = await places.DetailsAsync(settings, p.PlaceId, ct); }
                catch (HttpRequestException) { }
            }
            if (fresh is not null) { Apply(p, fresh, now); refreshed++; }
            else { Clear(p); cleared++; }
        }
        if (stale.Count > 0) await db.SaveChangesAsync(ct);
        return (refreshed, cleared);
    }

    public static void Apply(MarketPlace p, PlaceResult r, DateTime now)
    {
        p.Name = Cut(r.Name, 300)!;
        p.Address = Cut(r.Address, 500);
        p.Suburb = Cut(r.Suburb, 100);
        p.State = Cut(r.State, 10);
        p.Postcode = Cut(r.Postcode, 10);
        p.Latitude = r.Latitude;
        p.Longitude = r.Longitude;
        p.Phone = Cut(r.Phone, 40);
        p.Website = Cut(r.Website, 500);
        p.Rating = r.Rating;
        p.ReviewCount = r.ReviewCount;
        p.Types = Cut(string.Join(',', r.Types), 1000);
        p.SpecialtyGuess = MarketingRules.GuessSpecialty(r.Name, r.Types);
        p.LastRefreshedUtc = now;
    }

    public static void Clear(MarketPlace p)
    {
        p.Name = "";
        p.Address = p.Suburb = p.State = p.Postcode = p.Phone = p.Website = p.Types = null;
        p.Latitude = p.Longitude = p.Rating = null;
        p.ReviewCount = null;
        p.LastRefreshedUtc = null;
    }

    /// <summary>Updates each tracked keyword from Search Console and stores one snapshot per keyword per day.</summary>
    public static async Task<int> SnapshotKeywordsAsync(BackOfficeDbContext db, GoogleReportsClient reports,
        MarketingSettings settings, DateTime now, CancellationToken ct)
    {
        var keywords = await db.Set<KeywordTrack>().ToListAsync(ct);
        if (keywords.Count == 0) return 0;
        // Search Console data is final after about 3 days; average over a week for a steadier position.
        var end = DateOnly.FromDateTime(now).AddDays(-3);
        var rows = await reports.SearchAnalyticsAsync(settings, "query", end.AddDays(-6), end, 25000, ct);
        var byQuery = rows.GroupBy(r => r.Key.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.First());
        var today = DateOnly.FromDateTime(now);
        var ids = keywords.Select(k => k.Id).ToList();
        var existing = (await db.Set<KeywordSnapshot>().Where(s => s.Date == today && ids.Contains(s.KeywordId))
            .Select(s => s.KeywordId).ToListAsync(ct)).ToHashSet();
        var count = 0;
        foreach (var k in keywords)
        {
            var row = byQuery.GetValueOrDefault(k.Keyword.Trim().ToLowerInvariant());
            k.CurrentPosition = row is null ? null : Math.Round(row.Position, 1);
            k.Clicks = row is null ? 0 : (int)row.Clicks;
            k.Impressions = row is null ? 0 : (int)row.Impressions;
            k.LastCheckedUtc = now;
            if (existing.Contains(k.Id)) continue;
            db.Set<KeywordSnapshot>().Add(new KeywordSnapshot
            {
                KeywordId = k.Id, Date = today, Position = k.CurrentPosition, Clicks = k.Clicks ?? 0,
                Impressions = k.Impressions ?? 0,
            });
            count++;
        }
        await db.SaveChangesAsync(ct);
        return count;
    }

    /// <summary>Re-scores every open lead (scores depend on nearby customers, which change).</summary>
    public static async Task<int> RescoreAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct,
        int mqlThreshold = LeadQualificationSettings.DefaultThreshold)
    {
        var locations = await MarketingRules.CustomerLocationsAsync(db, ct);
        var leads = await db.Set<Lead>().Where(l => LeadStatuses.Open.Contains(l.Status)).ToListAsync(ct);
        var weights = ScoreWeights.For(db);
        var changed = 0;
        foreach (var l in leads)
        {
            var score = LeadQualification.Score(l, locations, weights);
            var reasons = JsonSerializer.Serialize(score.Reasons, JsonOptions);
            if (l.Score == score.Score && l.ScoreReasons == reasons && l.Band is not null) continue;
            l.Score = score.Score;
            l.ScoreReasons = reasons;
            if (LeadQualification.ApplyStage(l, mqlThreshold, now))
                db.Set<LeadEvent>().Add(new LeadEvent
                {
                    LeadId = l.Id, Kind = LeadEventKinds.Stage, Code = LeadStages.Mql, CreatedBy = "Kavanii",
                    Detail = $"Marketing-qualified: score {l.Score} reached the threshold of {mqlThreshold}.", OccurredUtc = now,
                });
            await LeadBanding.ApplyAsync(db, l, now, ct);
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
