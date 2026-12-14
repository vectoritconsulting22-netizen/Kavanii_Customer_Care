using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

public static class RecommendationStatuses
{
    public const string Open = "open";
    public const string Approved = "approved";
    public const string Scheduled = "scheduled";
    public const string Done = "done";
    public const string Rejected = "rejected";

    /// <summary>Closed by the system: whatever it was about has been dealt with elsewhere.</summary>
    public const string Resolved = "resolved";

    public static readonly string[] Active = [Open, Approved, Scheduled];
    public static readonly string[] All = [Open, Approved, Scheduled, Done, Rejected, Resolved];
}

public static class RecommendationSources
{
    public const string SeoFinding = "seo-finding";
    public const string SeoFix = "seo-fix";
    public const string ContentReview = "content-review";
    public const string FollowUp = "follow-up";
    public const string TrialRisk = "trial-risk";
    public const string PaceAlert = "pace-alert";
    public const string JobFailure = "job-failure";
    public const string SearchOpportunity = "search-opportunity";
    public const string ContentRefresh = "content-refresh";
    public const string UsageCap = "usage-cap";
    public const string BacklinkOutreach = "backlink-outreach";
    public const string ReviewAlert = "review-alert";
    public const string HotLead = Visitors.ChatIntelligenceCandidates.HotLeadSource;
    public const string WebsiteChat = Visitors.ChatIntelligenceCandidates.WebsiteChatSource;
    public const string StrategyGate = "strategy-gate";
    public const string StrategyRoadmap = "strategy-roadmap";
    public const string StrategyKpi = "strategy-kpi";
    public const string PromoterAsk = "promoter-ask";
    public const string BlogReview = "blog-review";
    public const string BlogMissed = "blog-missed";
    public const string BlogTopics = "blog-topics";
}

public static class RecommendationImpacts
{
    public const string High = "high";
    public const string Medium = "medium";
    public const string Low = "low";

    public static int Weight(string impact) => impact switch { High => 3, Medium => 2, _ => 1 };
}

/// <summary>
/// One thing the command centre suggests: what to do, why, the evidence, the area, its likely impact and cost, a
/// priority, whether automation could do it, and what was decided and what came of it.
/// </summary>
public sealed class MarketingRecommendation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Source { get; set; } = "";

    /// <summary>Unique: the source and the thing it's about, so a refresh updates rather than duplicates.</summary>
    public string SourceKey { get; set; } = "";

    /// <summary>seo, content, sales, trials, growth or operations.</summary>
    public string Area { get; set; } = "";

    public string Action { get; set; } = "";
    public string Reason { get; set; } = "";
    public string? Evidence { get; set; }
    public string Impact { get; set; } = RecommendationImpacts.Medium;

    /// <summary>none, low, medium or high: the money or effort it takes.</summary>
    public string Cost { get; set; } = "low";

    public int Priority { get; set; }
    public bool AutomationEligible { get; set; }
    public bool RequiresApproval { get; set; }

    /// <summary>Where in the Back Office to act on it.</summary>
    public string? Link { get; set; }

    public string Status { get; set; } = RecommendationStatuses.Open;
    public DateTime? ScheduledForUtc { get; set; }
    public string? Outcome { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

public sealed class MarketingRecommendationConfiguration : IEntityTypeConfiguration<MarketingRecommendation>
{
    public void Configure(EntityTypeBuilder<MarketingRecommendation> e)
    {
        e.ToTable("MarketingRecommendation");
        e.HasKey(x => x.Id);
        e.Property(x => x.Source).HasMaxLength(30).IsRequired();
        e.Property(x => x.SourceKey).HasMaxLength(300).IsRequired();
        e.HasIndex(x => x.SourceKey).IsUnique();
        e.Property(x => x.Area).HasMaxLength(20).IsRequired();
        e.Property(x => x.Action).HasMaxLength(300).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Evidence).HasMaxLength(2000);
        e.Property(x => x.Impact).HasMaxLength(10).IsRequired();
        e.Property(x => x.Cost).HasMaxLength(10).IsRequired();
        e.Property(x => x.Link).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Outcome).HasMaxLength(1000);
        e.Property(x => x.DecidedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.Status, x.Priority });
    }
}

/// <summary>A suggestion from one of the sources, before it's saved.</summary>
public sealed record RecommendationCandidate(string Source, string SourceKey, string Area, string Action, string Reason,
    string? Evidence, string Impact, string Cost, bool AutomationEligible, bool RequiresApproval, string? Link, int Urgency = 0);

public static class RecommendationRules
{
    /// <summary>0-100: impact first, then urgency (0-20), then cheaper first.</summary>
    public static int Priority(string impact, string cost, int urgency) =>
        Math.Clamp(RecommendationImpacts.Weight(impact) * 25 + Math.Clamp(urgency, 0, 20) +
                   (cost switch { "none" => 5, "low" => 3, "medium" => 1, _ => 0 }), 0, 100);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    public static MarketingRecommendation Apply(MarketingRecommendation r, RecommendationCandidate c, DateTime now)
    {
        r.Source = c.Source;
        r.SourceKey = Cut(c.SourceKey, 300);
        r.Area = c.Area;
        r.Action = Cut(c.Action, 300);
        r.Reason = Cut(c.Reason, 1000);
        r.Evidence = c.Evidence is null ? null : Cut(c.Evidence, 2000);
        r.Impact = c.Impact;
        r.Cost = c.Cost;
        r.Priority = Priority(c.Impact, c.Cost, c.Urgency);
        r.AutomationEligible = c.AutomationEligible;
        r.RequiresApproval = c.RequiresApproval;
        r.Link = c.Link;
        r.LastSeenUtc = now;
        return r;
    }
}

/// <summary>Builds and refreshes the command centre's list from everything else in the Back Office.</summary>
public sealed class CommandCentre(BackOfficeDbContext db)
{
    public const int MaxPerSource = 40;

    /// <summary>How long a refresh stays fresh before opening the list refreshes again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    public async Task<List<RecommendationCandidate>> CandidatesAsync(DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();

        // SEO findings that are open (high and medium).
        var findings = await db.Set<SeoFinding>().AsNoTracking()
            .Where(f => f.Status == "open" && !f.IsSample && (f.Severity == "high" || f.Severity == "medium"))
            .OrderBy(f => f.Severity == "high" ? 0 : 1).ThenBy(f => f.FirstSeenUtc).Take(MaxPerSource).ToListAsync(ct);
        foreach (var f in findings)
            list.Add(new(RecommendationSources.SeoFinding, $"seo-finding:{f.Id}", "seo", $"Fix on {ShortUrl(f.PageUrl)}: {f.Message}",
                $"The site audit found this {f.Severity}-severity issue ({f.Check}).",
                $"Page {f.PageUrl}; first seen {f.FirstSeenUtc:d MMM yyyy}, last seen {f.LastSeenUtc:d MMM yyyy}.",
                f.Severity == "high" ? RecommendationImpacts.High : RecommendationImpacts.Medium, "low", false, false,
                "#/marketing/seo/audit", Urgency: Math.Min(10, (int)(now - f.FirstSeenUtc).TotalDays / 7)));

        // SEO fixes the agent drafted, waiting for review.
        var fixes = await db.Set<SeoRecommendation>().AsNoTracking().Where(r => r.Status == "to-review" && !r.IsSample)
            .OrderBy(r => r.CreatedUtc).Take(MaxPerSource).ToListAsync(ct);
        foreach (var r in fixes)
            list.Add(new(RecommendationSources.SeoFix, $"seo-fix:{r.Id}", "seo", $"Review the new {r.Field} for {ShortUrl(r.PageUrl)}",
                r.Reason ?? "The SEO agent drafted a better version.", $"Now: {r.Current ?? "(none)"}\nProposed: {r.Proposed}",
                RecommendationImpacts.Medium, "none", true, true, "#/marketing/seo/recommendations"));

        // Content waiting for someone to approve it.
        var reviews = await db.Set<ContentDraft>().AsNoTracking().Where(d => d.Status == ContentStatuses.InReview)
            .OrderBy(d => d.UpdatedUtc).Take(MaxPerSource).Select(d => new { d.Id, d.Title, d.Type, d.OwnerName, d.UpdatedUtc }).ToListAsync(ct);
        foreach (var d in reviews)
            list.Add(new(RecommendationSources.ContentReview, $"content-review:{d.Id}", "content", $"Review “{d.Title}”",
                $"This {d.Type.Replace('-', ' ')} from {d.OwnerName} is waiting for approval.",
                $"Sent for review {d.UpdatedUtc:d MMM yyyy}.", RecommendationImpacts.Medium, "none", false, true,
                $"#/marketing/content/{d.Id}", Urgency: Math.Min(15, (int)(now - d.UpdatedUtc).TotalDays * 2)));

        // Follow-ups that are overdue.
        var overdue = await db.Set<Lead>().AsNoTracking()
            .Where(l => l.NextActionDueUtc != null && l.NextActionDueUtc < now.AddHours(-12) && !PipelineRules.Closed.Contains(l.Status))
            .OrderBy(l => l.NextActionDueUtc).Take(MaxPerSource)
            .Select(l => new { l.Id, l.PracticeName, l.NextAction, l.NextActionDueUtc, l.Status, l.OpportunityValueCents, l.OwnerId })
            .ToListAsync(ct);
        foreach (var l in overdue)
        {
            var days = (int)Math.Max(1, (now - l.NextActionDueUtc!.Value).TotalDays);
            list.Add(new(RecommendationSources.FollowUp, $"follow-up:{l.Id}", "sales", $"Follow up {l.PracticeName}: {l.NextAction ?? "next step"}",
                $"This follow-up is {days} day{(days == 1 ? "" : "s")} overdue.",
                $"Status {l.Status.Replace('-', ' ')}" + (l.OpportunityValueCents is { } v ? $"; worth {MarketingEndpoints.Money(v)}/month" : ""),
                l.Status is LeadStatuses.Proposal or LeadStatuses.DemoCompleted ? RecommendationImpacts.High : RecommendationImpacts.Medium,
                "low", false, false, $"#/marketing/leads/{l.Id}", Urgency: Math.Min(20, days * 2)));
        }

        // Trials at risk: ending within a week with little onboarding, or not seen for days.
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var trials = await db.BillingAccounts.AsNoTracking().Where(a => BillingStatuses.TrialStatuses.Contains(a.Status)).ToListAsync(ct);
        foreach (var a in trials)
        {
            var ends = TrialRules.EndsUtc(a, trialDays);
            if (ends < now) continue;
            var left = TrialRules.DaysLeft(ends, now);
            var lowOnboarding = a.OnboardingPercent is null or < TrialRules.AtRiskOnboardingPercent;
            var inactive = a.LastActiveUtc is { } seen && (now - seen).TotalDays >= TrialRules.AtRiskInactiveDays;
            if (!(left <= TrialRules.EndingDays && (lowOnboarding || inactive)) && !(inactive && left <= 14)) continue;
            var why = new List<string>();
            if (lowOnboarding) why.Add(a.OnboardingPercent is { } p ? $"onboarding {p}%" : "onboarding unknown");
            if (inactive) why.Add($"not active for {(int)(now - a.LastActiveUtc!.Value).TotalDays} days");
            list.Add(new(RecommendationSources.TrialRisk, $"trial-risk:{a.Id}", "trials", $"Call {a.PracticeName} before their trial ends",
                $"The trial ends in {left} day{(left == 1 ? "" : "s")} and it's at risk: {string.Join(", ", why)}.",
                $"Trial ends {ends:d MMM yyyy}.", RecommendationImpacts.High, "low", false, false, $"#/trials/{a.Id}",
                Urgency: Math.Max(0, 20 - left * 2)));
        }

        // Pace alerts from the growth target.
        var target = await new GrowthTargetService(db).BuildAsync(now, ct);
        foreach (var alert in target.Alerts.Where(x => x.Level is "error" or "warning"))
            list.Add(new(RecommendationSources.PaceAlert, $"pace-alert:{alert.Stage}:{now:yyyy-MM}", "growth",
                alert.Stage == "overall" ? "Get back on pace for the customer target" : $"Lift {alert.Stage} this month",
                alert.Message, $"{target.ActiveCustomers} of {target.TargetCustomers} customers; status {target.Status}.",
                alert.Level == "error" ? RecommendationImpacts.High : RecommendationImpacts.Medium, "medium", false, false,
                "#/marketing/dashboard"));

        // Background jobs whose latest run failed.
        var since = now.AddDays(-7);
        var runs = await db.Set<JobRun>().AsNoTracking().Where(r => r.StartedUtc >= since && r.Status != JobRunStatuses.Running)
            .ToListAsync(ct);
        foreach (var g in runs.GroupBy(r => r.Job))
        {
            var last = g.OrderByDescending(r => r.StartedUtc).First();
            if (last.Status != JobRunStatuses.Failed) continue;
            list.Add(new(RecommendationSources.JobFailure, $"job-failure:{last.Job}", "operations", $"Retry the {JobNames.Label(last.Job)} job",
                "Its last run failed, so the work it does (and the numbers that depend on it) may be out of date.",
                $"Failed {last.FinishedUtc ?? last.StartedUtc:d MMM yyyy HH:mm} UTC, attempt {last.Attempt}: {last.Error}",
                RecommendationImpacts.High, "none", true, false, "#/marketing/automation", Urgency: 10));
        }

        list.AddRange(await SearchOpportunities.CandidatesAsync(db, now, ct));
        list.AddRange(await ContentRefresh.CandidatesAsync(db, now, ct));
        list.AddRange(await UsageCosts.CandidatesAsync(db, now, ct));
        list.AddRange(await SeoDataRules.CandidatesAsync(db, now, ct));
        list.AddRange(await ContactCentre.SalesCallRunner.CandidatesAsync(db, now, ct));
        list.AddRange(await BacklinkOutreachReplies.CandidatesAsync(db, now, ct));
        list.AddRange(await ReviewHistory.CandidatesAsync(db, now, ct));
        list.AddRange(await SocialPublishing.CandidatesAsync(db, now, ct));
        list.AddRange(await BusinessProfileRules.CandidatesAsync(db, now, ct));
        list.AddRange(await AiVisibilitySignals.CandidatesAsync(db, now, ct));
        list.AddRange(await AdsManager.CandidatesAsync(db, now, ct));
        list.AddRange(await AbTests.CandidatesAsync(db, now, ct));
        list.AddRange(await StrategyPlanner.CandidatesAsync(db, now, ct));
        list.AddRange(await ScorecardService.CandidatesAsync(db, now, ct));
        list.AddRange(await SatisfactionRules.CandidatesAsync(db, now, ct));
        list.AddRange(await Visitors.ChatIntelligenceCandidates.CandidatesAsync(db, now, ct));
        list.AddRange(await BlogRunner.CandidatesAsync(db, now, ct));
        return list;
    }

    /// <summary>
    /// Adds new suggestions, updates open ones, and closes ("resolved") open ones whose cause has gone. Decided ones
    /// (done or rejected) stay as they are; a scheduled one comes back as open when its time arrives.
    /// </summary>
    public async Task<(int Added, int Resolved)> RefreshAsync(DateTime now, CancellationToken ct)
    {
        var candidates = (await CandidatesAsync(now, ct)).GroupBy(c => c.SourceKey).Select(g => g.First()).ToList();
        var keys = candidates.Select(c => c.SourceKey).ToList();
        var existing = await db.Set<MarketingRecommendation>().Where(r => keys.Contains(r.SourceKey)).ToDictionaryAsync(r => r.SourceKey, ct);
        int added = 0, resolved = 0;
        foreach (var c in candidates)
        {
            if (existing.TryGetValue(c.SourceKey, out var r))
            {
                if (RecommendationStatuses.Active.Contains(r.Status)) RecommendationRules.Apply(r, c, now).UpdatedUtc = now;
                else r.LastSeenUtc = now;
                continue;
            }
            db.Set<MarketingRecommendation>().Add(RecommendationRules.Apply(new MarketingRecommendation { CreatedUtc = now, UpdatedUtc = now }, c, now));
            added++;
        }
        var gone = await db.Set<MarketingRecommendation>()
            .Where(r => RecommendationStatuses.Active.Contains(r.Status) && !keys.Contains(r.SourceKey)).ToListAsync(ct);
        foreach (var r in gone)
        {
            r.Status = RecommendationStatuses.Resolved;
            r.Outcome ??= "No longer needed: the underlying item was dealt with.";
            r.DecidedBy ??= "System";
            r.DecidedUtc ??= now;
            r.UpdatedUtc = now;
            resolved++;
        }
        foreach (var r in await db.Set<MarketingRecommendation>()
                     .Where(r => r.Status == RecommendationStatuses.Scheduled && r.ScheduledForUtc <= now).ToListAsync(ct))
        {
            r.Status = RecommendationStatuses.Open;
            r.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        return (added, resolved);
    }

    internal static string ShortUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? (u.AbsolutePath == "/" ? u.Host : u.AbsolutePath) : url;
}

// ---------- Endpoints ----------

public sealed record RecommendationDecision(string? Action, DateTime? ScheduledFor, string? Note);

public static partial class MarketingEndpoints
{
    public const string CommandAuditAction = "marketing.command";
    private static DateTime lastCommandRefresh = DateTime.MinValue;

    private static void MapCommandEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/command", GetCommand);
        view.MapPost("/command/refresh", RefreshCommand);
        view.MapPost("/command/{id:guid}/decide", DecideRecommendation);
    }

    private static async Task<IResult> GetCommand(string? status, string? area, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        if (now - lastCommandRefresh > CommandCentre.Fresh)
        {
            await new CommandCentre(db).RefreshAsync(now, ct);
            lastCommandRefresh = now;
        }
        var q = db.Set<MarketingRecommendation>().AsNoTracking();
        q = status switch
        {
            null or "" or "active" => q.Where(r => RecommendationStatuses.Active.Contains(r.Status)),
            "closed" => q.Where(r => !RecommendationStatuses.Active.Contains(r.Status)),
            _ => q.Where(r => r.Status == status),
        };
        if (Clean(area, 20) is { } a) q = q.Where(r => r.Area == a);
        var items = await q.OrderByDescending(r => r.Status == RecommendationStatuses.Open).ThenByDescending(r => r.Priority)
            .ThenBy(r => r.CreatedUtc).Take(300).ToListAsync(ct);
        var active = await db.Set<MarketingRecommendation>().AsNoTracking()
            .Where(r => RecommendationStatuses.Active.Contains(r.Status)).Select(r => new { r.Area, r.Impact }).ToListAsync(ct);
        return Results.Ok(new
        {
            items,
            byArea = active.GroupBy(r => r.Area).Select(g => new { area = g.Key, count = g.Count() }).OrderByDescending(x => x.count),
            high = active.Count(r => r.Impact == RecommendationImpacts.High),
            refreshedUtc = lastCommandRefresh,
            canManage = CanManage(user),
        });
    }

    private static async Task<IResult> RefreshCommand(ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var now = Now(clock);
        var (added, resolved) = await new CommandCentre(db).RefreshAsync(now, ct);
        lastCommandRefresh = now;
        return Results.Ok(new { added, resolved });
    }

    /// <summary>
    /// approve, reject, schedule (with a time), done (with what came of it), reopen, or "do": for a failed job, run it
    /// again now. Approving something that needs approval in its own screen (SEO fixes, content) opens that screen.
    /// </summary>
    private static async Task<IResult> DecideRecommendation(Guid id, RecommendationDecision? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, IServiceProvider services, TimeProvider clock, CancellationToken ct)
    {
        var r = await db.Set<MarketingRecommendation>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound("recommendation");
        var action = Clean(request?.Action, 20);
        var now = Now(clock);
        var note = Clean(request?.Note, 1000);
        // Marketing-wide decisions (SEO, content, growth, operations) need marketing edit; sales and trials work anyone here can do.
        if (action is "approve" or "reject" or "do" && r.Area is not ("sales" or "trials") && !CanManageArea(user, r.Area))
            return Problem(StatusCodes.Status403Forbidden, "Your role can't decide marketing recommendations.");
        switch (action)
        {
            case "approve":
                r.Status = RecommendationStatuses.Approved;
                break;
            case "reject":
                r.Status = RecommendationStatuses.Rejected;
                r.Outcome = note ?? "Rejected.";
                break;
            case "schedule":
                if (request?.ScheduledFor is not { } when || when.ToUniversalTime() <= now) return Bad("Choose a time in the future.");
                r.Status = RecommendationStatuses.Scheduled;
                r.ScheduledForUtc = when.ToUniversalTime();
                break;
            case "done":
                r.Status = RecommendationStatuses.Done;
                r.Outcome = note ?? "Done.";
                break;
            case "reopen":
                r.Status = RecommendationStatuses.Open;
                r.ScheduledForUtc = null;
                break;
            case "do":
                if (r.Source != RecommendationSources.JobFailure) return Bad("This one has to be done in its own screen: open it.");
                var job = r.SourceKey["job-failure:".Length..];
                if (JobRunner.Work(job, services) is not { } work) return NotFound("job");
                var run = await JobRunner.RunAsync(services, job, "staff", StaffName(user), work, ct);
                r.Status = run.Status == JobRunStatuses.Ok ? RecommendationStatuses.Done : RecommendationStatuses.Open;
                r.Outcome = run.Status == JobRunStatuses.Ok ? $"Ran again and succeeded: {run.Summary}" : $"Ran again and failed: {run.Error}";
                break;
            default:
                return Bad("Choose approve, reject, schedule, done, reopen or do.");
        }
        r.DecidedBy = StaffName(user);
        r.DecidedUtc = now;
        r.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, CommandAuditAction, $"recommendation {r.Id}", AuditStatus.Success,
            $"{action}: {r.Action}".Length > 400 ? $"{action}: {r.Action}"[..400] : $"{action}: {r.Action}");
        return Results.Ok(r);
    }

    /// <summary>For the daily job: keeps the list fresh even when nobody opens it.</summary>
    internal static async Task<int> RefreshCommandAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var (added, _) = await new CommandCentre(db).RefreshAsync(now, ct);
        lastCommandRefresh = now;
        return added;
    }

    internal static string Money(long cents) => (cents / 100m).ToString("C0", Infrastructure.AuCulture.Culture);
}
