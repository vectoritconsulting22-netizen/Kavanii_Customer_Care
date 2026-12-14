using System.Security.Claims;
using System.Text;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record SeoSiteRequest(string? Name, string? Url);

public sealed record SeoAuditRequest(Guid? SiteId, string? Url);

public sealed record SeoNoteRequest(string? Note);

public sealed record SeoSiteScopeRequest(Guid? SiteId);

public sealed record SeoEditRequest(string? Proposed);

public sealed record SeoImportRequest(Guid? SiteId, string? Text);

public sealed record SeoBacklinkUpdateRequest(string? Status, string? PageUrl, string? Notes, bool? Paid);

public sealed record SeoSettingsRequest(bool? Paused, string? Mode, string? Frequency, string? DraftPolicy, string? BrandInfo);

public sealed record SeoExportRow(string Url, string Field, string? Current, string Proposed);

/// <summary>
/// The SEO agent (advise-only), under /api/marketing/seo. View roles read; Marketing, Admin and Platform Owner act.
/// Only registered sites are audited (others get 403). While paused, every piece of SEO work answers 409. Every run,
/// decision, dismissal, export and setting change is audited. Nothing is ever published to a website.
/// </summary>
public static partial class MarketingEndpoints
{
    private const string OrganicAttributionNote =
        "Organic attribution isn't available yet: leads record a source (for example \"website\") but not the landing " +
        "page or whether the visit came from organic search, so they can't be grouped by landing page.";

    private static void MapSeoEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/seo/overview", SeoOverview);
        view.MapGet("/seo/sites", SeoSites);
        view.MapGet("/seo/runs", SeoRuns);
        view.MapGet("/seo/findings", SeoFindings);
        view.MapGet("/seo/recommendations", SeoRecommendations);
        view.MapGet("/seo/keyword-suggestions", SeoKeywordSuggestions);
        view.MapGet("/seo/backlinks", SeoBacklinks);
        view.MapGet("/seo/technical", SeoTechnical);

        manage.MapPut("/seo/settings", SeoUpdateSettings);
        manage.MapPost("/seo/alerts/{id:guid}/read", SeoReadAlert);
        manage.MapPost("/seo/alerts/read-all", SeoReadAllAlerts);

        manage.MapPost("/seo/sites", SeoAddSite);
        manage.MapDelete("/seo/sites/{id:guid}", SeoRemoveSite);
        manage.MapPost("/seo/audit", SeoRunAudit);
        manage.MapPost("/seo/run-now", SeoRunNow);
        manage.MapPost("/seo/findings/{id:guid}/dismiss", SeoDismissFinding);
        manage.MapPost("/seo/findings/{id:guid}/reopen", SeoReopenFinding);
        manage.MapPost("/seo/recommendations/draft", SeoDraft);
        manage.MapPut("/seo/recommendations/{id:guid}", SeoEditRecommendation);
        manage.MapPost("/seo/recommendations/{id:guid}/approve", SeoApproveRecommendation);
        manage.MapPost("/seo/recommendations/{id:guid}/reject", SeoRejectRecommendation);
        manage.MapPost("/seo/recommendations/export", SeoExport);
        manage.MapPost("/seo/keyword-suggestions/suggest", SeoSuggestKeywords);
        manage.MapPost("/seo/keyword-suggestions/{id:guid}/approve", SeoApproveKeyword);
        manage.MapPost("/seo/keyword-suggestions/{id:guid}/reject", SeoRejectKeyword);
        manage.MapPost("/seo/backlinks/suggest", SeoSuggestBacklinks);
        manage.MapPost("/seo/backlinks/import", SeoImportBacklinks);
        manage.MapPut("/seo/backlinks/{id:guid}", SeoUpdateBacklink);
        manage.MapPost("/seo/backlinks/{id:guid}/check", SeoCheckBacklink);
        manage.MapPost("/seo/backlinks/{id:guid}/outreach", SeoOutreach);
    }

    private static async Task<IResult?> SeoPausedAsync(SeoAgent agent, CancellationToken ct) =>
        (await agent.SettingsAsync(ct)).Paused
            ? Problem(StatusCodes.Status409Conflict, "SEO work is paused. Turn the pause off in the SEO overview to carry on.")
            : null;

    // ---------- Overview and settings ----------

    private static async Task<IResult> SeoOverview(ClaimsPrincipal user, BackOfficeDbContext db, SeoAgent agent,
        MarketingSettings s, CancellationToken ct)
    {
        var settings = await agent.SettingsAsync(ct);
        var sites = await db.Set<SeoSite>().AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct);
        var open = await db.Set<SeoFinding>().AsNoTracking().Where(f => f.Status == SeoFindingStatuses.Open)
            .GroupBy(f => new { f.SiteId, f.Severity }).Select(g => new { g.Key.SiteId, g.Key.Severity, Count = g.Count() })
            .ToListAsync(ct);
        var alerts = await db.Set<SeoAlert>().AsNoTracking().Where(a => a.ReadUtc == null)
            .OrderByDescending(a => a.CreatedUtc).Take(50).ToListAsync(ct);
        var recs = await db.Set<SeoRecommendation>().AsNoTracking().GroupBy(r => r.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var links = await db.Set<SeoBacklink>().AsNoTracking().GroupBy(b => b.Status)
            .Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(Guid site, string sev) => open.Where(o => o.SiteId == site && o.Severity == sev).Sum(o => o.Count);
        return Results.Ok(new
        {
            settings = SettingsDto(settings),
            sampleMode = agent.IsSample,
            aiConfigured = agent.AiConfigured,
            searchConsoleConnected = s.HasGoogleCredentials,
            canManage = CanManage(user),
            sites = sites.Select(x => new
            {
                x.Id, x.Name, x.BaseUrl, x.Host, x.LastAuditUtc,
                open = new
                {
                    high = Count(x.Id, SeoSeverities.High),
                    medium = Count(x.Id, SeoSeverities.Medium),
                    low = Count(x.Id, SeoSeverities.Low),
                },
            }),
            alerts = alerts.Select(a => new { a.Id, a.Kind, a.SiteId, a.Message, a.Url, a.IsSample, a.CreatedUtc }),
            counts = new
            {
                findingsOpen = open.Sum(o => o.Count),
                highOpen = open.Where(o => o.Severity == SeoSeverities.High).Sum(o => o.Count),
                toReview = recs.Where(r => r.Key == SeoRecommendationStatuses.ToReview).Sum(r => r.Count),
                approved = recs.Where(r => r.Key == SeoRecommendationStatuses.Approved).Sum(r => r.Count),
                backlinksLive = links.Where(l => l.Key == SeoBacklinkStatuses.Live).Sum(l => l.Count),
                backlinksLost = links.Where(l => l.Key == SeoBacklinkStatuses.Lost).Sum(l => l.Count),
            },
            organicAttribution = new { available = false, reason = OrganicAttributionNote },
        });
    }

    private static object SettingsDto(SeoAgentSettings s) => new
    {
        s.Paused, s.Mode, s.Frequency, s.DraftPolicy, s.BrandInfo, s.LastAutoRunUtc, s.LastAutoRunSummary, s.UpdatedBy,
        s.UpdatedUtc,
    };

    private static async Task<IResult> SeoUpdateSettings(SeoSettingsRequest? request, ClaimsPrincipal user,
        SeoAgent agent, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Nothing to change.");
        var s = await agent.SettingsAsync(ct);
        var changes = new List<string>();
        if (request.Mode is { } mode)
        {
            if (mode is not (SeoModes.Manual or SeoModes.Auto)) return Bad("Choose Manual or Auto.");
            if (mode != s.Mode) changes.Add($"mode {s.Mode} → {mode}");
            s.Mode = mode;
        }
        if (request.Frequency is { } freq)
        {
            if (freq is not (SeoFrequencies.Daily or SeoFrequencies.Weekly)) return Bad("Choose daily or weekly.");
            if (freq != s.Frequency) changes.Add($"frequency {s.Frequency} → {freq}");
            s.Frequency = freq;
        }
        if (request.DraftPolicy is { } policy)
        {
            if (policy is not (SeoDraftPolicies.DraftOnly or SeoDraftPolicies.AutoApproveGaps))
                return Bad("Choose \"draft only\" or \"auto-approve gaps\".");
            if (policy != s.DraftPolicy) changes.Add($"drafted changes {s.DraftPolicy} → {policy}");
            s.DraftPolicy = policy;
        }
        if (request.Paused is { } paused)
        {
            if (paused != s.Paused) changes.Add(paused ? "paused" : "resumed");
            s.Paused = paused;
        }
        if (request.BrandInfo is not null)
        {
            var brand = Clean(request.BrandInfo, 2000);
            if (brand != s.BrandInfo) changes.Add("brand description");
            s.BrandInfo = brand;
        }
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        if (changes.Count > 0)
            await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Settings, null, string.Join("; ", changes));
        return Results.Ok(SettingsDto(s));
    }

    private static async Task<IResult> SeoReadAlert(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.Set<SeoAlert>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound("alert");
        a.ReadUtc ??= Now(clock);
        a.ReadBy ??= StaffName(user);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.Alert, $"alert {a.Id}", AuditStatus.Success, "read");
        return Results.NoContent();
    }

    private static async Task<IResult> SeoReadAllAlerts(ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var unread = await db.Set<SeoAlert>().Where(a => a.ReadUtc == null).ToListAsync(ct);
        foreach (var a in unread)
        {
            a.ReadUtc = now;
            a.ReadBy = StaffName(user);
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.Alert, null, AuditStatus.Success, $"read all ({unread.Count})");
        return Results.NoContent();
    }

    // ---------- Sites (the allow-list) ----------

    private static async Task<IResult> SeoSites(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(new { items = await db.Set<SeoSite>().AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct) });

    private static async Task<IResult> SeoAddSite(SeoSiteRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var raw = Clean(request?.Url, 300);
        if (raw is null) return Bad("Enter the site's address, for example https://kavanii.com.au.");
        if (!raw.Contains("://")) raw = "https://" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return Bad("That isn't a valid web address.");
        if (SeoUrlGuard.CheckUri(uri) is { } problem) return Bad(problem);
        if (uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.'))
            return Bad("Enter the site's domain name, for example kavanii.com.au.");
        var host = SeoCrawler.HostKey(uri.IdnHost);
        if (await db.Set<SeoSite>().AnyAsync(x => x.Host == host, ct))
            return Problem(StatusCodes.Status409Conflict, "That site is already registered.");
        var site = new SeoSite
        {
            Name = Clean(request!.Name, 200) ?? host, BaseUrl = uri.GetLeftPart(UriPartial.Authority), Host = host,
            CreatedBy = StaffName(user), CreatedUtc = Now(clock),
        };
        db.Set<SeoSite>().Add(site);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Site, host, "register");
        return Results.Ok(site);
    }

    private static async Task<IResult> SeoRemoveSite(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var site = await db.Set<SeoSite>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (site is null) return NotFound("site");
        db.Set<SeoPage>().RemoveRange(db.Set<SeoPage>().Where(x => x.SiteId == id));
        db.Set<SeoFinding>().RemoveRange(db.Set<SeoFinding>().Where(x => x.SiteId == id));
        db.Set<SeoAuditRun>().RemoveRange(db.Set<SeoAuditRun>().Where(x => x.SiteId == id));
        db.Set<SeoRecommendation>().RemoveRange(db.Set<SeoRecommendation>().Where(x => x.SiteId == id));
        db.Set<SeoBacklink>().RemoveRange(db.Set<SeoBacklink>().Where(x => x.SiteId == id));
        db.Set<SeoAlert>().RemoveRange(db.Set<SeoAlert>().Where(x => x.SiteId == id));
        db.Remove(site);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Site, site.Host, "remove");
        return Results.NoContent();
    }

    // ---------- Audits and findings ----------

    private static async Task<IResult> SeoRunAudit(SeoAuditRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        SeoSite? site = null;
        if (request?.SiteId is { } siteId) site = await db.Set<SeoSite>().FirstOrDefaultAsync(x => x.Id == siteId, ct);
        else if (Clean(request?.Url, 2000) is { } url)
        {
            if (!url.Contains("://")) url = "https://" + url;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return Bad("That isn't a valid web address.");
            var host = SeoCrawler.HostKey(uri.IdnHost);
            site = await db.Set<SeoSite>().FirstOrDefaultAsync(x => x.Host == host, ct);
        }
        else return Bad("Choose a registered site to audit.");
        if (site is null)
        {
            await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Audit, Clean(request?.Url, 300) ?? request?.SiteId?.ToString(),
                "refused: not a registered site", AuditStatus.Failure);
            return Problem(StatusCodes.Status403Forbidden,
                "That site isn't registered, so it can't be audited. Add it under Sites first (Marketing leads only).");
        }
        var run = await agent.RunAuditAsync(site, SeoActor.Staff(user), ct);
        return Results.Ok(run);
    }

    private static async Task<IResult> SeoRunNow(ClaimsPrincipal user, IServiceProvider services, SeoAgent agent,
        CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Run, null, "run now");
        return Results.Ok(await SeoJobs.RunCycleAsync(services, ct));
    }

    private static async Task<IResult> SeoRuns(Guid? siteId, BackOfficeDbContext db, SeoAgent agent, CancellationToken ct)
    {
        await agent.CloseStaleRunsAsync(ct);
        return Results.Ok(new
        {
            items = await db.Set<SeoAuditRun>().AsNoTracking().Where(r => siteId == null || r.SiteId == siteId)
                .OrderByDescending(r => r.StartedUtc).Take(30).ToListAsync(ct),
        });
    }

    private static async Task<IResult> SeoFindings(Guid? siteId, string? status, string? severity, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var st = SeoFindingStatuses.All.Contains(status) ? status! : SeoFindingStatuses.Open;
        var q = db.Set<SeoFinding>().AsNoTracking().Where(f => f.Status == st);
        if (siteId is not null) q = q.Where(f => f.SiteId == siteId);
        var all = await q.ToListAsync(ct);
        var shown = SeoSeverities.All.Contains(severity) ? all.Where(f => f.Severity == severity).ToList() : all;
        int Rank(string s) => Array.IndexOf(SeoSeverities.All, s);
        return Results.Ok(new
        {
            status = st,
            counts = new
            {
                high = all.Count(f => f.Severity == SeoSeverities.High),
                medium = all.Count(f => f.Severity == SeoSeverities.Medium),
                low = all.Count(f => f.Severity == SeoSeverities.Low),
            },
            items = shown.OrderBy(f => Rank(f.Severity)).ThenBy(f => f.PageUrl).ThenBy(f => f.Check).Take(1000)
                .Select(f => new
                {
                    f.Id, f.SiteId, f.Check, f.Severity, f.PageUrl, f.Message,
                    Impact = f.Impact ?? SeoCheckGuide.For(f.Check).Impact, Fix = f.Fix ?? SeoCheckGuide.For(f.Check).Fix,
                    f.Status, f.DismissNote, f.DismissedBy,
                    f.DismissedUtc, f.IsSample, f.FirstSeenUtc, f.LastSeenUtc,
                }),
        });
    }

    /// <summary>Site structure from the latest crawl (depth, internal links, sitemap) and PageSpeed results.</summary>
    private static async Task<IResult> SeoTechnical(Guid? siteId, BackOfficeDbContext db, CancellationToken ct)
    {
        var pages = db.Set<SeoPage>().AsNoTracking();
        var speeds = db.Set<SeoPageSpeed>().AsNoTracking();
        if (siteId is not null)
        {
            pages = pages.Where(p => p.SiteId == siteId);
            speeds = speeds.Where(p => p.SiteId == siteId);
        }
        var list = await pages.Select(p => new { p.SiteId, p.Url, p.StatusCode, p.Depth, p.Inlinks, p.InSitemap, p.WordCount })
            .ToListAsync(ct);
        var depthBuckets = list.Where(p => p.StatusCode == 200)
            .GroupBy(p => p.Depth is null ? "Not linked" : p.Depth >= 4 ? "4+ clicks" : $"{p.Depth} click{(p.Depth == 1 ? "" : "s")}")
            .Select(g => new { label = g.Key, count = g.Count() }).OrderBy(g => g.label).ToList();
        return Results.Ok(new
        {
            pages = list.OrderBy(p => p.Depth ?? 99).ThenByDescending(p => p.Inlinks).ThenBy(p => p.Url).Take(500),
            depth = depthBuckets,
            maxDepth = SeoStructure.MaxDepth,
            speed = (await speeds.ToListAsync(ct)).OrderBy(s => s.Score ?? 101).Select(s => new
            {
                s.SiteId, s.Url, s.Score, s.LcpMs, s.InpMs, s.Cls, s.FieldData, s.Overall, s.CheckedUtc,
                lcpPoor = s.LcpMs > TechnicalSeo.LcpPoorMs, inpPoor = s.InpMs > TechnicalSeo.InpPoorMs,
                clsPoor = s.Cls > TechnicalSeo.ClsPoor,
            }),
            note = "Speed and Core Web Vitals come from Google PageSpeed Insights (mobile). \"Real visitors\" means Google's " +
                   "field data; otherwise it's Google's lab test. Nothing here is estimated.",
        });
    }

    private static async Task<IResult> SeoDismissFinding(Guid id, SeoNoteRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var f = await db.Set<SeoFinding>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound("finding");
        var note = Clean(request?.Note, 1000);
        if (note is null) return Bad("Add a short note saying why it's being dismissed.");
        f.Status = SeoFindingStatuses.Dismissed;
        f.DismissNote = note;
        f.DismissedBy = StaffName(user);
        f.DismissedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Finding, $"finding {f.Id}", $"dismissed ({f.Check}): {note}");
        return Results.Ok(f);
    }

    private static async Task<IResult> SeoReopenFinding(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var f = await db.Set<SeoFinding>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (f is null) return NotFound("finding");
        if (f.Status != SeoFindingStatuses.Dismissed) return Problem(StatusCodes.Status409Conflict, "Only dismissed findings can be reopened.");
        f.Status = SeoFindingStatuses.Open;
        f.DismissNote = null;
        f.DismissedBy = null;
        f.DismissedUtc = null;
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Finding, $"finding {f.Id}", $"reopened ({f.Check})");
        return Results.Ok(f);
    }

    // ---------- Recommendations ----------

    private static async Task<IResult> SeoRecommendations(Guid? siteId, string? status, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var st = SeoRecommendationStatuses.All.Contains(status) ? status! : SeoRecommendationStatuses.ToReview;
        var q = db.Set<SeoRecommendation>().AsNoTracking();
        if (siteId is not null) q = q.Where(r => r.SiteId == siteId);
        var counts = await q.GroupBy(r => r.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var rows = await q.Where(r => r.Status == st).OrderByDescending(r => r.UpdatedUtc).Take(1000).ToListAsync(ct);
        var sites = await db.Set<SeoSite>().AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        int Order(string f) => Array.IndexOf(SeoFields.All, f);
        return Results.Ok(new
        {
            status = st,
            counts = SeoRecommendationStatuses.All.ToDictionary(s => s, s => counts.Where(c => c.Key == s).Sum(c => c.Count)),
            groups = rows.GroupBy(r => (r.SiteId, r.PageUrl)).OrderBy(g => g.Key.PageUrl).Select(g => new
            {
                siteId = g.Key.SiteId,
                siteName = sites.GetValueOrDefault(g.Key.SiteId),
                pageUrl = g.Key.PageUrl,
                isSample = g.Any(r => r.IsSample),
                items = g.OrderBy(r => Order(r.Field)).Select(r => new
                {
                    r.Id, r.Field, r.Current, r.Proposed, r.Reason, r.Status, r.IsSample, r.AutoApproved, r.Edited,
                    r.CreatedBy, r.DecidedBy, r.DecidedUtc, r.ExportedUtc, r.CreatedUtc, maxLength = SeoProposalRules.MaxLength(r.Field),
                }),
            }),
        });
    }

    private static async Task<IResult> SeoDraft(SeoSiteScopeRequest? request, ClaimsPrincipal user, SeoAgent agent,
        CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        // Without AI, canonical link fixes are still drafted; the result says the rest needs AI.
        var result = await agent.DraftRecommendationsAsync(request?.SiteId, SeoActor.Staff(user), applyPolicy: false, ct);
        return Results.Ok(result);
    }

    private static async Task<IResult> SeoEditRecommendation(Guid id, SeoEditRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var r = await db.Set<SeoRecommendation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound("suggestion");
        if (r.Status == SeoRecommendationStatuses.Exported)
            return Problem(StatusCodes.Status409Conflict, "This change has already been exported. Run the drafts again for a new one.");
        if (SeoProposalRules.Validate(r.Field, request?.Proposed, out var text, r.PageUrl) is { } reason) return Bad(reason);
        r.Proposed = text;
        r.Edited = true;
        r.AutoApproved = false;
        r.Status = SeoRecommendationStatuses.ToReview; // an edit is reviewed again
        r.DecidedBy = null;
        r.DecidedUtc = null;
        r.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Recommendation, $"recommendation {r.Id}", "edited");
        return Results.Ok(r);
    }

    private static Task<IResult> SeoApproveRecommendation(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct) =>
        SeoDecide(id, SeoRecommendationStatuses.Approved, user, db, agent, clock, ct);

    private static Task<IResult> SeoRejectRecommendation(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct) =>
        SeoDecide(id, SeoRecommendationStatuses.Rejected, user, db, agent, clock, ct);

    private static async Task<IResult> SeoDecide(Guid id, string status, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var r = await db.Set<SeoRecommendation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound("suggestion");
        if (r.Status == SeoRecommendationStatuses.Exported)
            return Problem(StatusCodes.Status409Conflict, "This change has already been exported.");
        // Stored text was validated when drafted or edited; check again in case the rules have tightened since.
        if (status == SeoRecommendationStatuses.Approved && SeoProposalRules.Validate(r.Field, r.Proposed, out _, r.PageUrl) is { } reason)
            return Bad($"This suggestion can't be approved: {reason} Edit it first.");
        var now = Now(clock);
        r.Status = status;
        r.AutoApproved = false;
        r.DecidedBy = StaffName(user);
        r.DecidedUtc = now;
        r.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Recommendation, $"recommendation {r.Id}",
            status == SeoRecommendationStatuses.Approved ? "approved" : "rejected");
        return Results.Ok(r);
    }

    /// <summary>
    /// Approved, real (non-sample) changes not yet exported, as a change list and CSV. They're marked exported, so a
    /// second export returns nothing new. Applying them to the website is up to the web team: nothing is published.
    /// </summary>
    private static async Task<IResult> SeoExport(SeoSiteScopeRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var q = db.Set<SeoRecommendation>()
            .Where(r => r.Status == SeoRecommendationStatuses.Approved && !r.IsSample && r.ExportedUtc == null);
        if (request?.SiteId is { } siteId) q = q.Where(r => r.SiteId == siteId);
        var rows = (await q.ToListAsync(ct)).OrderBy(r => r.PageUrl).ThenBy(r => Array.IndexOf(SeoFields.All, r.Field)).ToList();
        var now = Now(clock);
        foreach (var r in rows)
        {
            r.Status = SeoRecommendationStatuses.Exported;
            r.ExportedUtc = now;
            r.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        var items = rows.Select(r => new SeoExportRow(r.PageUrl, r.Field, r.Current, r.Proposed)).ToList();
        var csv = new StringBuilder("url,field,current,proposed\r\n");
        foreach (var i in items)
            csv.Append(string.Join(',', new[] { i.Url, i.Field, i.Current ?? "", i.Proposed }.Select(CsvCell))).Append("\r\n");
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Export,
            request?.SiteId is { } s ? $"site {s}" : "all sites", $"exported {items.Count} changes");
        return Results.Ok(new
        {
            count = items.Count,
            items,
            csv = items.Count == 0 ? null : csv.ToString(),
            fileName = $"seo-changes-{now:yyyy-MM-dd-HHmm}.csv",
        });
    }

    /// <summary>Quotes a CSV cell and defuses spreadsheet formulas.</summary>
    internal static string CsvCell(string value)
    {
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    // ---------- Keyword suggestions ----------

    private static async Task<IResult> SeoKeywordSuggestions(string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var st = SeoSuggestionStatuses.All.Contains(status) ? status! : SeoSuggestionStatuses.Suggested;
        var all = await db.Set<SeoKeywordSuggestion>().AsNoTracking().ToListAsync(ct);
        return Results.Ok(new
        {
            status = st,
            counts = SeoSuggestionStatuses.All.ToDictionary(s => s, s => all.Count(k => k.Status == s)),
            items = all.Where(k => k.Status == st).OrderBy(k => k.Source).ThenBy(k => k.Keyword)
                .Select(k => new { k.Id, k.Keyword, k.Source, k.Reason, k.Status, k.DecidedBy, k.DecidedUtc, k.CreatedUtc }),
        });
    }

    private static async Task<IResult> SeoSuggestKeywords(ClaimsPrincipal user, SeoAgent agent, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        return Results.Ok(await agent.SuggestKeywordsAsync(SeoActor.Staff(user), ct));
    }

    /// <summary>Approving starts tracking the keyword (if it isn't tracked already).</summary>
    private static async Task<IResult> SeoApproveKeyword(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var k = await db.Set<SeoKeywordSuggestion>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null) return NotFound("keyword idea");
        var now = Now(clock);
        k.Status = SeoSuggestionStatuses.Approved;
        k.DecidedBy = StaffName(user);
        k.DecidedUtc = now;
        if (!await db.Set<KeywordTrack>().AnyAsync(t => t.Keyword == k.Keyword, ct))
            db.Set<KeywordTrack>().Add(new KeywordTrack { Keyword = k.Keyword, CreatedUtc = now });
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.KeywordSuggestion, k.Keyword, "approved (now tracked)");
        return Results.Ok(k);
    }

    private static async Task<IResult> SeoRejectKeyword(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var k = await db.Set<SeoKeywordSuggestion>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null) return NotFound("keyword idea");
        k.Status = SeoSuggestionStatuses.Rejected;
        k.DecidedBy = StaffName(user);
        k.DecidedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.KeywordSuggestion, k.Keyword, "rejected");
        return Results.Ok(k);
    }

    // ---------- Backlinks ----------

    private static object BacklinkDto(SeoBacklink b) => new
    {
        b.Id, b.SiteId, b.Kind, b.Title, b.Guidance, b.Domain, b.PageUrl, b.Status, b.Rel, b.AnchorText, b.LinkTarget,
        b.Paid, b.Notes, b.LastCheckResult, b.FirstSeenUtc, b.LastCheckedUtc, b.CreatedUtc, b.UpdatedUtc,
        paidNotSponsored = SeoAgent.PaidNotSponsored(b),
    };

    private static async Task<IResult> SeoBacklinks(Guid? siteId, string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var st = SeoBacklinkStatuses.All.Contains(status) ? status! : SeoBacklinkStatuses.Idea;
        var q = db.Set<SeoBacklink>().AsNoTracking();
        if (siteId is not null) q = q.Where(b => b.SiteId == siteId);
        var all = await q.ToListAsync(ct);
        return Results.Ok(new
        {
            status = st,
            counts = SeoBacklinkStatuses.All.ToDictionary(s => s, s => all.Count(b => b.Status == s)),
            items = all.Where(b => b.Status == st).OrderBy(b => b.Title).Select(BacklinkDto),
        });
    }

    private static async Task<SeoSite?> SeoSiteFor(BackOfficeDbContext db, Guid? siteId, CancellationToken ct) =>
        siteId is { } id
            ? await db.Set<SeoSite>().FirstOrDefaultAsync(x => x.Id == id, ct)
            : await db.Set<SeoSite>().CountAsync(ct) == 1 ? await db.Set<SeoSite>().FirstAsync(ct) : null;

    private static async Task<IResult> SeoSuggestBacklinks(SeoSiteScopeRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var site = await SeoSiteFor(db, request?.SiteId, ct);
        if (site is null) return Bad("Choose a registered site.");
        var have = (await db.Set<SeoBacklink>().Where(b => b.SiteId == site.Id).Select(b => b.Kind).ToListAsync(ct)).ToHashSet();
        var now = Now(clock);
        var added = 0;
        foreach (var idea in SeoBacklinkIdeas.All.Where(i => !have.Contains(i.Kind)))
        {
            db.Set<SeoBacklink>().Add(new SeoBacklink
            {
                SiteId = site.Id, Kind = idea.Kind, Title = idea.Title, Guidance = idea.Guidance, CreatedUtc = now, UpdatedUtc = now,
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Backlink, site.Host, $"ideas added {added}");
        return Results.Ok(new { added });
    }

    private static async Task<IResult> SeoImportBacklinks(SeoImportRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var site = await SeoSiteFor(db, request?.SiteId, ct);
        if (site is null) return Bad("Choose a registered site.");
        var text = Clean(request?.Text, MaxPaste);
        if (text is null) return Bad("Paste a list of web addresses or domains, one per line.");
        var have = (await db.Set<SeoBacklink>().Where(b => b.SiteId == site.Id && b.Domain != null).Select(b => b.Domain!)
            .ToListAsync(ct)).ToHashSet();
        var now = Now(clock);
        int added = 0, duplicates = 0, invalid = 0;
        foreach (var entry in text.Split(['\n', '\r', ',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Take(500))
        {
            if (SeoBacklinkIdeas.ParseEntry(entry) is not { } parsed || parsed.Domain == site.Host) { invalid++; continue; }
            if (!have.Add(parsed.Domain)) { duplicates++; continue; }
            db.Set<SeoBacklink>().Add(new SeoBacklink
            {
                SiteId = site.Id, Kind = "import", Title = parsed.Domain, Domain = parsed.Domain, PageUrl = parsed.PageUrl,
                CreatedUtc = now, UpdatedUtc = now,
            });
            added++;
        }
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Backlink, site.Host,
            $"imported {added}, {duplicates} duplicates, {invalid} not valid");
        return Results.Ok(new { added, duplicates, invalid });
    }

    private static async Task<IResult> SeoUpdateBacklink(Guid id, SeoBacklinkUpdateRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, SeoAgent agent, TimeProvider clock, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var b = await db.Set<SeoBacklink>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound("backlink");
        if (request is null) return Bad("Nothing to change.");
        var changes = new List<string>();
        if (request.Status is { } status)
        {
            if (!SeoBacklinkStatuses.All.Contains(status)) return Bad("Choose idea, pursuing, live, lost or skipped.");
            if (status != b.Status) changes.Add($"{b.Status} → {status}");
            b.Status = status;
        }
        if (request.PageUrl is not null)
        {
            var url = Clean(request.PageUrl, 2000);
            if (url is not null)
            {
                if (!url.Contains("://")) url = "https://" + url;
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || SeoUrlGuard.CheckUri(uri) is not null)
                    return Bad("Enter the full address of the page, for example https://example.org/members.");
                url = uri.ToString();
                b.Domain = SeoCrawler.HostKey(uri.IdnHost);
                if (b.Kind == "import") b.Title = b.Domain;
            }
            if (url != b.PageUrl) changes.Add("page address");
            b.PageUrl = url;
        }
        if (request.Notes is not null) b.Notes = Clean(request.Notes, 4000);
        if (request.Paid is { } paid)
        {
            if (paid != b.Paid) changes.Add(paid ? "marked paid" : "marked not paid");
            b.Paid = paid;
        }
        b.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Backlink, $"backlink {b.Id}",
            changes.Count == 0 ? "notes" : string.Join("; ", changes));
        return Results.Ok(BacklinkDto(b));
    }

    private static async Task<IResult> SeoCheckBacklink(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoAgent agent, CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var b = await db.Set<SeoBacklink>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound("backlink");
        var site = await db.Set<SeoSite>().FirstOrDefaultAsync(x => x.Id == b.SiteId, ct);
        if (site is null) return NotFound("site");
        if (b.PageUrl is null) return Bad("Add the address of the page that should link to you first.");
        var result = await agent.CheckBacklinkAsync(b, site, SeoActor.Staff(user), ct);
        return Results.Ok(new { result, backlink = BacklinkDto(b) });
    }

    private static async Task<IResult> SeoOutreach(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, SeoAgent agent,
        CancellationToken ct)
    {
        if (await SeoPausedAsync(agent, ct) is { } paused) return paused;
        var b = await db.Set<SeoBacklink>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (b is null) return NotFound("backlink");
        var site = await db.Set<SeoSite>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == b.SiteId, ct);
        if (site is null) return NotFound("site");
        await agent.WriteAuditAsync(SeoActor.Staff(user), SeoAuditActions.Backlink, $"backlink {b.Id}", "outreach draft (not sent)");
        return Results.Ok(new
        {
            draft = SeoBacklinkIdeas.OutreachDraft(site, b),
            sent = false,
            note = "Draft only: nothing has been sent. Copy it into your own email, replace [Your name] and check every detail.",
        });
    }
}
