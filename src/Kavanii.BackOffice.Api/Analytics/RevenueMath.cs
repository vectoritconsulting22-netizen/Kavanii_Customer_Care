using System.Globalization;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>Revenue months are Sydney calendar months. <c>Month</c> values are the first day (kind UTC) used as a label.</summary>
public static class RevenueMonths
{
    public static readonly TimeZoneInfo Zone = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    public static DateTime Of(DateTime utc)
    {
        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);
        return new DateTime(local.Year, local.Month, 1, 0, 0, 0, DateTimeKind.Utc);
    }

    /// <summary>The instant the month starts (Sydney midnight on the 1st), in UTC.</summary>
    public static DateTime StartUtc(DateTime month) =>
        TimeZoneInfo.ConvertTimeToUtc(new DateTime(month.Year, month.Month, 1, 0, 0, 0, DateTimeKind.Unspecified), Zone);

    /// <summary>The last instant of the month, in UTC.</summary>
    public static DateTime EndUtc(DateTime month) => StartUtc(month.AddMonths(1)).AddTicks(-1);

    public static string Label(DateTime month) => month.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public static string Name(DateTime month) => month.ToString("MMM yyyy", CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out DateTime month)
    {
        month = default;
        if (string.IsNullOrWhiteSpace(text) ||
            !DateTime.TryParseExact(text.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
            return false;
        month = new DateTime(m.Year, m.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        return true;
    }

    public static IEnumerable<DateTime> Range(DateTime from, DateTime to)
    {
        for (var m = from; m <= to; m = m.AddMonths(1)) yield return m;
    }

    public static int Count(DateTime from, DateTime to) => (to.Year - from.Year) * 12 + to.Month - from.Month + 1;
}

/// <summary>One month's totals (from <see cref="MrrMonth"/>), plus refunds from the refund sources.</summary>
public sealed record MonthFigures(string Month, string Name, long OpeningMrrCents, long NewMrrCents,
    long ExpansionMrrCents, long ContractionMrrCents, long ChurnedMrrCents, long ReactivationMrrCents,
    long ClosingMrrCents, long NetNewMrrCents, int CustomersStart, int CustomersEnd, int NewCustomers,
    int ChurnedCustomers, int ReactivatedCustomers, long RefundsCents, bool Provisional);

/// <summary>The headline numbers for a run of months. Percentages are null when there's nothing to divide by.</summary>
public sealed record PeriodMetrics(string From, string To, int Months, long OpeningMrrCents, long ClosingMrrCents,
    long NewMrrCents, long ExpansionMrrCents, long ContractionMrrCents, long ChurnedMrrCents, long ReactivationMrrCents,
    long NetNewMrrCents, decimal? MrrGrowthPercent, long ArrCents, decimal? NrrPercent, decimal? GrrPercent,
    long? ArpaCents, decimal? CustomerChurnPercent, decimal? RevenueChurnPercent, long? LtvCents,
    decimal GrossMarginPercent, int CustomersStart, int CustomersEnd, int NewCustomers, int ChurnedCustomers,
    int ReactivatedCustomers, long RefundsCents);

/// <summary>Trials that started in one month, and how many became paying customers.</summary>
public sealed record TrialCohort(string Month, string Name, int Started, int Converted, int StillOnTrial,
    int NotConverted, decimal? ConversionPercent, decimal? DecidedConversionPercent, double? MedianDaysToConvert);

/// <summary>
/// The revenue maths, kept free of the database so each rule can be tested on its own. Money is in cents, ex GST.
/// </summary>
public static class RevenueMath
{
    /// <summary>
    /// An account's status and plan at <paramref name="at"/>, from its history (<paramref name="changes"/>, oldest first).
    /// Before the history was kept, the status is worked out from the account's own dates: not yet created, on trial
    /// until it first paid, paying until it was cancelled. Null status = the account didn't exist yet.
    /// </summary>
    public static (string? Status, string? PlanCode) StateAt(BillingAccount a, IReadOnlyList<SubscriptionChange> changes,
        DateTime at)
    {
        SubscriptionChange? lastStatus = null, nextStatus = null, lastPlan = null, nextPlan = null;
        foreach (var c in changes)
        {
            var isStatus = c.Field == SubscriptionChangeFields.Status;
            if (c.ChangedUtc <= at)
            {
                if (isStatus) lastStatus = c;
                else lastPlan = c;
            }
            else
            {
                if (isStatus) nextStatus ??= c;
                else nextPlan ??= c;
            }
        }

        string? status;
        if (lastStatus is not null) status = BillingStatuses.Normalise(lastStatus.NewValue) ?? lastStatus.NewValue;
        else
        {
            if (a.CreatedUtc > at) return (null, null);
            // The creation row (no old value) after this instant: the account didn't exist yet.
            if (nextStatus is { OldValue: null }) return (null, null);
            var candidate = nextStatus is not null
                ? BillingStatuses.Normalise(nextStatus.OldValue) ?? nextStatus.OldValue!
                : a.Status;
            status = Infer(a, candidate, at);
        }

        var plan = lastPlan is not null ? lastPlan.NewValue : nextPlan is not null ? nextPlan.OldValue : a.PlanCode;
        return (status, plan);
    }

    /// <summary>Corrects a status taken from later on, using the account's dates, for a time before the history began.</summary>
    internal static string Infer(BillingAccount a, string candidate, DateTime at)
    {
        if (candidate is BillingStatuses.Cancelled or BillingStatuses.Suspended && a.CancelledUtc is { } cancelled &&
            at < cancelled)
            candidate = BillingStatuses.Active;
        if (BillingStatuses.IsPaying(candidate) && a.FirstPaidUtc is { } paid && at < paid)
            candidate = BillingStatuses.Trial;
        return candidate;
    }

    /// <summary>MRR (cents, ex GST) for an account in a given status and plan at a time: 0 unless paying.</summary>
    public static long MrrAt(BillingAccount a, string? status, string? planCode, IReadOnlyDictionary<string, Plan> plans,
        DateTime at)
    {
        if (status is null || planCode is null || !plans.TryGetValue(planCode, out var plan)) return 0;
        var probe = new BillingAccount
        {
            Status = status, PlanCode = planCode, Interval = a.Interval, LegacyAmountOffCents = a.LegacyAmountOffCents,
            LegacyPercentOff = a.LegacyPercentOff, LegacyPriceUntilUtc = a.LegacyPriceUntilUtc,
        };
        return BillingMath.RoundCents(BillingMath.MrrCents(probe, plan, at));
    }

    /// <summary>How MRR moved between two month ends. A comeback after paying before is a reactivation, not new.</summary>
    public static string Classify(long previous, long current, bool paidBefore) => (previous, current) switch
    {
        (0, 0) => MrrMovements.None,
        (0, _) => paidBefore ? MrrMovements.Reactivation : MrrMovements.New,
        (_, 0) => MrrMovements.Churned,
        _ when current > previous => MrrMovements.Expansion,
        _ when current < previous => MrrMovements.Contraction,
        _ => MrrMovements.None,
    };

    /// <summary>Totals for one month from its account rows.</summary>
    public static MrrMonth Totals(DateTime month, IEnumerable<MrrSnapshot> rows)
    {
        var t = new MrrMonth { Month = month };
        foreach (var r in rows)
        {
            t.OpeningMrrCents += r.PreviousMrrCents;
            t.ClosingMrrCents += r.MrrCents;
            if (r.PreviousMrrCents > 0) t.CustomersStart++;
            if (r.MrrCents > 0) t.CustomersEnd++;
            switch (r.Movement)
            {
                case MrrMovements.New: t.NewMrrCents += r.MovementCents; t.NewCustomers++; break;
                case MrrMovements.Reactivation: t.ReactivationMrrCents += r.MovementCents; t.ReactivatedCustomers++; break;
                case MrrMovements.Expansion: t.ExpansionMrrCents += r.MovementCents; break;
                case MrrMovements.Contraction: t.ContractionMrrCents -= r.MovementCents; break;
                case MrrMovements.Churned: t.ChurnedMrrCents -= r.MovementCents; t.ChurnedCustomers++; break;
            }
        }
        return t;
    }

    public static decimal? Percent(decimal part, decimal whole) =>
        whole == 0 ? null : Math.Round(part * 100m / whole, 1, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The headline numbers for <paramref name="months"/> (in order). <paramref name="startRows"/> are the first month's
    /// account rows and <paramref name="endRows"/> the last month's, for the retention rates (NRR, GRR), which follow
    /// only the customers paying when the period began.
    /// </summary>
    public static PeriodMetrics Period(IReadOnlyList<MonthFigures> months, IReadOnlyCollection<MrrSnapshot> startRows,
        IReadOnlyCollection<MrrSnapshot> endRows, decimal grossMarginPercent)
    {
        if (months.Count == 0)
            return new PeriodMetrics("", "", 0, 0, 0, 0, 0, 0, 0, 0, 0, null, 0, null, null, null, null, null, null,
                grossMarginPercent, 0, 0, 0, 0, 0, 0);

        var first = months[0];
        var last = months[^1];
        long Sum(Func<MonthFigures, long> f) => months.Sum(f);
        int Count(Func<MonthFigures, int> f) => months.Sum(f);

        // NRR and GRR: the customers paying at the start, where their MRR is at the end.
        var starting = startRows.Where(r => r.PreviousMrrCents > 0).ToDictionary(r => r.AccountId, r => r.PreviousMrrCents);
        var endByAccount = endRows.ToDictionary(r => r.AccountId, r => r.MrrCents);
        long startMrr = starting.Values.Sum(), retained = 0, retainedCapped = 0;
        foreach (var (account, start) in starting)
        {
            var end = endByAccount.GetValueOrDefault(account);
            retained += end;
            retainedCapped += Math.Min(start, end);
        }

        // Churn rates are monthly averages: lost in the period over what each month started with.
        var customerMonths = Count(m => m.CustomersStart);
        var churnedCustomers = Count(m => m.ChurnedCustomers);
        var openingMonths = Sum(m => m.OpeningMrrCents);
        var lost = Sum(m => m.ChurnedMrrCents) + Sum(m => m.ContractionMrrCents);
        var customerChurn = customerMonths == 0 ? (decimal?)null : churnedCustomers * 100m / customerMonths;
        var revenueChurn = Percent(lost, openingMonths);

        long? arpa = last.CustomersEnd == 0 ? null : BillingMath.RoundCents((decimal)last.ClosingMrrCents / last.CustomersEnd);
        long? ltv = arpa is { } a && customerChurn is > 0 && grossMarginPercent > 0
            ? BillingMath.RoundCents(a * (grossMarginPercent / 100m) / (customerChurn.Value / 100m))
            : null;

        var net = Sum(m => m.NewMrrCents) + Sum(m => m.ExpansionMrrCents) + Sum(m => m.ReactivationMrrCents) -
                  Sum(m => m.ContractionMrrCents) - Sum(m => m.ChurnedMrrCents);
        return new PeriodMetrics(first.Month, last.Month, months.Count, first.OpeningMrrCents, last.ClosingMrrCents,
            Sum(m => m.NewMrrCents), Sum(m => m.ExpansionMrrCents), Sum(m => m.ContractionMrrCents),
            Sum(m => m.ChurnedMrrCents), Sum(m => m.ReactivationMrrCents), net,
            Percent(last.ClosingMrrCents - first.OpeningMrrCents, first.OpeningMrrCents), last.ClosingMrrCents * 12,
            Percent(retained, startMrr), Percent(retainedCapped, startMrr), arpa,
            customerChurn is { } c ? Math.Round(c, 1, MidpointRounding.AwayFromZero) : null, revenueChurn, ltv,
            grossMarginPercent, first.CustomersStart, last.CustomersEnd, Count(m => m.NewCustomers), churnedCustomers,
            Count(m => m.ReactivatedCustomers), Sum(m => m.RefundsCents));
    }

    /// <summary>Whether an account ever had a trial (dates or status), so it belongs in a trial cohort.</summary>
    public static bool HadTrial(BillingAccount a, IReadOnlyList<SubscriptionChange> changes) =>
        a.TrialStartedUtc is not null || a.TrialEndsUtc is not null || BillingStatuses.IsTrial(a.Status) ||
        a.Status == BillingStatuses.TrialExpired ||
        changes.Any(c => c.Field == SubscriptionChangeFields.Status &&
                         (BillingStatuses.IsTrial(c.NewValue) || BillingStatuses.IsTrial(c.OldValue)));

    /// <summary>Whether an account ever paid: a first-paid date, a paying status now, or a paying status in its history.</summary>
    public static bool EverPaid(BillingAccount a, IReadOnlyList<SubscriptionChange> changes) =>
        a.FirstPaidUtc is not null || BillingStatuses.IsPaying(a.Status) ||
        changes.Any(c => c.Field == SubscriptionChangeFields.Status && BillingStatuses.IsPaying(c.NewValue));

    /// <summary>Trial conversion by the month each trial started, oldest first, for months in the range.</summary>
    public static List<TrialCohort> Cohorts(IEnumerable<(BillingAccount Account, IReadOnlyList<SubscriptionChange> Changes)> accounts,
        DateTime from, DateTime to)
    {
        var groups = new SortedDictionary<DateTime, List<(bool Converted, bool OnTrial, double? Days)>>();
        foreach (var (a, changes) in accounts)
        {
            if (!HadTrial(a, changes)) continue;
            var started = a.TrialStartedUtc ?? a.CreatedUtc;
            var month = RevenueMonths.Of(started);
            if (month < from || month > to) continue;
            var converted = EverPaid(a, changes);
            var onTrial = !converted && BillingStatuses.IsTrial(a.Status);
            var paidAt = a.FirstPaidUtc ?? changes.FirstOrDefault(c =>
                c.Field == SubscriptionChangeFields.Status && BillingStatuses.IsPaying(c.NewValue))?.ChangedUtc;
            double? days = converted && paidAt is { } p && p >= started ? Math.Round((p - started).TotalDays, 1) : null;
            if (!groups.TryGetValue(month, out var list)) groups[month] = list = [];
            list.Add((converted, onTrial, days));
        }

        return groups.Select(g =>
        {
            var started = g.Value.Count;
            var converted = g.Value.Count(x => x.Converted);
            var onTrial = g.Value.Count(x => x.OnTrial);
            var notConverted = started - converted - onTrial;
            var days = g.Value.Where(x => x.Days is not null).Select(x => x.Days!.Value).OrderBy(x => x).ToList();
            double? median = days.Count == 0 ? null
                : days.Count % 2 == 1 ? days[days.Count / 2] : (days[days.Count / 2 - 1] + days[days.Count / 2]) / 2;
            return new TrialCohort(RevenueMonths.Label(g.Key), RevenueMonths.Name(g.Key), started, converted, onTrial,
                notConverted, Percent(converted, started), Percent(converted, converted + notConverted), median);
        }).ToList();
    }
}
