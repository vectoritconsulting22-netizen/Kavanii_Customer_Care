using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record SeoCycleResult(int SitesAudited, int NewFindings, int Drafted, int AutoApproved,
    int BacklinksChecked, int BacklinksLost, string? Note);

/// <summary>
/// The SEO agent's automatic cycle: audit every registered site, draft recommendations (applying the drafted-changes
/// policy) and re-check backlinks. Runs from the nightly job when Auto mode is on and a run is due, or from "Run now".
/// Never runs while paused. Automatic actions are audited as "auto-seo". Nothing is ever published.
/// </summary>
public static class SeoJobs
{
    public const int MaxBacklinkChecks = 50;

    public static bool IsDue(SeoAgentSettings s, DateTime now) =>
        s.LastAutoRunUtc is not { } last ||
        now - last >= (s.Frequency == SeoFrequencies.Daily ? TimeSpan.FromHours(20) : TimeSpan.FromDays(6.5));

    /// <summary>Called by the nightly job. Does nothing unless Auto mode is on, the agent isn't paused and a run is due.</summary>
    public static async Task<SeoCycleResult?> RunScheduledAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var agent = scope.ServiceProvider.GetRequiredService<SeoAgent>();
        var settings = await agent.SettingsAsync(ct);
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        if (settings.Paused || settings.Mode != SeoModes.Auto || !IsDue(settings, now)) return null;
        // Automation controls: advisory means no scheduled runs; approval means drafts always wait for review.
        var mode = await Automation.ModeAsync(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>(), AutomationActivities.SeoAgent, ct);
        if (mode == AutomationModes.Advisory) return null;
        return await RunCycleAsync(scope.ServiceProvider, ct, applyPolicy: mode == AutomationModes.Autopilot);
    }

    public static async Task<SeoCycleResult> RunCycleAsync(IServiceProvider sp, CancellationToken ct, bool applyPolicy = true)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var agent = sp.GetRequiredService<SeoAgent>();
        var clock = sp.GetRequiredService<TimeProvider>();
        var settings = await agent.SettingsAsync(ct);
        if (settings.Paused) return new SeoCycleResult(0, 0, 0, 0, 0, 0, "SEO work is paused.");

        var sites = await db.Set<SeoSite>().OrderBy(s => s.Name).ToListAsync(ct);
        var newFindings = 0;
        foreach (var site in sites)
            newFindings += (await agent.RunAuditAsync(site, SeoActor.Auto, ct)).NewFindings;

        var draft = await agent.DraftRecommendationsAsync(null, SeoActor.Auto, applyPolicy, ct);

        var siteById = sites.ToDictionary(s => s.Id);
        var backlinks = await db.Set<SeoBacklink>()
            .Where(b => b.PageUrl != null && (b.Status == SeoBacklinkStatuses.Live || b.Status == SeoBacklinkStatuses.Pursuing))
            .OrderBy(b => b.LastCheckedUtc).Take(MaxBacklinkChecks).ToListAsync(ct);
        int checkedCount = 0, lost = 0;
        foreach (var b in backlinks)
        {
            if (!siteById.TryGetValue(b.SiteId, out var site)) continue;
            var wasLive = b.Status == SeoBacklinkStatuses.Live;
            var r = await agent.CheckBacklinkAsync(b, site, SeoActor.Auto, ct);
            if (r.Checked) checkedCount++;
            if (wasLive && b.Status == SeoBacklinkStatuses.Lost) lost++;
        }

        var note = draft.AiConfigured ? draft.Message : "AI isn't connected, so no suggestions were drafted.";
        var result = new SeoCycleResult(sites.Count, newFindings, draft.Created, draft.AutoApproved, checkedCount, lost, note);
        settings.LastAutoRunUtc = clock.GetUtcNow().UtcDateTime;
        settings.LastAutoRunSummary = SeoAgent.Cut(
            $"{result.SitesAudited} sites audited, {result.NewFindings} new findings, {result.Drafted} suggestions drafted " +
            $"({result.AutoApproved} auto-approved), {result.BacklinksChecked} backlinks checked ({result.BacklinksLost} lost)." +
            (note is null ? "" : " " + note), 1000);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Auto, SeoAuditActions.Run, null, settings.LastAutoRunSummary);
        return result;
    }
}
