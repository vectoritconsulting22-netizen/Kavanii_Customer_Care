using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- Automation controls ----------

/// <summary>How much an activity may do on its own.</summary>
public static class AutomationModes
{
    /// <summary>Only suggests: nothing runs by itself; staff act on the suggestion.</summary>
    public const string Advisory = "advisory";

    /// <summary>Runs once someone approves it (the default, and how things worked before).</summary>
    public const string Approval = "approval";

    /// <summary>Runs approved work on its own, within its rules.</summary>
    public const string Autopilot = "autopilot";

    public static readonly string[] All = [Advisory, Approval, Autopilot];
}

/// <summary>The activities with a mode, and what each mode means for them.</summary>
public static class AutomationActivities
{
    public const string WebsitePublishing = "website-publishing";
    public const string EmailSequences = "email-sequences";
    public const string SeoAgent = "seo-agent";
    public const string AiSalesCalls = "ai-sales-calls";
    public const string BacklinkOutreach = "backlink-outreach";
    public const string SocialPublishing = "social-publishing";
    public const string Ads = "ads";
    public static readonly string[] All =
        [WebsitePublishing, EmailSequences, SeoAgent, SocialPublishing, BacklinkOutreach, Ads, AiSalesCalls];

    public static string Label(string a) => a switch
    {
        WebsitePublishing => "Website publishing",
        EmailSequences => "Email sequences",
        SeoAgent => "SEO agent",
        AiSalesCalls => "AI sales calls",
        BacklinkOutreach => "Backlink outreach follow-ups",
        SocialPublishing => "Social publishing",
        Ads => "Ad changes",
        _ => a,
    };

    public static string Explain(string a) => a switch
    {
        WebsitePublishing => "Advisory: scheduled and approve-then-publish posts wait; staff publish by hand. Approval or autopilot: approved posts go out on schedule.",
        EmailSequences => "Advisory: active sequences don't send. Approval or autopilot: active sequences send their due steps.",
        BacklinkOutreach => "Advisory: follow-ups aren't drafted. Approval: due follow-ups are drafted for a person to approve. Autopilot: due follow-ups (at most two) send on their own. The first email always needs a person.",
        SeoAgent => "Advisory: no scheduled SEO runs. Approval: scheduled runs draft fixes for review. Autopilot: the agent's own draft policy applies.",
        AiSalesCalls => "Advisory: campaigns show who would be called; nothing dials. Approval: a person presses Call next for each call. Autopilot: active campaigns dial on their own, one at a time. Always locked until the compliance sign-off.",
        SocialPublishing => "Advisory: scheduled social posts wait; staff publish by hand. Approval or autopilot: approved, queued posts go out to LinkedIn, Facebook and Instagram on schedule.",
        Ads => "Advisory: ad recommendations only; nothing is changed in Google Ads. Approval: a person approves each change, then it's applied. Autopilot: negative keywords for wasted search terms are added within the budget cap; budgets and pauses still need a person.",
        _ => "",
    };
}

/// <summary>The kinds of work the emergency stop can halt.</summary>
public static class AutomationStops
{
    public const string Publishing = "publishing";
    public const string Outbound = "outbound";
    public const string Ads = "ads";
}

/// <summary>Automation controls (one row, Id 1): the emergency stops and each activity's mode.</summary>
public sealed class AutomationSettings
{
    public int Id { get; set; } = 1;
    public bool StopPublishing { get; set; }
    public bool StopOutbound { get; set; }
    public bool StopAds { get; set; }
    public string? StopReason { get; set; }
    public string? StoppedBy { get; set; }
    public DateTime? StoppedUtc { get; set; }
    public string WebsitePublishingMode { get; set; } = AutomationModes.Approval;
    public string EmailSequencesMode { get; set; } = AutomationModes.Approval;
    /// <summary>
    /// Autopilot by default so the SEO agent keeps its own "auto-approve gaps" policy as before. Its approvals only queue
    /// suggestions for export; nothing is published.
    /// </summary>
    public string SeoAgentMode { get; set; } = AutomationModes.Autopilot;

    /// <summary>Advisory by default: AI sales calls never dial until someone chooses approval or autopilot.</summary>
    public string AiSalesCallsMode { get; set; } = AutomationModes.Advisory;
    /// <summary>Approval by default: outreach follow-ups are drafted, and a person sends each one.</summary>
    public string BacklinkOutreachMode { get; set; } = AutomationModes.Approval;
    public string SocialPublishingMode { get; set; } = AutomationModes.Approval;
    /// <summary>Changes to Google Ads (negatives, budgets, pauses). Approval by default.</summary>
    public string AdsMode { get; set; } = AutomationModes.Approval;

    /// <summary>Where job failure alerts are emailed (empty: only shown in the Back Office).</summary>
    public string? AlertEmail { get; set; }

    /// <summary>Who gets the weekly growth report: addresses separated by commas or new lines. Empty: owners, admins and the marketing manager.</summary>
    public string? WeeklyReportRecipients { get; set; }

    /// <summary>The Monday (Sydney, yyyy-MM-dd) of the week the report was last sent for. Stops a second send in the same week.</summary>
    public string? WeeklyReportLastWeek { get; set; }

    public DateTime? WeeklyReportSentUtc { get; set; }

    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    public string ModeOf(string activity) => activity switch
    {
        AutomationActivities.WebsitePublishing => WebsitePublishingMode,
        AutomationActivities.EmailSequences => EmailSequencesMode,
        AutomationActivities.SeoAgent => SeoAgentMode,
        AutomationActivities.AiSalesCalls => AiSalesCallsMode,
        AutomationActivities.BacklinkOutreach => BacklinkOutreachMode,
        AutomationActivities.SocialPublishing => SocialPublishingMode,
        AutomationActivities.Ads => AdsMode,
        _ => AutomationModes.Approval,
    };

    public bool Stopped(string stop) => stop switch
    {
        AutomationStops.Publishing => StopPublishing,
        AutomationStops.Outbound => StopOutbound,
        AutomationStops.Ads => StopAds,
        _ => false,
    };
}

public sealed class AutomationSettingsConfiguration : IEntityTypeConfiguration<AutomationSettings>
{
    public void Configure(EntityTypeBuilder<AutomationSettings> e)
    {
        e.ToTable("MarketingAutomation");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.StopReason).HasMaxLength(300);
        e.Property(x => x.StoppedBy).HasMaxLength(200);
        e.Property(x => x.WebsitePublishingMode).HasMaxLength(20).IsRequired();
        e.Property(x => x.EmailSequencesMode).HasMaxLength(20).IsRequired();
        e.Property(x => x.SeoAgentMode).HasMaxLength(20).IsRequired();
        e.Property(x => x.AiSalesCallsMode).HasMaxLength(20).IsRequired().HasDefaultValue(AutomationModes.Advisory);
        e.Property(x => x.BacklinkOutreachMode).HasMaxLength(20).IsRequired().HasDefaultValue(AutomationModes.Approval);
        e.Property(x => x.SocialPublishingMode).HasMaxLength(20).IsRequired().HasDefaultValue(AutomationModes.Approval);
        e.Property(x => x.AdsMode).HasMaxLength(20).IsRequired().HasDefaultValue(AutomationModes.Approval);
        e.Property(x => x.AlertEmail).HasMaxLength(254);
        e.Property(x => x.WeeklyReportRecipients).HasMaxLength(2000);
        e.Property(x => x.WeeklyReportLastWeek).HasMaxLength(10);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public static class Automation
{
    public static async Task<AutomationSettings> LoadAsync(BackOfficeDbContext db, CancellationToken ct) =>
        await db.Set<AutomationSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct) ?? new AutomationSettings();

    /// <summary>Why this kind of work is stopped right now, or null.</summary>
    public static async Task<string?> StoppedAsync(BackOfficeDbContext db, string stop, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        if (!s.Stopped(stop)) return null;
        var what = stop switch
        {
            AutomationStops.Publishing => "Publishing",
            AutomationStops.Outbound => "Outbound email, SMS and calls",
            _ => "Ads",
        };
        return $"{what} are stopped by the emergency stop{(s.StoppedBy is { } by ? $" ({by})" : "")}" +
               $"{(s.StopReason is { Length: > 0 } r ? $": {r}" : "")}. Turn it off in Command centre → Automation.";
    }

    public static async Task<string> ModeAsync(BackOfficeDbContext db, string activity, CancellationToken ct) =>
        (await LoadAsync(db, ct)).ModeOf(activity);
}

// ---------- Job runs ----------

public static class JobNames
{
    public const string MarketingUpkeep = "marketing-upkeep";
    public const string SeoAgent = "seo-agent";
    public const string CustomerHealth = "customer-health";
    public const string Engage = "engage";
    public const string RevenueSnapshot = "revenue-snapshot";
    public const string RetentionSignals = "retention-signals";
    public const string WebsiteVisits = "website-visits";
    public const string ChatIntelligence = "chat-intelligence";
    public const string WeeklyReport = "weekly-report";
    public static readonly string[] All =
        [MarketingUpkeep, SeoAgent, CustomerHealth, Engage, RevenueSnapshot, RetentionSignals, WebsiteVisits, ChatIntelligence, WeeklyReport];

    public static string Label(string job) => job switch
    {
        MarketingUpkeep => "Marketing upkeep (daily)",
        SeoAgent => "SEO agent (scheduled)",
        CustomerHealth => "Customer health (nightly)",
        Engage => "Sequences, reviews and scheduled posts (every 15 minutes)",
        RevenueSnapshot => "Revenue snapshots (nightly)",
        RetentionSignals => "Retention risk scores (nightly)",
        WebsiteVisits => "Website visit totals and retention (nightly)",
        ChatIntelligence => "Website chat summaries and hot-lead alerts (every 15 minutes)",
        WeeklyReport => "Weekly growth report (Monday 8 am Sydney)",
        _ => job,
    };
}

public static class JobRunStatuses
{
    public const string Running = "running";
    public const string Ok = "ok";
    public const string Failed = "failed";
}

/// <summary>One run of a background job (or a retry of one), kept so failures are visible and not only logged.</summary>
public sealed class JobRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Job { get; set; } = "";

    /// <summary>schedule or staff.</summary>
    public string Trigger { get; set; } = "schedule";

    public string? StartedBy { get; set; }
    public int Attempt { get; set; } = 1;
    public string Status { get; set; } = JobRunStatuses.Running;
    public string? Summary { get; set; }
    public string? Error { get; set; }
    public bool AlertSent { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
}

public sealed class JobRunConfiguration : IEntityTypeConfiguration<JobRun>
{
    public void Configure(EntityTypeBuilder<JobRun> e)
    {
        e.ToTable("JobRun");
        e.HasKey(x => x.Id);
        e.Property(x => x.Job).HasMaxLength(40).IsRequired();
        e.Property(x => x.Trigger).HasMaxLength(20).IsRequired();
        e.Property(x => x.StartedBy).HasMaxLength(200);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Summary).HasMaxLength(1000);
        e.Property(x => x.Error).HasMaxLength(2000);
        e.HasIndex(x => new { x.Job, x.StartedUtc });
        e.HasIndex(x => x.Status);
    }
}

/// <summary>
/// Runs a job with a record of each attempt. A failed attempt is retried (Jobs:Retries, default 1, after
/// Jobs:RetrySeconds, default 60). When the last attempt fails, the alert address in the automation settings gets an
/// email, and the failure shows in the command centre until a later run succeeds.
/// </summary>
public static class JobRunner
{
    public static async Task<JobRun> RunAsync(IServiceProvider services, string job, string trigger, string? startedBy,
        Func<IServiceProvider, CancellationToken, Task<string?>> work, CancellationToken ct)
    {
        var config = services.GetRequiredService<IConfiguration>();
        var clock = services.GetRequiredService<TimeProvider>();
        // Staff pressing "Run now" see the result straight away; only scheduled runs retry.
        var retries = trigger == "staff" ? 0 : Math.Clamp(config.GetValue("Jobs:Retries", 1), 0, 5);
        var delay = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Jobs:RetrySeconds", 60), 0, 3600));
        JobRun run = null!;
        for (var attempt = 1; attempt <= retries + 1; attempt++)
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            run = new JobRun
            {
                Job = job, Trigger = trigger, StartedBy = startedBy, Attempt = attempt, StartedUtc = clock.GetUtcNow().UtcDateTime,
            };
            db.Set<JobRun>().Add(run);
            await db.SaveChangesAsync(ct);
            try
            {
                run.Summary = Cut(await work(scope.ServiceProvider, ct), 1000);
                run.Status = JobRunStatuses.Ok;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                run.Status = JobRunStatuses.Failed;
                run.Error = "Stopped because the server was shutting down.";
                run.FinishedUtc = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(CancellationToken.None);
                throw;
            }
            catch (Exception e)
            {
                run.Status = JobRunStatuses.Failed;
                run.Error = Cut($"{e.GetType().Name}: {e.Message}", 2000);
                services.GetRequiredService<ILoggerFactory>().CreateLogger("Jobs")
                    .LogWarning(e, "Job {Job} failed (attempt {Attempt}).", job, attempt);
            }
            run.FinishedUtc = clock.GetUtcNow().UtcDateTime;
            // Something may have been left half-saved by the failed work; record the run on its own.
            db.ChangeTracker.Clear();
            db.Set<JobRun>().Update(run);
            await db.SaveChangesAsync(ct);
            if (run.Status == JobRunStatuses.Ok) return run;
            if (attempt <= retries && delay > TimeSpan.Zero) await Task.Delay(delay, clock, ct);
        }
        await AlertAsync(services, run, ct);
        return run;
    }

    private static async Task AlertAsync(IServiceProvider services, JobRun run, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var settings = await Automation.LoadAsync(db, ct);
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        await audit.WriteAsync(AuditActorTypes.System, null, "Jobs", "jobs.failed", $"job {run.Job}", AuditStatus.Failure,
            $"attempt {run.Attempt}: {run.Error}");
        if (settings.AlertEmail is not { Length: > 0 } to) return;
        try
        {
            await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(new OutboundEmail(to, null,
                $"Back Office job failed: {JobNames.Label(run.Job)}",
                $"The job \"{JobNames.Label(run.Job)}\" failed {run.Attempt} time{(run.Attempt == 1 ? "" : "s")} in a row.\n\n" +
                $"Last error: {run.Error}\n\nIt will run again on its schedule. You can retry it now in Command centre → Automation.",
                null, null, null), ct);
            var row = await db.Set<JobRun>().FirstAsync(r => r.Id == run.Id, ct);
            row.AlertSent = run.AlertSent = true;
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            services.GetRequiredService<ILoggerFactory>().CreateLogger("Jobs").LogWarning(e, "The job failure alert couldn't be emailed.");
        }
    }

    /// <summary>The work for each known job, for the scheduler and the "Run now" button.</summary>
    public static Func<IServiceProvider, CancellationToken, Task<string?>>? Work(string job, IServiceProvider root) => job switch
    {
        JobNames.MarketingUpkeep => async (sp, ct) =>
        {
            // Keep 60 days of run history.
            var cutoff = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime.AddDays(-60);
            await sp.GetRequiredService<BackOfficeDbContext>().Set<JobRun>().Where(r => r.StartedUtc < cutoff).ExecuteDeleteAsync(ct);
            // Back Office Help questions are kept 90 days (D6).
            await Help.HelpEndpoints.PurgeAsync(sp.GetRequiredService<BackOfficeDbContext>(), cutoff.AddDays(60), ct);
            return Describe(await MarketingJobs.RunDailyAsync(root, ct));
        },
        JobNames.SeoAgent => async (_, ct) => Describe(await SeoJobs.RunScheduledAsync(root, ct)) ?? "Not due, paused or advisory.",
        JobNames.CustomerHealth => async (_, ct) => $"{await Insights.InsightsJobs.RunNightlyAsync(root, ct)} customers scored.",
        JobNames.Engage => async (_, ct) => Describe(await EngageJobs.RunAsync(root, ct)),
        JobNames.RevenueSnapshot => async (sp, ct) =>
            Describe(await sp.GetRequiredService<Analytics.RevenueSnapshotService>().RunAsync(false, ct)),
        JobNames.RetentionSignals => async (sp, ct) =>
            Describe(await sp.GetRequiredService<Retention.RetentionSignalService>().RunAsync(readUsage: true, ct)),
        JobNames.WebsiteVisits => async (sp, ct) => Describe(await sp.GetRequiredService<Visitors.VisitorJobs>().RunAsync(ct)),
        JobNames.ChatIntelligence => async (sp, ct) => Describe(await sp.GetRequiredService<Visitors.ChatInsightsJob>().RunAsync(ct)),
        JobNames.WeeklyReport => async (sp, ct) => await WeeklyReport.RunDueAsync(sp, ct),
        _ => null,
    };

    /// <summary>A record's "Name { A = 1, B = 2 }" as "A 1, B 2".</summary>
    internal static string? Describe(object? result)
    {
        if (result is null) return null;
        var text = result.ToString() ?? "";
        var open = text.IndexOf('{');
        if (open < 0) return text;
        return text[(open + 1)..].TrimEnd('}', ' ').Replace(" = ", " ").Trim();
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}

// ---------- Endpoints ----------

public sealed record AutomationRequest(bool? StopPublishing, bool? StopOutbound, bool? StopAds, string? StopReason,
    string? WebsitePublishingMode, string? EmailSequencesMode, string? SeoAgentMode, string? AlertEmail,
    string? AiSalesCallsMode = null, string? BacklinkOutreachMode = null, string? SocialPublishingMode = null,
    string? AdsMode = null);

public static partial class MarketingEndpoints
{
    public const string AutomationAuditAction = "marketing.automation";

    private static void MapAutomationEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/automation", GetAutomation);
        manage.MapPut("/automation", UpdateAutomation);
        manage.MapPost("/automation/jobs/{job}/run", RunJobNow);
        MapWeeklyReportEndpoints(view, manage);
    }

    private static async Task<IResult> GetAutomation(ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var s = await Automation.LoadAsync(db, ct);
        var since = Now(clock).AddDays(-30);
        var runs = await db.Set<JobRun>().AsNoTracking().Where(r => r.StartedUtc >= since)
            .OrderByDescending(r => r.StartedUtc).Take(400).ToListAsync(ct);
        var jobs = JobNames.All.Select(j =>
        {
            var mine = runs.Where(r => r.Job == j).ToList();
            var last = mine.FirstOrDefault();
            var lastOk = mine.FirstOrDefault(r => r.Status == JobRunStatuses.Ok);
            return new
            {
                job = j, label = JobNames.Label(j), lastRun = last, lastSuccessUtc = lastOk?.FinishedUtc,
                failing = last?.Status == JobRunStatuses.Failed,
                failuresLast30Days = mine.Count(r => r.Status == JobRunStatuses.Failed),
                runs = mine.Take(10),
            };
        });
        return Results.Ok(new
        {
            settings = new
            {
                s.StopPublishing, s.StopOutbound, s.StopAds, s.StopReason, s.StoppedBy, s.StoppedUtc, s.AlertEmail,
                s.UpdatedBy, s.UpdatedUtc,
            },
            activities = AutomationActivities.All.Select(a => new
            {
                key = a, label = AutomationActivities.Label(a), mode = s.ModeOf(a), explain = AutomationActivities.Explain(a),
            }),
            jobs,
            adsNote = "The ads stop blocks every Google Ads change from the Back Office (negatives, budgets, pauses), whatever the mode.",
            canManage = CanManage(user),
        });
    }

    private static async Task<IResult> UpdateAutomation(AutomationRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Nothing to change.");
        foreach (var m in new[] { r.WebsitePublishingMode, r.EmailSequencesMode, r.SeoAgentMode, r.AiSalesCallsMode,
                     r.BacklinkOutreachMode, r.SocialPublishingMode, r.AdsMode })
            if (m is not null && !AutomationModes.All.Contains(m)) return Bad("Choose advisory, approval or autopilot.");
        var email = Clean(r.AlertEmail, 254);
        if (email is not null && (!email.Contains('@') || email.Contains(' '))) return Bad("Enter a valid alert email address.");
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (s is null) db.Set<AutomationSettings>().Add(s = new AutomationSettings());
        var now = Now(clock);
        var wasStopped = s.StopPublishing || s.StopOutbound || s.StopAds;
        var changes = new List<string>();
        void Flag(string name, bool? value, bool current, Action<bool> set)
        {
            if (value is not { } v || v == current) return;
            set(v);
            changes.Add($"{name} {(v ? "stopped" : "resumed")}");
        }
        Flag("publishing", r.StopPublishing, s.StopPublishing, v => s.StopPublishing = v);
        Flag("outbound", r.StopOutbound, s.StopOutbound, v => s.StopOutbound = v);
        Flag("ads", r.StopAds, s.StopAds, v => s.StopAds = v);
        var stopped = s.StopPublishing || s.StopOutbound || s.StopAds;
        if (stopped && (!wasStopped || r.StopReason is not null))
        {
            s.StopReason = Clean(r.StopReason, 300);
            s.StoppedBy = StaffName(user);
            s.StoppedUtc = now;
        }
        if (!stopped) s.StopReason = s.StoppedBy = null;
        if (!stopped) s.StoppedUtc = null;
        void Mode(string activity, string? value, Func<string> get, Action<string> set)
        {
            if (value is null || value == get()) return;
            set(value);
            changes.Add($"{AutomationActivities.Label(activity)}: {value}");
        }
        Mode(AutomationActivities.WebsitePublishing, r.WebsitePublishingMode, () => s.WebsitePublishingMode, v => s.WebsitePublishingMode = v);
        Mode(AutomationActivities.EmailSequences, r.EmailSequencesMode, () => s.EmailSequencesMode, v => s.EmailSequencesMode = v);
        Mode(AutomationActivities.SeoAgent, r.SeoAgentMode, () => s.SeoAgentMode, v => s.SeoAgentMode = v);
        Mode(AutomationActivities.AiSalesCalls, r.AiSalesCallsMode, () => s.AiSalesCallsMode, v => s.AiSalesCallsMode = v);
        Mode(AutomationActivities.BacklinkOutreach, r.BacklinkOutreachMode, () => s.BacklinkOutreachMode, v => s.BacklinkOutreachMode = v);
        Mode(AutomationActivities.SocialPublishing, r.SocialPublishingMode, () => s.SocialPublishingMode, v => s.SocialPublishingMode = v);
        Mode(AutomationActivities.Ads, r.AdsMode, () => s.AdsMode, v => s.AdsMode = v);
        if (r.AlertEmail is not null && email != s.AlertEmail)
        {
            s.AlertEmail = email;
            changes.Add(email is null ? "alert email removed" : "alert email set");
        }
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        if (changes.Count > 0)
            await audit.WriteStaffAsync(user, AutomationAuditAction, null, AuditStatus.Success, string.Join("; ", changes));
        return await GetAutomation(user, db, clock, ct);
    }

    private static async Task<IResult> RunJobNow(string job, ClaimsPrincipal user, IServiceProvider services, AuditLog audit,
        CancellationToken ct)
    {
        if (JobRunner.Work(job, services) is not { } work) return NotFound("job");
        var run = await JobRunner.RunAsync(services, job, "staff", StaffName(user), work, ct);
        await audit.WriteStaffAsync(user, AutomationAuditAction, $"job {job}", run.Status == JobRunStatuses.Ok ? AuditStatus.Success : AuditStatus.Failure,
            $"run now: {run.Status}");
        return Results.Ok(run);
    }
}
