using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One recommendation line in the report.</summary>
public sealed record WeeklyReportItem(string Action, string Impact, string? Link);

/// <summary>The numbers in the weekly report, all from the calculations the Growth screens already use.</summary>
public sealed record WeeklyReportModel(DateOnly From, DateOnly To, int ActiveCustomers, int TargetCustomers, DateOnly TargetDate,
    string Status, decimal NeededPerMonth, decimal AtPacePerMonth, string? ForecastMonth, IReadOnlyList<FunnelStage> Funnel,
    decimal AdSpend, decimal? CostPerCustomer, int ApprovedLastWeek, int DoneLastWeek, IReadOnlyList<WeeklyReportItem> TopOpen,
    string? DashboardUrl);

public sealed record WeeklyReportEmail(string Subject, string Text, string Html);

/// <summary>When the weekly report goes out, who gets it, and what it says. Plain rules, kept apart from the database.</summary>
public static class WeeklyReportRules
{
    public const int SendHour = 8;
    public const int TopCount = 3;

    public static readonly TimeZoneInfo Sydney = SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    /// <summary>Clock time in Sydney, daylight saving included.</summary>
    public static DateTime Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Sydney);

    /// <summary>The Monday of the Sydney week that contains this moment.</summary>
    public static DateOnly WeekStart(DateTime utc)
    {
        var day = DateOnly.FromDateTime(Local(utc));
        return day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
    }

    public static string WeekKey(DateOnly monday) => monday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Due from Monday 8 am Sydney, and until the end of Tuesday so a restart or an outage on Monday still sends it. Once
    /// per Sydney week: the week last sent for is stored.
    /// </summary>
    public static bool IsDue(DateTime utc, string? lastSentWeek)
    {
        var local = Local(utc);
        var inWindow = local.DayOfWeek == DayOfWeek.Tuesday || (local.DayOfWeek == DayOfWeek.Monday && local.Hour >= SendHour);
        return inWindow && lastSentWeek != WeekKey(WeekStart(utc));
    }

    /// <summary>The week the report covers: Monday to Sunday, the week before this one.</summary>
    public static (DateOnly From, DateOnly To) ReportWeek(DateTime utc)
    {
        var monday = WeekStart(utc);
        return (monday.AddDays(-7), monday.AddDays(-1));
    }

    /// <summary>Addresses from a comma or new-line list: valid, lower case, no repeats.</summary>
    public static List<string> ParseRecipients(string? text) =>
        (text ?? "").Split([',', ';', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(EngageRules.Email).OfType<string>().Distinct().ToList();

    private static string Money(decimal v) => "$" + v.ToString("N0", CultureInfo.InvariantCulture);

    private static string Day(DateOnly d) => d.ToString("d MMM", CultureInfo.InvariantCulture);

    public static string StatusText(WeeklyReportModel m) => m.Status switch
    {
        "reached" => "Target reached.",
        "on-track" => "On track.",
        "behind" => "Behind pace.",
        "passed" => "The target date has passed. Set a new target.",
        _ => "",
    };

    public static WeeklyReportEmail Render(WeeklyReportModel m, bool test)
    {
        var period = $"{Day(m.From)} to {Day(m.To)}";
        var subject = (test ? "[Test] " : "") + $"Kavanii growth report: week of {Day(m.From)}";
        var text = new StringBuilder();
        var html = new StringBuilder("<div style=\"font-family:Arial,Helvetica,sans-serif;font-size:14px;color:#1b2430;max-width:560px\">");
        void H(string title) { text.Append('\n').Append(title).Append('\n'); html.Append($"<h3 style=\"margin:18px 0 6px\">{WebUtility.HtmlEncode(title)}</h3>"); }
        void Line(string line) { text.Append(line).Append('\n'); html.Append($"<p style=\"margin:3px 0\">{WebUtility.HtmlEncode(line)}</p>"); }

        text.Append($"Growth report for {period}\n");
        html.Append($"<h2 style=\"margin:0 0 4px\">Growth report</h2><p style=\"margin:0;color:#5b6675\">{WebUtility.HtmlEncode(period)}</p>");

        H("Progress to target");
        Line($"{m.ActiveCustomers} of {m.TargetCustomers} paying customers by {m.TargetDate.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. {StatusText(m)}".Trim());
        Line($"Needed: {m.NeededPerMonth:0.#} new customers a month. At today's pace: {m.AtPacePerMonth:0.#} a month." +
             (m.ForecastMonth is { } f ? $" Target reached around {f}." : ""));

        H("Last week's funnel");
        foreach (var s in m.Funnel) Line($"{s.Label}: {s.Count} (the week before: {s.Previous})");

        H("Spend and cost per customer");
        Line($"Ad spend: {Money(m.AdSpend)}.");
        Line(m.CostPerCustomer is { } c ? $"Cost per new customer: {Money(c)}." : "Cost per new customer: not available (no spend or no new customers).");

        H("Recommendations");
        Line($"Approved last week: {m.ApprovedLastWeek}. Done last week: {m.DoneLastWeek}.");
        if (m.TopOpen.Count == 0) Line("Nothing open right now.");
        else
        {
            Line($"Top {m.TopOpen.Count} open:");
            var i = 1;
            foreach (var r in m.TopOpen) Line($"{i++}. {r.Action} ({r.Impact} impact)");
        }

        text.Append('\n');
        if (m.DashboardUrl is { } url)
        {
            text.Append($"Open the dashboard: {url}\n");
            html.Append($"<p style=\"margin:18px 0\"><a href=\"{WebUtility.HtmlEncode(url)}\">Open the dashboard</a></p>");
        }
        else
        {
            text.Append("Open Growth, then Dashboard in the Back Office.\n");
            html.Append("<p style=\"margin:18px 0\">Open Growth, then Dashboard in the Back Office.</p>");
        }
        const string foot = "This is an internal email for Kavanii staff. Change who gets it in Command centre, Automation.";
        text.Append('\n').Append(foot).Append('\n');
        html.Append($"<p style=\"color:#5b6675;font-size:12px\">{WebUtility.HtmlEncode(foot)}</p></div>");
        return new WeeklyReportEmail(subject, text.ToString(), html.ToString());
    }
}

/// <summary>Builds the weekly report and sends it. An internal staff email: the marketing outbound stop doesn't apply.</summary>
public static class WeeklyReport
{
    private static readonly Guid AdminRole = StaffRoleDefinition.BuiltInId(StaffRole.Admin);
    private static readonly Guid OwnerRole = StaffRoleDefinition.BuiltInId(StaffRole.PlatformOwner);
    private static readonly Guid MarketingManagerRole = new("6b1c0f0e-0000-4000-8000-000000000008");

    public static async Task<WeeklyReportModel> BuildAsync(BackOfficeDbContext db, MarketingSettings marketing, DateTime now,
        CancellationToken ct)
    {
        var (from, to) = WeeklyReportRules.ReportWeek(now);
        var dash = await new MarketingDashboardService(db).BuildAsync(from, to, now, ct);
        var startUtc = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endUtc = to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var decided = await db.Set<MarketingRecommendation>().AsNoTracking()
            .Where(r => r.DecidedUtc >= startUtc && r.DecidedUtc < endUtc)
            .Select(r => r.Status).ToListAsync(ct);
        var top = await db.Set<MarketingRecommendation>().AsNoTracking().Where(r => r.Status == RecommendationStatuses.Open)
            .OrderByDescending(r => r.Priority).ThenBy(r => r.CreatedUtc).Take(WeeklyReportRules.TopCount).ToListAsync(ct);
        var p = dash.Progress;
        var url = marketing.PublicBaseUrl is { Length: > 0 } b ? b + "/#/marketing/dashboard" : null;
        return new WeeklyReportModel(from, to, p.ActiveCustomers, p.TargetCustomers, p.TargetDate, p.Status, p.NeededPerMonth,
            p.AtPacePerMonth, p.ForecastMonth, dash.Funnel, dash.Money.AdSpend, dash.Money.CostPerCustomer,
            decided.Count(s => s == RecommendationStatuses.Approved), decided.Count(s => s == RecommendationStatuses.Done),
            top.Select(r => new WeeklyReportItem(r.Action, r.Impact, r.Link)).ToList(), url);
    }

    /// <summary>
    /// The people who get it: the saved list, or (when empty) every active person with the Admin, Platform owner or
    /// Marketing manager role.
    /// </summary>
    public static async Task<(List<string> Emails, bool IsDefault)> RecipientsAsync(BackOfficeDbContext db, AutomationSettings s,
        CancellationToken ct)
    {
        var saved = WeeklyReportRules.ParseRecipients(s.WeeklyReportRecipients);
        if (saved.Count > 0) return (saved, false);
        var staff = await db.StaffUsers.AsNoTracking().Where(u => u.IsActive &&
                (u.Role == StaffRole.Admin || u.Role == StaffRole.PlatformOwner ||
                 u.RoleDefinitionId == AdminRole || u.RoleDefinitionId == OwnerRole || u.RoleDefinitionId == MarketingManagerRole))
            .Select(u => u.Email).ToListAsync(ct);
        return (staff.Select(e => e.Trim().ToLowerInvariant()).Distinct().OrderBy(e => e).ToList(), true);
    }

    /// <summary>Sends the report if it's due and wasn't sent for this week. Returns what to show in the job history.</summary>
    public static async Task<string?> RunDueAsync(IServiceProvider sp, CancellationToken ct) =>
        await RunDueAsync(sp, sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime, ct);

    public static async Task<string?> RunDueAsync(IServiceProvider sp, DateTime now, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (!WeeklyReportRules.IsDue(now, s?.WeeklyReportLastWeek)) return "Not due: sent for this week, or not Monday 8 am yet.";
        s ??= db.Set<AutomationSettings>().Add(new AutomationSettings()).Entity;
        var (emails, _) = await RecipientsAsync(db, s, ct);
        if (emails.Count == 0) return "No recipients. Add an address in Command centre, Automation.";

        var model = await BuildAsync(db, sp.GetRequiredService<MarketingSettings>(), now, ct);
        var mail = WeeklyReportRules.Render(model, test: false);
        var domain = sp.GetRequiredService<IOptionsMonitor<EmailOptions>>().CurrentValue.MessageIdDomain;
        var sender = sp.GetRequiredService<IEmailSender>();
        var sent = 0;
        string? failure = null;
        foreach (var to in emails)
        {
            try
            {
                await sender.SendAsync(new OutboundEmail(to, null, mail.Subject, mail.Text,
                    $"<weekly-report-{Guid.NewGuid():N}@{domain}>", null, null, mail.Html), ct);
                sent++;
            }
            catch (Exception e) when (e is not OperationCanceledException) { failure ??= e.Message; }
        }
        // Mark the week once at least one went; a total failure leaves it unmarked so the job's retry sends it.
        if (sent == 0) throw new InvalidOperationException("The weekly report couldn't be sent: " + failure);
        s.WeeklyReportLastWeek = WeeklyReportRules.WeekKey(WeeklyReportRules.WeekStart(now));
        s.WeeklyReportSentUtc = now;
        await db.SaveChangesAsync(ct);
        return $"Sent to {sent} of {emails.Count} for the week of {model.From:d MMM}.";
    }
}

/// <summary>Checks every 15 minutes whether the weekly report is due, and runs it as a recorded job when it is.</summary>
public sealed class WeeklyReportService(IServiceProvider services, IConfiguration configuration, TimeProvider clock,
    ILogger<WeeklyReportService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(WeeklyReportSetup.JobsEnabled, true)) return;
        try { await Task.Delay(TimeSpan.FromMinutes(4), clock, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Only a due check opens a run, so the history shows real sends, not a line every 15 minutes.
                bool due;
                await using (var scope = services.CreateAsyncScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
                    var last = await db.Set<AutomationSettings>().AsNoTracking().Select(x => x.WeeklyReportLastWeek).FirstOrDefaultAsync(stoppingToken);
                    due = WeeklyReportRules.IsDue(clock.GetUtcNow().UtcDateTime, last);
                }
                if (due)
                    await JobRunner.RunAsync(services, JobNames.WeeklyReport, "schedule", null,
                        JobRunner.Work(JobNames.WeeklyReport, services)!, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "The weekly report check failed; it runs again in 15 minutes."); }
            try { await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

public static class WeeklyReportSetup
{
    /// <summary>Jobs:WeeklyReport: false turns the schedule off (tests).</summary>
    public const string JobsEnabled = "Jobs:WeeklyReport";
}

public sealed record WeeklyReportRequest(string? Recipients);

public static partial class MarketingEndpoints
{
    private static void MapWeeklyReportEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/weekly-report", GetWeeklyReport);
        manage.MapPut("/weekly-report", SaveWeeklyReport);
        manage.MapPost("/weekly-report/test", SendWeeklyReportTest);
    }

    private static async Task<IResult> WeeklyReportView(BackOfficeDbContext db, MarketingSettings marketing, TimeProvider clock,
        bool canManage, CancellationToken ct)
    {
        var now = Now(clock);
        var s = await Automation.LoadAsync(db, ct);
        var (emails, isDefault) = await WeeklyReport.RecipientsAsync(db, s, ct);
        var model = await WeeklyReport.BuildAsync(db, marketing, now, ct);
        var mail = WeeklyReportRules.Render(model, test: false);
        return Results.Ok(new
        {
            recipients = s.WeeklyReportRecipients ?? "", effectiveRecipients = emails, usingDefault = isDefault,
            lastSentWeek = s.WeeklyReportLastWeek, lastSentUtc = s.WeeklyReportSentUtc,
            schedule = "Mondays at 8 am, Sydney time.",
            preview = new { subject = mail.Subject, text = mail.Text, weekFrom = model.From, weekTo = model.To },
            canManage,
        });
    }

    private static Task<IResult> GetWeeklyReport(ClaimsPrincipal user, BackOfficeDbContext db, MarketingSettings marketing,
        TimeProvider clock, CancellationToken ct) => WeeklyReportView(db, marketing, clock, CanManage(user), ct);

    private static async Task<IResult> SaveWeeklyReport(WeeklyReportRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        MarketingSettings marketing, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Nothing to change.");
        var text = r.Recipients ?? "";
        var parts = text.Split([',', ';', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Any(p => EngageRules.Email(p) is null)) return Bad("One of those email addresses doesn't look right.");
        var list = WeeklyReportRules.ParseRecipients(text);
        if (list.Count > 20) return Bad("Add up to 20 addresses.");
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (s is null) db.Set<AutomationSettings>().Add(s = new AutomationSettings());
        s.WeeklyReportRecipients = list.Count == 0 ? null : string.Join(", ", list);
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AutomationAuditAction, "weekly report", AuditStatus.Success,
            list.Count == 0 ? "recipients reset to the default" : $"recipients set ({list.Count})");
        return await WeeklyReportView(db, marketing, clock, true, ct);
    }

    /// <summary>Sends the report now to the signed-in person only. Doesn't mark the week as sent.</summary>
    private static async Task<IResult> SendWeeklyReportTest(ClaimsPrincipal user, BackOfficeDbContext db, MarketingSettings marketing,
        IEmailSender email, IOptionsMonitor<EmailOptions> options, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var to = EngageRules.Email(user.FindFirst(StaffClaims.Email)?.Value);
        if (to is null) return Bad("Your account has no email address to send to.");
        var model = await WeeklyReport.BuildAsync(db, marketing, Now(clock), ct);
        var mail = WeeklyReportRules.Render(model, test: true);
        try
        {
            await email.SendAsync(new OutboundEmail(to, StaffName(user), mail.Subject, mail.Text,
                $"<weekly-report-test-{Guid.NewGuid():N}@{options.CurrentValue.MessageIdDomain}>", null, null, mail.Html), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return Problem(StatusCodes.Status502BadGateway, "The test email couldn't be sent. Check the email settings.");
        }
        await audit.WriteStaffAsync(user, AutomationAuditAction, "weekly report", AuditStatus.Success, "test sent to the signed-in person");
        return Results.Ok(new { sentTo = to, realEmail = email.SendsRealEmail });
    }
}
