using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>The stages of the marketing funnel, as counted on the dashboard.</summary>
public static class FunnelStages
{
    public const string Leads = "leads";
    public const string Mqls = "mqls";
    public const string Demos = "demos";
    public const string Trials = "trials";
    public const string Customers = "customers";
    public static readonly string[] All = [Leads, Mqls, Demos, Trials, Customers];
}

/// <param name="Count">How many in the period.</param>
/// <param name="Previous">How many in the period of the same length just before.</param>
/// <param name="FromPrevious">This stage as a % of the stage before it, in the same period (null for the first).</param>
public sealed record FunnelStage(string Key, string Label, int Count, int Previous, decimal? FromPrevious);

public sealed record ChannelRow(string Key, string Label, int Leads, int Qualified, int Trials, int Customers, long MrrCents);

public sealed record DashboardProgress(int ActiveCustomers, int TargetCustomers, DateOnly TargetDate, int MonthsLeft,
    decimal NeededPerMonth, decimal AtPacePerMonth, decimal ProjectedAtTargetDate, string? ForecastMonth, string Status,
    int NewThisMonth);

public sealed record DashboardMoney(decimal AdSpend, decimal PreviousAdSpend, decimal? CostPerLead, decimal? PreviousCostPerLead,
    decimal? CostPerCustomer, decimal? PreviousCostPerCustomer, int MarketingSourcedCustomers, long MarketingSourcedMrrCents,
    long NewMrrCents);

public sealed record MarketingDashboardDto(DateOnly From, DateOnly To, DateOnly PreviousFrom, DateOnly PreviousTo,
    DashboardProgress Progress, IReadOnlyList<FunnelStage> Funnel, DashboardMoney Money, IReadOnlyList<ChannelRow> Channels,
    IReadOnlyList<string> Notes);

/// <summary>A lead or a Kavanii account behind a dashboard number.</summary>
/// <param name="Kind">lead or account.</param>
public sealed record DrillRow(string Kind, Guid Id, string Name, string Status, string? Channel, string? ChannelLabel,
    DateTime When, long? MrrCents, Guid? LeadId);

public static class DashboardRules
{
    /// <summary>The same-length period just before [from, to].</summary>
    public static (DateOnly From, DateOnly To) PreviousPeriod(DateOnly from, DateOnly to)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        return (from.AddDays(-days), from.AddDays(-1));
    }

    public static decimal? Percent(int part, int whole) => whole <= 0 ? null : Math.Round(part * 100m / whole, 1);

    public static decimal? Per(decimal spend, int count) => spend <= 0 || count <= 0 ? null : Math.Round(spend / count, 2);

    public static string StageLabel(string stage) => stage switch
    {
        FunnelStages.Leads => "New leads",
        FunnelStages.Mqls => "Marketing-qualified",
        FunnelStages.Demos => "Demos",
        FunnelStages.Trials => "Trials started",
        FunnelStages.Customers => "New customers",
        _ => stage,
    };
}

/// <summary>
/// The executive marketing dashboard. Each stage counts what happened in the period (the same definitions as the growth
/// target's months): leads created, leads reaching MQL, a lead's first demo, trials started and trials becoming paying.
/// </summary>
public sealed class MarketingDashboardService(BackOfficeDbContext db)
{
    public static readonly string[] Notes =
    [
        "Each stage counts what happened in the period, so a stage can be bigger than the one before it.",
        "Cost per customer is blended: all ad spend in the period over all new customers.",
        "Marketing-sourced customers are new customers linked to a lead in the Back Office; their MRR is what they pay now.",
    ];

    private sealed record Data(
        List<LeadRow> Leads, Dictionary<Guid, DateTime> FirstDemo, List<BillingAccount> Accounts, Dictionary<string, Plan> Plans,
        Dictionary<Guid, LeadRow> LeadByAccount);

    private sealed record LeadRow(Guid Id, string PracticeName, string Status, string? Stage, string? Channel, DateTime CreatedUtc,
        DateTime? MqlUtc, Guid? LinkedAccountId);

    private async Task<Data> LoadAsync(CancellationToken ct)
    {
        var leads = await db.Set<Lead>().AsNoTracking()
            .Select(l => new LeadRow(l.Id, l.PracticeName, l.Status, l.Stage, l.Channel, l.CreatedUtc, l.MqlUtc, l.LinkedAccountId))
            .ToListAsync(ct);
        var firstDemo = (await db.Set<LeadEvent>().AsNoTracking()
                .Where(e => e.Kind == LeadEventKinds.Status && (e.Code == LeadStatuses.DemoBooked || e.Code == LeadStatuses.DemoCompleted))
                .Select(e => new { e.LeadId, e.OccurredUtc }).ToListAsync(ct))
            .GroupBy(e => e.LeadId).ToDictionary(g => g.Key, g => g.Min(e => e.OccurredUtc));
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var byAccount = leads.Where(l => l.LinkedAccountId != null).GroupBy(l => l.LinkedAccountId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderBy(l => l.CreatedUtc).First());
        return new Data(leads, firstDemo, accounts, plans, byAccount);
    }

    private static long Mrr(Data d, BillingAccount a, DateTime now) =>
        a.Status is BillingStatuses.Active or BillingStatuses.PastDue
            ? BillingMath.RoundCents(BillingMath.MrrCents(a, a.PlanCode is { } c && d.Plans.TryGetValue(c, out var p) ? p : null, now))
            : 0;

    private static string ChannelOf(LeadRow? l) => l?.Channel is { Length: > 0 } c ? c : AttributionRules.Unattributed;

    private static (DateTime Start, DateTime End) Utc(DateOnly from, DateOnly to) =>
        (from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), to.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    /// <summary>The leads or accounts at a stage in the window, optionally for one channel.</summary>
    private static IEnumerable<DrillRow> Stage(Data d, string stage, DateTime start, DateTime end, string? channel, DateTime now)
    {
        bool In(DateTime? x) => x >= start && x < end;
        bool Channel(LeadRow? l) => channel is null || ChannelOf(l) == channel;
        DrillRow LeadDrill(LeadRow l, DateTime when) => new("lead", l.Id, l.PracticeName, l.Status, ChannelOf(l),
            MarketingEndpoints.ChannelLabel(ChannelOf(l)), when, null, l.Id);
        DrillRow AccountDrill(BillingAccount a, DateTime when)
        {
            var l = d.LeadByAccount.GetValueOrDefault(a.Id);
            return new("account", a.Id, a.PracticeName, a.Status, l is null ? null : ChannelOf(l),
                l is null ? null : MarketingEndpoints.ChannelLabel(ChannelOf(l)), when, Mrr(d, a, now), l?.Id);
        }
        return stage switch
        {
            FunnelStages.Leads => d.Leads.Where(l => In(l.CreatedUtc) && Channel(l)).Select(l => LeadDrill(l, l.CreatedUtc)),
            FunnelStages.Mqls => d.Leads.Where(l => In(l.MqlUtc) && Channel(l)).Select(l => LeadDrill(l, l.MqlUtc!.Value)),
            FunnelStages.Demos => d.Leads.Where(l => d.FirstDemo.TryGetValue(l.Id, out var x) && In(x) && Channel(l))
                .Select(l => LeadDrill(l, d.FirstDemo[l.Id])),
            FunnelStages.Trials => d.Accounts.Where(a => In(a.TrialStartedUtc) && Channel(d.LeadByAccount.GetValueOrDefault(a.Id)))
                .Select(a => AccountDrill(a, a.TrialStartedUtc!.Value)),
            FunnelStages.Customers => d.Accounts.Where(a => In(a.FirstPaidUtc) && Channel(d.LeadByAccount.GetValueOrDefault(a.Id)))
                .Select(a => AccountDrill(a, a.FirstPaidUtc!.Value)),
            _ => [],
        };
    }

    public async Task<MarketingDashboardDto> BuildAsync(DateOnly from, DateOnly to, DateTime now, CancellationToken ct)
    {
        var d = await LoadAsync(ct);
        var (prevFrom, prevTo) = DashboardRules.PreviousPeriod(from, to);
        var (start, end) = Utc(from, to);
        var (prevStart, prevEnd) = Utc(prevFrom, prevTo);

        var funnel = new List<FunnelStage>();
        int? before = null;
        var counts = new Dictionary<string, int>();
        foreach (var s in FunnelStages.All)
        {
            var count = Stage(d, s, start, end, null, now).Count();
            var previous = Stage(d, s, prevStart, prevEnd, null, now).Count();
            counts[s] = count;
            funnel.Add(new FunnelStage(s, DashboardRules.StageLabel(s), count, previous,
                before is { } b ? DashboardRules.Percent(count, b) : null));
            before = count;
        }
        var prevLeads = funnel[0].Previous;
        var prevCustomers = funnel[^1].Previous;

        var spend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= prevFrom && s.Date <= to)
            .Select(s => new { s.Date, s.Spend }).ToListAsync(ct);
        var adSpend = spend.Where(s => s.Date >= from).Sum(s => s.Spend);
        var prevSpend = spend.Where(s => s.Date <= prevTo).Sum(s => s.Spend);

        var newCustomers = d.Accounts.Where(a => a.FirstPaidUtc >= start && a.FirstPaidUtc < end).ToList();
        var sourced = newCustomers.Where(a => d.LeadByAccount.ContainsKey(a.Id)).ToList();
        var money = new DashboardMoney(adSpend, prevSpend,
            DashboardRules.Per(adSpend, counts[FunnelStages.Leads]), DashboardRules.Per(prevSpend, prevLeads),
            DashboardRules.Per(adSpend, counts[FunnelStages.Customers]), DashboardRules.Per(prevSpend, prevCustomers),
            sourced.Count, sourced.Sum(a => Mrr(d, a, now)), newCustomers.Sum(a => Mrr(d, a, now)));

        // By channel: leads created in the period, how far they've got, and new customers in the period.
        var periodLeads = d.Leads.Where(l => l.CreatedUtc >= start && l.CreatedUtc < end).ToList();
        var keys = periodLeads.Select(ChannelOf).Concat(newCustomers.Select(a => ChannelOf(d.LeadByAccount.GetValueOrDefault(a.Id))))
            .Distinct();
        var channels = keys.Select(k =>
            {
                var ls = periodLeads.Where(l => ChannelOf(l) == k).ToList();
                var cs = newCustomers.Where(a => ChannelOf(d.LeadByAccount.GetValueOrDefault(a.Id)) == k).ToList();
                return new ChannelRow(k, MarketingEndpoints.ChannelLabel(k), ls.Count,
                    ls.Count(l => ResultsRules.IsQualified(l.Stage, l.Status, l.LinkedAccountId)),
                    ls.Count(l => l.LinkedAccountId != null), cs.Count, cs.Sum(a => Mrr(d, a, now)));
            })
            .OrderBy(r => r.Key == AttributionRules.Unattributed).ThenByDescending(r => r.Customers).ThenByDescending(r => r.Leads)
            .ToList();

        var target = await new GrowthTargetService(db).BuildAsync(now, ct);
        var progress = new DashboardProgress(target.ActiveCustomers, target.TargetCustomers, target.TargetDate, target.MonthsLeft,
            target.PerMonth.Customers, target.NewCustomersPerMonthAtPace, target.ProjectedAtTargetDate, target.ForecastMonth,
            target.Status, target.Months[^1].NewCustomers);

        return new MarketingDashboardDto(from, to, prevFrom, prevTo, progress, funnel, money, channels, Notes);
    }

    public async Task<IReadOnlyList<DrillRow>> DrillAsync(string stage, DateOnly from, DateOnly to, string? channel, DateTime now,
        int max, CancellationToken ct)
    {
        var d = await LoadAsync(ct);
        var (start, end) = Utc(from, to);
        return Stage(d, stage, start, end, channel, now).OrderByDescending(r => r.When).Take(max).ToList();
    }
}

public static partial class MarketingEndpoints
{
    public const int DrillMax = 500;

    private static void MapDashboardEndpoints(RouteGroupBuilder view)
    {
        view.MapGet("/dashboard", GetDashboard);
        view.MapGet("/dashboard/drill", Drill);
    }

    private static async Task<IResult> GetDashboard(DateOnly? from, DateOnly? to, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var (start, end) = Period(from, to, clock);
        return Results.Ok(await new MarketingDashboardService(db).BuildAsync(start, end, Now(clock), ct));
    }

    private static async Task<IResult> Drill(string? stage, string? channel, DateOnly? from, DateOnly? to, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (stage is null || !FunnelStages.All.Contains(stage)) return Bad("Choose a stage: " + string.Join(", ", FunnelStages.All) + ".");
        var (start, end) = Period(from, to, clock);
        var rows = await new MarketingDashboardService(db).DrillAsync(stage, start, end, Clean(channel, 20), Now(clock), DrillMax + 1, ct);
        return Results.Ok(new
        {
            stage, label = DashboardRules.StageLabel(stage), channel = Clean(channel, 20), from = start, to = end,
            items = rows.Take(DrillMax), more = rows.Count > DrillMax,
        });
    }
}
