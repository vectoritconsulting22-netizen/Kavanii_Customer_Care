using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

/// <summary>A known change in a forecast month (1 = the next month from today), in cents of MRR.</summary>
public sealed record ForecastEvent(int Month, decimal MrrCents);

/// <summary>Everything the forecast needs. Percentages are 0 to 100.</summary>
public sealed record ForecastInputs(
    decimal CurrentMrrCents,
    decimal MonthlyChurnPercent,
    decimal TrialConversionPercent,
    decimal NewTrialsPerMonth,
    decimal AverageNewMrrCents,
    decimal PriceChangePercent,
    int PriceChangeMonth,
    IReadOnlyList<ForecastEvent> ScheduledCancellations,
    IReadOnlyList<ForecastEvent> LegacyPriceEndings,
    IReadOnlyList<ForecastEvent> TrialsEnding);

public sealed record ForecastMonth(int Month, string Label, long StartMrrCents, long ChurnCents,
    long ScheduledCancellationsCents, long LegacyPriceEndsCents, long TrialConversionsCents,
    long NewTrialConversionsCents, long PriceChangeCents, long EndMrrCents);

/// <summary>
/// A transparent MRR forecast (not machine learning). For each month:
/// <code>
/// end = start
///     - start x churn %                       (customers leaving at the usual rate)
///     - MRR of cancellations scheduled that month
///     + rise from legacy prices ending that month
///     + conversion % x MRR of today's trials ending that month
///     + conversion % x new trials a month x average new MRR   (from month 2: a trial takes about a month)
///     + price change % x (start - churn - cancellations + legacy rises), in the price change month
/// </code>
/// Never below zero. Scheduled cancellations are taken out on top of the churn rate, so the forecast leans cautious.
/// </summary>
public static class ForecastModel
{
    public static IReadOnlyList<ForecastMonth> Project(ForecastInputs input, DateTime now, int months = 12)
    {
        var result = new List<ForecastMonth>();
        var start = input.CurrentMrrCents;
        for (var m = 1; m <= months; m++)
        {
            var churn = start * input.MonthlyChurnPercent / 100m;
            var scheduled = input.ScheduledCancellations.Where(e => e.Month == m).Sum(e => e.MrrCents);
            var legacy = input.LegacyPriceEndings.Where(e => e.Month == m).Sum(e => e.MrrCents);
            var trials = input.TrialsEnding.Where(e => e.Month == m).Sum(e => e.MrrCents) * input.TrialConversionPercent / 100m;
            var fresh = m >= 2
                ? input.NewTrialsPerMonth * input.AverageNewMrrCents * input.TrialConversionPercent / 100m
                : 0m;
            var price = m == input.PriceChangeMonth && input.PriceChangePercent != 0
                ? (start - churn - scheduled + legacy) * input.PriceChangePercent / 100m
                : 0m;
            var end = Math.Max(0m, start - churn - scheduled + legacy + trials + fresh + price);
            result.Add(new ForecastMonth(m, Label(now, m), Round(start), Round(churn), Round(scheduled), Round(legacy),
                Round(trials), Round(fresh), Round(price), Round(end)));
            start = end;
        }
        return result;
    }

    /// <summary>Which forecast month a date falls in: month m covers (now + m-1 months, now + m months]. Past dates are month 1.</summary>
    public static int MonthOf(DateTime when, DateTime now)
    {
        if (when <= now) return 1;
        for (var m = 1; m <= 12; m++)
            if (when <= now.AddMonths(m)) return m;
        return 13; // beyond the forecast
    }

    public static string Label(DateTime now, int month) =>
        now.AddMonths(month).ToString("MMM yyyy", CultureInfo.InvariantCulture);

    private static long Round(decimal cents) => (long)Math.Round(cents, MidpointRounding.AwayFromZero);
}

/// <param name="Source">"edited" (a person set it), "observed" (from the data) or "default" (not enough data yet).</param>
public sealed record ForecastAssumptionDto(string Key, string Label, decimal Value, decimal? Observed, string Source,
    string Note);

public sealed record ForecastSummaryDto(int Months, long MrrCents, long ChangeCents);

public sealed record ForecastDto(DateTime GeneratedUtc, long CurrentMrrCents, IReadOnlyList<ForecastMonth> Months,
    IReadOnlyList<ForecastSummaryDto> Summary, IReadOnlyList<ForecastAssumptionDto> Assumptions,
    IReadOnlyList<string> Notes, string? UpdatedBy, DateTime? UpdatedUtc);

public sealed record ForecastAssumptionsRequest(decimal? MonthlyChurnPercent, decimal? TrialConversionPercent,
    decimal? NewTrialsPerMonth, long? AverageNewMrrCents, decimal? PriceChangePercent, int? PriceChangeMonth);

/// <summary>Reads today's figures and the stored assumptions, and runs <see cref="ForecastModel"/>.</summary>
public sealed class ForecastService(BackOfficeDbContext db)
{
    public const decimal DefaultChurnPercent = 2m;
    public const decimal DefaultConversionPercent = 30m;

    public static readonly string[] Notes =
    [
        "A plain model with the assumptions shown, not a prediction. Edit the assumptions to try other scenarios.",
        "MRR excludes GST. Annual plans count as a twelfth of their price each month.",
        "Scheduled cancellations come off on top of the churn rate, so the forecast leans cautious.",
        "Price changes: legacy prices ending are counted from the account's legacy end date; a new price version only " +
        "counts if you add it as a price change below.",
    ];

    public async Task<ForecastDto> BuildAsync(DateTime now, CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        Plan? PlanOf(BillingAccount a) => a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var p) ? p : null;
        decimal Mrr(BillingAccount a, DateTime at) => BillingMath.MrrCents(a, PlanOf(a), at);

        var paying = accounts.Where(a => a.Status is BillingStatuses.Active or BillingStatuses.PastDue).ToList();
        var current = paying.Sum(a => Mrr(a, now));

        // Observed rates, worked out the same way as the dashboard.
        var monthAgo = now.AddDays(-30);
        var cancelled = accounts.Count(a => a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthAgo);
        var activeAtStart = accounts.Count(a => a.CreatedUtc <= monthAgo &&
            (a.Status is BillingStatuses.Active or BillingStatuses.PastDue ||
             (a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthAgo)));
        decimal? observedChurn = activeAtStart == 0 ? null : Math.Round(cancelled * 100m / activeAtStart, 2);

        var quarterAgo = now.AddDays(-90);
        var left = accounts.Where(a => a.Status != BillingStatuses.Trial && a.TrialEndsUtc != null &&
                                       a.TrialEndsUtc >= quarterAgo &&
                                       (a.TrialEndsUtc <= now || a.Status is BillingStatuses.Active or BillingStatuses.PastDue))
            .ToList();
        var converted = left.Count(a => a.Status is BillingStatuses.Active or BillingStatuses.PastDue);
        decimal? observedConversion = left.Count == 0 ? null : Math.Round(converted * 100m / left.Count, 2);

        var newTrials = accounts.Count(a => (a.TrialStartedUtc ?? a.CreatedUtc) >= quarterAgo);
        decimal observedNewTrials = Math.Round(newTrials / 3m, 2);
        decimal? observedAverage = paying.Count == 0 ? null : Math.Round(current / paying.Count, 0);
        var fallbackAverage = plans.TryGetValue("KAV102", out var kav102) ? kav102.MonthlyExGstCents : 8500;

        var stored = await db.Set<ForecastAssumptions>().AsNoTracking().FirstOrDefaultAsync(ct) ?? new ForecastAssumptions();

        ForecastAssumptionDto Pick(string key, string label, decimal? edited, decimal? observed, decimal fallback, string note) =>
            new(key, label, edited ?? observed ?? fallback, observed, edited is not null ? "edited" : observed is not null ? "observed" : "default", note);

        var assumptions = new List<ForecastAssumptionDto>
        {
            Pick("monthlyChurnPercent", "Churn per month (%)", stored.MonthlyChurnPercent, observedChurn, DefaultChurnPercent,
                "Observed: accounts cancelled in the last 30 days over accounts paying 30 days ago."),
            Pick("trialConversionPercent", "Trial conversion (%)", stored.TrialConversionPercent, observedConversion,
                DefaultConversionPercent, "Observed: trials that ended in the last 90 days and are now paying."),
            Pick("newTrialsPerMonth", "New trials per month", stored.NewTrialsPerMonth, newTrials > 0 ? observedNewTrials : null,
                0, "Observed: trials started in the last 90 days, divided by 3."),
            Pick("averageNewMrrCents", "Average MRR of a new customer (cents)", stored.AverageNewMrrCents, observedAverage,
                fallbackAverage, "Observed: today's MRR over paying accounts. Default: the KAV102 monthly price."),
            Pick("priceChangePercent", "Price change for existing customers (%)", stored.PriceChangePercent, null, 0,
                "For a new price version reaching existing customers. 0 = none."),
            Pick("priceChangeMonth", "Price change from month (1 to 12)", stored.PriceChangeMonth, null, 0,
                "Which forecast month the price change starts. 0 = none."),
        };
        decimal Value(string key) => assumptions.First(a => a.Key == key).Value;

        // Known events in the next 12 months.
        var scheduled = paying.Where(a => a.CancelAtPeriodEnd)
            .Select(a => new ForecastEvent(ForecastModel.MonthOf(a.CurrentPeriodEndUtc ?? now, now), Mrr(a, now)))
            .Where(e => e.Month <= 12).ToList();
        var legacy = paying.Where(a => !a.CancelAtPeriodEnd && a.LegacyPriceUntilUtc is { } u && u > now && u <= now.AddMonths(12))
            .Select(a => new ForecastEvent(ForecastModel.MonthOf(a.LegacyPriceUntilUtc!.Value, now),
                Mrr(a, a.LegacyPriceUntilUtc!.Value) - Mrr(a, now)))
            .Where(e => e.MrrCents > 0).ToList();
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var average = Value("averageNewMrrCents");
        var trials = accounts.Where(a => a.Status == BillingStatuses.Trial)
            .Select(a =>
            {
                var plan = PlanOf(a);
                var expected = plan is null ? average
                    : a.Interval == BillingIntervals.Year ? plan.AnnualExGstCents / 12m : plan.MonthlyExGstCents;
                return new ForecastEvent(ForecastModel.MonthOf(TrialRules.EndsUtc(a, trialDays), now), expected);
            })
            .Where(e => e.Month <= 12).ToList();

        var input = new ForecastInputs(current, Value("monthlyChurnPercent"), Value("trialConversionPercent"),
            Value("newTrialsPerMonth"), average, Value("priceChangePercent"), (int)Value("priceChangeMonth"),
            scheduled, legacy, trials);
        var months = ForecastModel.Project(input, now);
        var currentCents = BillingMath.RoundCents(current);
        var summary = new[] { 3, 6, 12 }
            .Select(n => new ForecastSummaryDto(n, months[n - 1].EndMrrCents, months[n - 1].EndMrrCents - currentCents))
            .ToList();
        return new ForecastDto(now, currentCents, months, summary, assumptions, Notes, stored.UpdatedBy, stored.UpdatedUtc);
    }

    /// <summary>Checks and stores the assumptions (null = use the data). Returns the problems, empty when saved.</summary>
    public async Task<Dictionary<string, string[]>> SaveAsync(ForecastAssumptionsRequest r, string staffName, DateTime now,
        CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.MonthlyChurnPercent is < 0 or > 100) errors["monthlyChurnPercent"] = ["Between 0 and 100."];
        if (r.TrialConversionPercent is < 0 or > 100) errors["trialConversionPercent"] = ["Between 0 and 100."];
        if (r.NewTrialsPerMonth is < 0 or > 10000) errors["newTrialsPerMonth"] = ["Between 0 and 10,000."];
        if (r.AverageNewMrrCents is < 0 or > 100_000_00) errors["averageNewMrrCents"] = ["Between $0 and $100,000."];
        if (r.PriceChangePercent is < -50 or > 100) errors["priceChangePercent"] = ["Between -50 and 100."];
        if (r.PriceChangeMonth is < 0 or > 12) errors["priceChangeMonth"] = ["Between 0 (none) and 12."];
        if (errors.Count > 0) return errors;

        var row = await db.Set<ForecastAssumptions>().FirstOrDefaultAsync(ct);
        if (row is null) db.Set<ForecastAssumptions>().Add(row = new ForecastAssumptions());
        row.MonthlyChurnPercent = r.MonthlyChurnPercent;
        row.TrialConversionPercent = r.TrialConversionPercent;
        row.NewTrialsPerMonth = r.NewTrialsPerMonth;
        row.AverageNewMrrCents = r.AverageNewMrrCents;
        row.PriceChangePercent = r.PriceChangePercent;
        row.PriceChangeMonth = r.PriceChangeMonth;
        row.UpdatedBy = staffName.Length <= 200 ? staffName : staffName[..200];
        row.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return errors;
    }
}
