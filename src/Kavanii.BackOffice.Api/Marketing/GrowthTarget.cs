using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Insights;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The growth target (one row, Id 1): how many paying customers by when, and the funnel rates to plan with. A null
/// rate means "use what the data shows" (or a labelled default when there isn't enough data yet).
/// </summary>
public sealed class GrowthTarget
{
    public int Id { get; set; } = 1;
    public int TargetCustomers { get; set; } = GrowthTargetRules.DefaultCustomers;
    public DateOnly TargetDate { get; set; } = GrowthTargetRules.DefaultDate;
    public decimal? LeadToMqlPercent { get; set; }
    public decimal? MqlToDemoPercent { get; set; }
    public decimal? DemoToTrialPercent { get; set; }
    public decimal? TrialToPaidPercent { get; set; }
    public decimal? MonthlyChurnPercent { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

public sealed class GrowthTargetConfiguration : IEntityTypeConfiguration<GrowthTarget>
{
    public void Configure(EntityTypeBuilder<GrowthTarget> e)
    {
        e.ToTable("MarketingGrowthTarget");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        foreach (var p in new[] { nameof(GrowthTarget.LeadToMqlPercent), nameof(GrowthTarget.MqlToDemoPercent),
                     nameof(GrowthTarget.DemoToTrialPercent), nameof(GrowthTarget.TrialToPaidPercent),
                     nameof(GrowthTarget.MonthlyChurnPercent) })
            e.Property(p).HasPrecision(6, 2);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed record GrowthTargetRequest(int? TargetCustomers, DateOnly? TargetDate, decimal? LeadToMqlPercent,
    decimal? MqlToDemoPercent, decimal? DemoToTrialPercent, decimal? TrialToPaidPercent, decimal? MonthlyChurnPercent);

/// <param name="Source">"edited" (someone set it), "observed" (from the data) or "estimate" (not enough data yet).</param>
public sealed record GrowthRate(string Key, string Label, decimal Percent, decimal? Observed, int? Sample, string Source,
    string Note);

/// <summary>What's needed each month to reach the target, at the planning rates. Estimates, not counts.</summary>
public sealed record GrowthNeed(decimal Leads, decimal Mqls, decimal Demos, decimal Trials, decimal Customers);

/// <summary>One calendar month of actual counts. <see cref="Partial"/> marks the month in progress.</summary>
public sealed record GrowthMonth(string Month, string Label, bool Partial, int Leads, int Mqls, int Demos, int Trials,
    int NewCustomers, int Cancelled, int ActiveAtEnd);

public sealed record GrowthProjectionPoint(string Month, string Label, decimal Required, decimal AtPace);

public sealed record GrowthAlert(string Level, string Stage, string Message);

public sealed record GrowthTargetDto(
    int TargetCustomers, DateOnly TargetDate, int ActiveCustomers, int MonthsLeft, bool Saved, string? UpdatedBy,
    DateTime? UpdatedUtc, IReadOnlyList<GrowthRate> Rates, GrowthNeed PerMonth, decimal NewCustomersPerMonthAtPace,
    decimal NewTrialsPerMonthAtPace, decimal ProjectedAtTargetDate, string? ForecastMonth, string Status,
    IReadOnlyList<GrowthAlert> Alerts, IReadOnlyList<GrowthMonth> Months, IReadOnlyList<GrowthProjectionPoint> Projection,
    IReadOnlyList<string> Notes);

/// <summary>
/// The growth target model (plain arithmetic, shown on the page):
/// <code>
/// customers next month = customers x (1 - churn) + new customers
/// new customers needed a month (P), over m months from N0 to target T, with q = 1 - churn:
///     P = (T - N0 x q^m) x churn / (1 - q^m)        (P = (T - N0) / m when churn is 0)
/// trials = P / trial-to-paid, demos = trials / demo-to-trial, MQLs = demos / MQL-to-demo, leads = MQLs / lead-to-MQL
/// </code>
/// "At pace" uses today's new trials a month x trial-to-paid, with the same churn.
/// </summary>
public static class GrowthTargetRules
{
    public const int DefaultCustomers = 100;
    public static readonly DateOnly DefaultDate = new(2027, 12, 31);

    /// <summary>Planning estimates used until there's enough data (and nobody has set a rate). Shown as estimates.</summary>
    public const decimal EstimateLeadToMql = 30m, EstimateMqlToDemo = 40m, EstimateDemoToTrial = 50m;

    /// <summary>Fewer than this many in a cohort and the observed rate isn't used.</summary>
    public const int MinSample = 10;

    /// <summary>How far back observed funnel rates look.</summary>
    public const int CohortDays = 180;

    /// <summary>Calendar months from this month to the target month, counting both.</summary>
    public static int MonthsLeft(DateTime now, DateOnly target) =>
        target < DateOnly.FromDateTime(now) ? 0 : (target.Year - now.Year) * 12 + target.Month - now.Month + 1;

    public static decimal RequiredNewPerMonth(int current, int target, int months, decimal churnPercent)
    {
        if (months <= 0) return 0;
        var c = churnPercent / 100m;
        if (c <= 0) return Math.Max(0, (decimal)(target - current) / months);
        var qm = (decimal)Math.Pow((double)(1 - c), months);
        if (qm >= 1) return Math.Max(0, (decimal)(target - current) / months);
        return Math.Max(0, (target - current * qm) * c / (1 - qm));
    }

    public static GrowthNeed Need(decimal customers, decimal leadToMql, decimal mqlToDemo, decimal demoToTrial, decimal trialToPaid)
    {
        static decimal Div(decimal a, decimal pct) => pct <= 0 ? 0 : a / (pct / 100m);
        var trials = Div(customers, trialToPaid);
        var demos = Div(trials, demoToTrial);
        var mqls = Div(demos, mqlToDemo);
        var leads = Div(mqls, leadToMql);
        return new GrowthNeed(R(leads), R(mqls), R(demos), R(trials), R(customers));
    }

    /// <summary>Customers after each month at a steady rate of new customers.</summary>
    public static decimal After(decimal current, int months, decimal newPerMonth, decimal churnPercent)
    {
        var n = current;
        for (var i = 0; i < months; i++) n = n * (1 - churnPercent / 100m) + newPerMonth;
        return n;
    }

    /// <summary>The first month (1 = this month) the steady rate reaches the target, within 10 years; null if never.</summary>
    public static int? MonthReached(decimal current, int target, decimal newPerMonth, decimal churnPercent)
    {
        if (current >= target) return 0;
        var n = current;
        for (var m = 1; m <= 120; m++)
        {
            n = n * (1 - churnPercent / 100m) + newPerMonth;
            if (n >= target - 0.0001m) return m;
        }
        return null;
    }

    public static string Key(DateTime monthStart) => monthStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    public static string Label(DateTime monthStart) => monthStart.ToString("MMM yyyy", CultureInfo.InvariantCulture);
    public static DateTime MonthStart(DateTime d) => new(d.Year, d.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    private static decimal R(decimal v) => Math.Round(v, 1, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Pace alerts for the month in progress: each stage's count so far against the share of the month gone. A stage
    /// under 80% of where it should be by now is behind. Early in the month (under 20% gone) only the overall pace is checked.
    /// </summary>
    public static List<GrowthAlert> Alerts(GrowthMonth current, GrowthNeed need, decimal monthShare, decimal projected,
        int target, string? forecastMonth, string targetLabel, int monthsLeft)
    {
        var list = new List<GrowthAlert>();
        if (monthsLeft == 0)
        {
            list.Add(new GrowthAlert("error", "target", "The target date has passed. Set a new target."));
            return list;
        }
        if (projected < target)
            list.Add(new GrowthAlert("error", "overall",
                $"Behind pace: at today's rate you'd have about {Math.Floor(projected):0} customers by {targetLabel}, " +
                $"{target - Math.Floor(projected):0} short of {target}." +
                (forecastMonth is null ? " At this rate the target isn't reached within 10 years." : $" You'd reach {target} around {forecastMonth}.")));
        if (monthShare < 0.2m) return list;
        void Stage(string stage, string label, int actual, decimal needed)
        {
            var dueByNow = needed * monthShare;
            if (needed <= 0 || actual >= dueByNow * 0.8m) return;
            list.Add(new GrowthAlert("warning", stage,
                $"{label}: {actual} so far this month; about {Math.Ceiling(dueByNow):0} by now keeps you on track ({Math.Ceiling(needed):0} for the month)."));
        }
        Stage("leads", "Leads", current.Leads, need.Leads);
        Stage("mqls", "Marketing-qualified leads", current.Mqls, need.Mqls);
        Stage("demos", "Demos booked", current.Demos, need.Demos);
        Stage("trials", "Trials started", current.Trials, need.Trials);
        Stage("customers", "New customers", current.NewCustomers, need.Customers);
        return list;
    }
}

/// <summary>Reads the target, the funnel and billing, and works out what's needed, the pace and the alerts.</summary>
public sealed class GrowthTargetService(BackOfficeDbContext db)
{
    public const int HistoryMonths = 6;

    public static readonly string[] Notes =
    [
        "Required numbers are estimates from the rates shown: change a rate to try another plan.",
        "Rates marked “estimate” are planning figures until there are at least 10 leads in the last 180 days to measure.",
        "Active customers are paying accounts (active or past due) in Billing.",
        "New customers count trials that became paying from when this was first recorded; demos count status changes to “Demo booked”.",
        "At pace uses today’s new trials a month and trial conversion from the MRR forecast.",
    ];

    public async Task<GrowthTargetDto> BuildAsync(DateTime now, CancellationToken ct)
    {
        var saved = await db.Set<GrowthTarget>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        var target = saved ?? new GrowthTarget();
        var forecast = await new ForecastService(db).BuildAsync(now, ct);
        decimal Forecast(string key) => forecast.Assumptions.First(a => a.Key == key).Value;
        string ForecastSource(string key) => forecast.Assumptions.First(a => a.Key == key).Source;

        // Observed funnel rates over the last 180 days.
        var since = now.AddDays(-GrowthTargetRules.CohortDays);
        var leads = await db.Set<Lead>().AsNoTracking()
            .Where(l => l.CreatedUtc >= since || (l.MqlUtc != null && l.MqlUtc >= since))
            .Select(l => new { l.Id, l.CreatedUtc, l.MqlUtc, l.Status, l.LinkedAccountId })
            .ToListAsync(ct);
        var demoLeadIds = (await db.Set<LeadEvent>().AsNoTracking()
                .Where(e => e.Kind == LeadEventKinds.Status && (e.Code == LeadStatuses.DemoBooked || e.Code == LeadStatuses.DemoCompleted))
                .Select(e => e.LeadId).Distinct().ToListAsync(ct))
            .ToHashSet();
        bool ReachedDemo(string status, Guid id) => PipelineRules.DemoOrLater.Contains(status) || demoLeadIds.Contains(id);
        static bool ReachedTrial(string status, Guid? account) => PipelineRules.TrialOrLater.Contains(status) || account is not null;

        var created = leads.Where(l => l.CreatedUtc >= since).ToList();
        var mqls = leads.Where(l => l.MqlUtc >= since).ToList();
        var demos = mqls.Where(l => ReachedDemo(l.Status, l.Id)).ToList();
        decimal? Rate(int hit, int of) => of < GrowthTargetRules.MinSample ? null : Math.Round(hit * 100m / of, 1);

        GrowthRate Pick(string key, string label, decimal? edited, decimal? observed, int sample, decimal estimate, string note) =>
            new(key, label, edited ?? observed ?? estimate, observed, sample,
                edited is not null ? "edited" : observed is not null ? "observed" : "estimate", note);

        var rates = new List<GrowthRate>
        {
            Pick("leadToMqlPercent", "Lead to marketing-qualified (%)", target.LeadToMqlPercent,
                Rate(created.Count(l => l.MqlUtc != null), created.Count), created.Count, GrowthTargetRules.EstimateLeadToMql,
                "Observed: leads created in the last 180 days that reached the MQL score."),
            Pick("mqlToDemoPercent", "Marketing-qualified to demo (%)", target.MqlToDemoPercent,
                Rate(demos.Count, mqls.Count), mqls.Count, GrowthTargetRules.EstimateMqlToDemo,
                "Observed: MQLs in the last 180 days that booked a demo."),
            Pick("demoToTrialPercent", "Demo to trial (%)", target.DemoToTrialPercent,
                Rate(demos.Count(l => ReachedTrial(l.Status, l.LinkedAccountId)), demos.Count), demos.Count,
                GrowthTargetRules.EstimateDemoToTrial, "Observed: of those demos, the leads that started a trial or signed up."),
            new("trialToPaidPercent", "Trial to paying (%)", target.TrialToPaidPercent ?? Forecast("trialConversionPercent"),
                null, null, target.TrialToPaidPercent is not null ? "edited" : ForecastSource("trialConversionPercent") switch
                {
                    "default" => "estimate",
                    var s => s,
                }, "From the MRR forecast (Ask & insights) unless set here."),
            new("monthlyChurnPercent", "Churn per month (%)", target.MonthlyChurnPercent ?? Forecast("monthlyChurnPercent"),
                null, null, target.MonthlyChurnPercent is not null ? "edited" : ForecastSource("monthlyChurnPercent") switch
                {
                    "default" => "estimate",
                    var s => s,
                }, "From the MRR forecast unless set here."),
        };
        decimal R(string key) => rates.First(r => r.Key == key).Percent;

        // Billing.
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Select(a => new { a.Status, a.CreatedUtc, a.TrialStartedUtc, a.FirstPaidUtc, a.CancelledUtc })
            .ToListAsync(ct);
        var active = accounts.Count(a => a.Status is BillingStatuses.Active or BillingStatuses.PastDue);

        var monthsLeft = GrowthTargetRules.MonthsLeft(now, target.TargetDate);
        var churn = R("monthlyChurnPercent");
        var requiredPerMonth = GrowthTargetRules.RequiredNewPerMonth(active, target.TargetCustomers, monthsLeft, churn);
        var need = GrowthTargetRules.Need(requiredPerMonth, R("leadToMqlPercent"), R("mqlToDemoPercent"),
            R("demoToTrialPercent"), R("trialToPaidPercent"));

        var trialsAtPace = Forecast("newTrialsPerMonth");
        var paceNew = Math.Round(trialsAtPace * R("trialToPaidPercent") / 100m, 2);
        var projected = Math.Round(GrowthTargetRules.After(active, monthsLeft, paceNew, churn), 1);
        var thisMonth = GrowthTargetRules.MonthStart(now);
        var reached = GrowthTargetRules.MonthReached(active, target.TargetCustomers, paceNew, churn);
        string? forecastMonth = reached is null ? null
            : GrowthTargetRules.Label(thisMonth.AddMonths(Math.Max(0, reached.Value - 1)));

        // Actual counts for the last six months and this one.
        var from = thisMonth.AddMonths(-HistoryMonths);
        var monthLeads = await db.Set<Lead>().AsNoTracking().Where(l => l.CreatedUtc >= from).Select(l => l.CreatedUtc).ToListAsync(ct);
        var monthMqls = await db.Set<Lead>().AsNoTracking().Where(l => l.MqlUtc >= from).Select(l => l.MqlUtc!.Value).ToListAsync(ct);
        // A lead's demo counts once, in the month it was first booked (or completed, if never booked here).
        var monthDemos = (await db.Set<LeadEvent>().AsNoTracking()
                .Where(e => e.Kind == LeadEventKinds.Status && (e.Code == LeadStatuses.DemoBooked || e.Code == LeadStatuses.DemoCompleted))
                .Select(e => new { e.LeadId, e.OccurredUtc }).ToListAsync(ct))
            .GroupBy(e => e.LeadId).Select(g => g.Min(e => e.OccurredUtc)).Where(d => d >= from).ToList();
        var months = new List<GrowthMonth>();
        for (var m = from; m <= thisMonth; m = m.AddMonths(1))
        {
            var end = m.AddMonths(1);
            bool In(DateTime? d) => d >= m && d < end;
            var activeAtEnd = m == thisMonth ? active : accounts.Count(a =>
                (a.FirstPaidUtc < end || (a.FirstPaidUtc is null && a.Status is BillingStatuses.Active or BillingStatuses.PastDue
                    or BillingStatuses.Cancelled && a.CreatedUtc < end)) &&
                !(a.Status == BillingStatuses.Cancelled && a.CancelledUtc < end));
            months.Add(new GrowthMonth(GrowthTargetRules.Key(m), GrowthTargetRules.Label(m), m == thisMonth,
                monthLeads.Count(d => In(d)), monthMqls.Count(d => In(d)), monthDemos.Count(d => In(d)),
                accounts.Count(a => In(a.TrialStartedUtc)), accounts.Count(a => In(a.FirstPaidUtc)),
                accounts.Count(a => a.Status == BillingStatuses.Cancelled && In(a.CancelledUtc)), activeAtEnd));
        }

        // Required path against the path at today's pace, month by month to the target date.
        var projection = new List<GrowthProjectionPoint>();
        decimal req = active, pace = active;
        for (var i = 0; i < monthsLeft; i++)
        {
            req = req * (1 - churn / 100m) + requiredPerMonth;
            pace = pace * (1 - churn / 100m) + paceNew;
            var m = thisMonth.AddMonths(i);
            projection.Add(new GrowthProjectionPoint(GrowthTargetRules.Key(m), GrowthTargetRules.Label(m), Math.Round(req, 1), Math.Round(pace, 1)));
        }

        var daysInMonth = DateTime.DaysInMonth(now.Year, now.Month);
        var share = Math.Round((decimal)(now - thisMonth).TotalDays / daysInMonth, 3);
        var targetLabel = target.TargetDate.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
        var alerts = GrowthTargetRules.Alerts(months[^1], need, share, projected, target.TargetCustomers, forecastMonth,
            targetLabel, monthsLeft);
        var status = monthsLeft == 0 ? "passed" : active >= target.TargetCustomers ? "reached"
            : projected >= target.TargetCustomers ? "on-track" : "behind";

        return new GrowthTargetDto(target.TargetCustomers, target.TargetDate, active, monthsLeft, saved is not null,
            target.UpdatedBy, target.UpdatedUtc, rates, need, paceNew, Math.Round(trialsAtPace, 1), projected, forecastMonth,
            status, alerts, months, projection, Notes);
    }

    /// <summary>Checks and saves the target. Returns the problems, empty when saved.</summary>
    public async Task<Dictionary<string, string[]>> SaveAsync(GrowthTargetRequest r, string staffName, DateTime now,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var customers = r.TargetCustomers ?? GrowthTargetRules.DefaultCustomers;
        if (customers is < 1 or > 1_000_000) errors["targetCustomers"] = ["Between 1 and 1,000,000."];
        var date = r.TargetDate ?? GrowthTargetRules.DefaultDate;
        if (date <= DateOnly.FromDateTime(now)) errors["targetDate"] = ["Choose a date in the future."];
        else if (date > DateOnly.FromDateTime(now).AddYears(10)) errors["targetDate"] = ["Within the next 10 years."];
        void Pct(string key, decimal? v, decimal min)
        {
            if (v is not null && (v < min || v > 100)) errors[key] = [min == 0 ? "Between 0 and 100." : $"Between {min} and 100."];
        }
        Pct("leadToMqlPercent", r.LeadToMqlPercent, 0.1m);
        Pct("mqlToDemoPercent", r.MqlToDemoPercent, 0.1m);
        Pct("demoToTrialPercent", r.DemoToTrialPercent, 0.1m);
        Pct("trialToPaidPercent", r.TrialToPaidPercent, 0.1m);
        Pct("monthlyChurnPercent", r.MonthlyChurnPercent, 0);
        if (errors.Count > 0) return errors;

        var row = await db.Set<GrowthTarget>().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (row is null) db.Set<GrowthTarget>().Add(row = new GrowthTarget());
        row.TargetCustomers = customers;
        row.TargetDate = date;
        row.LeadToMqlPercent = r.LeadToMqlPercent;
        row.MqlToDemoPercent = r.MqlToDemoPercent;
        row.DemoToTrialPercent = r.DemoToTrialPercent;
        row.TrialToPaidPercent = r.TrialToPaidPercent;
        row.MonthlyChurnPercent = r.MonthlyChurnPercent;
        row.UpdatedBy = staffName.Length <= 200 ? staffName : staffName[..200];
        row.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return errors;
    }
}

public static partial class MarketingEndpoints
{
    public const string TargetAuditAction = "marketing.target";

    private static void MapTargetEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/target", GetTarget);
        manage.MapPut("/target", UpdateTarget);
    }

    private static async Task<IResult> GetTarget(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await new GrowthTargetService(db).BuildAsync(Now(clock), ct));

    private static async Task<IResult> UpdateTarget(GrowthTargetRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the target.");
        var service = new GrowthTargetService(db);
        var errors = await service.SaveAsync(request, StaffName(user), Now(clock), ct);
        if (errors.Count > 0) return Results.ValidationProblem(errors, title: "Check the target.");
        await audit.WriteStaffAsync(user, TargetAuditAction, null, AuditStatus.Success,
            $"growth target: {request.TargetCustomers ?? GrowthTargetRules.DefaultCustomers} customers by " +
            $"{(request.TargetDate ?? GrowthTargetRules.DefaultDate):yyyy-MM-dd}");
        return Results.Ok(await service.BuildAsync(Now(clock), ct));
    }
}
