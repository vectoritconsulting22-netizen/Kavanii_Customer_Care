using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>A heading and a short plain-words explanation of how one number is worked out.</summary>
public sealed record MethodNote(string Name, string Text);

public sealed record RevenueSettingsDto(decimal GrossMarginPercent, bool Default);

public sealed record RevenueSummaryDto(DateTime GeneratedUtc, string From, string To, string? CompareFrom,
    string? CompareTo, string? CompareLabel, IReadOnlyList<MonthFigures> Months, PeriodMetrics Period,
    PeriodMetrics? Comparison, IReadOnlyList<TrialCohort> Cohorts, RevenueSettingsDto Settings,
    DateTime? LastComputedUtc, DateTime? HistoryKeptSinceUtc, IReadOnlyList<string> RefundSources,
    IReadOnlyList<string> Notes, IReadOnlyList<MethodNote> Methods);

public sealed record RevenueAccountRowDto(string Month, Guid AccountId, string OrgNumber, string PracticeName,
    string? PlanCode, string? Status, long PreviousMrrCents, long MrrCents, string Movement, long ChangeCents);

public sealed record RevenueAccountsDto(string From, string To, string Movement, int Total, bool Truncated,
    IReadOnlyList<RevenueAccountRowDto> Rows);

/// <summary>Builds the Revenue analytics figures from the snapshots (refreshing them first when they're stale).</summary>
public sealed class RevenueReportService(BackOfficeDbContext db, RevenueSnapshotService snapshots,
    IEnumerable<IRefundSource> refundSources, IConfiguration configuration, TimeProvider clock)
{
    public const string MarginSettingKey = "Revenue:GrossMarginPercent";
    public const decimal DefaultGrossMarginPercent = 80m;
    public const int MaxDrillRows = 500;

    public static readonly IReadOnlyList<MethodNote> Methods =
    [
        new("MRR", "Monthly recurring revenue: what paying customers pay each month for their plan, before GST. A yearly " +
                   "plan counts as its yearly price divided by 12. Trials and cancelled accounts count as $0. A legacy " +
                   "discount is taken off while it lasts. Customers whose payment is overdue still count until they're " +
                   "suspended or cancelled."),
        new("Month-end snapshot", "At the end of each month (Sydney time) we note each customer's MRR. The current month " +
                                  "is a running total until it ends. ARR is MRR × 12."),
        new("New", "Customers paying this month who had never paid before."),
        new("Expansion", "Customers paying more than last month, for example a bigger plan."),
        new("Contraction", "Customers paying less than last month, for example a smaller plan or a discount."),
        new("Churned", "Customers who paid last month and pay nothing this month."),
        new("Reactivation", "Customers who had paid before, stopped, and pay again this month."),
        new("Net revenue retention (NRR)", "Take the customers paying at the start of the period. NRR is what they pay at " +
                                           "the end, as a share of what they paid at the start. Upgrades count, so it can " +
                                           "go over 100%. New customers don't count."),
        new("Gross revenue retention (GRR)", "The same customers, but upgrades don't count, so it can't go over 100%. " +
                                             "It shows how much revenue we keep."),
        new("ARPA", "Average revenue per account: MRR at the end of the period ÷ the number of paying customers."),
        new("Customer churn", "Customers lost each month, as a share of the customers each month started with. Shown as " +
                              "a monthly average over the period."),
        new("Revenue churn", "MRR lost each month to cancellations and downgrades, as a share of the MRR each month " +
                             "started with. A monthly average over the period."),
        new("Lifetime value (LTV)", "ARPA × gross margin ÷ monthly customer churn. Gross margin is an estimate set on " +
                                    "this page. With no churn in the period there's nothing to divide by, so no estimate."),
        new("Trial conversion", "Trials grouped by the month they started. Converted means the practice has paid at least " +
                                "once. \"Of decided\" leaves out trials still running."),
        new("Refunds", "Credit notes and refunds in the month, before GST. Shown beside MRR; they don't change it."),
        new("Comparison", "The same number of months just before the period (or the same months a year earlier)."),
    ];

    public async Task<RevenueSettingsDto> SettingsAsync(CancellationToken ct)
    {
        var stored = await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == MarginSettingKey, ct);
        if (stored?.Value is { } v && decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var m))
            return new RevenueSettingsDto(m, false);
        var configured = configuration.GetValue<decimal?>(MarginSettingKey);
        return configured is > 0 and <= 100 ? new RevenueSettingsDto(configured.Value, false)
            : new RevenueSettingsDto(DefaultGrossMarginPercent, true);
    }

    public async Task SaveMarginAsync(decimal percent, CancellationToken ct)
    {
        var row = await db.BillingSettings.FirstOrDefaultAsync(s => s.Key == MarginSettingKey, ct);
        if (row is null) db.BillingSettings.Add(row = new BillingSetting { Key = MarginSettingKey });
        row.Value = percent.ToString(CultureInfo.InvariantCulture);
        row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The last 12 months up to this month, when no range is given.</summary>
    public (DateTime From, DateTime To) DefaultRange()
    {
        var current = RevenueMonths.Of(clock.GetUtcNow().UtcDateTime);
        return (current.AddMonths(-11), current);
    }

    public async Task<RevenueSummaryDto> SummaryAsync(DateTime from, DateTime to, string compare, CancellationToken ct)
    {
        await snapshots.EnsureFreshAsync(ct);
        var settings = await SettingsAsync(ct);
        var months = await MonthsAsync(from, to, ct);
        var period = await PeriodAsync(months, from, to, settings.GrossMarginPercent, ct);

        PeriodMetrics? comparison = null;
        string? compareFrom = null, compareTo = null, compareLabel = null;
        var length = RevenueMonths.Count(from, to);
        if (compare is "previous" or "year")
        {
            var (cf, ct2) = compare == "year" ? (from.AddYears(-1), to.AddYears(-1)) : (from.AddMonths(-length), from.AddMonths(-1));
            var compareMonths = await MonthsAsync(cf, ct2, ct);
            comparison = await PeriodAsync(compareMonths, cf, ct2, settings.GrossMarginPercent, ct);
            compareFrom = RevenueMonths.Label(cf);
            compareTo = RevenueMonths.Label(ct2);
            compareLabel = compare == "year" ? "Same months a year earlier" : $"The {length} months before";
        }

        var cohorts = await CohortsAsync(from, to, ct);
        var lastComputed = await db.Set<MrrMonth>().AsNoTracking().MaxAsync(m => (DateTime?)m.ComputedUtc, ct);
        var historySince = await db.SubscriptionChanges.AsNoTracking().MinAsync(c => (DateTime?)c.ChangedUtc, ct);

        var notes = new List<string>();
        if (historySince is { } since && RevenueMonths.StartUtc(from) < since)
            notes.Add($"Status and plan history has been kept since {since:d MMM yyyy}. Months before that are worked out " +
                      "from each account's created, first-paid and cancelled dates with today's plan and billing interval, " +
                      "so they're estimates.");
        notes.Add("Prices are today's plan prices; a price change in the past isn't reflected in earlier months.");
        if (months.Any(m => m.Provisional))
            notes.Add("This month is still running, so its figures will change.");

        return new RevenueSummaryDto(clock.GetUtcNow().UtcDateTime, RevenueMonths.Label(from), RevenueMonths.Label(to),
            compareFrom, compareTo, compareLabel, months, period, comparison, cohorts, settings, lastComputed, historySince,
            refundSources.Select(r => r.Name).ToList(), notes, Methods);
    }

    public async Task<List<MonthFigures>> MonthsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var stored = await db.Set<MrrMonth>().AsNoTracking().Where(m => m.Month >= from && m.Month <= to)
            .ToDictionaryAsync(m => m.Month, ct);
        var refunds = new Dictionary<DateTime, long>();
        foreach (var source in refundSources)
            foreach (var r in await source.MonthlyAsync(from, to, ct))
                refunds[r.Month] = refunds.GetValueOrDefault(r.Month) + r.AmountCents;

        var current = RevenueMonths.Of(clock.GetUtcNow().UtcDateTime);
        return RevenueMonths.Range(from, to).Where(m => m <= current).Select(m =>
        {
            var x = stored.GetValueOrDefault(m) ?? new MrrMonth { Month = m };
            return new MonthFigures(RevenueMonths.Label(m), RevenueMonths.Name(m), x.OpeningMrrCents, x.NewMrrCents,
                x.ExpansionMrrCents, x.ContractionMrrCents, x.ChurnedMrrCents, x.ReactivationMrrCents, x.ClosingMrrCents,
                x.ClosingMrrCents - x.OpeningMrrCents, x.CustomersStart, x.CustomersEnd, x.NewCustomers,
                x.ChurnedCustomers, x.ReactivatedCustomers, refunds.GetValueOrDefault(m), x.Provisional);
        }).ToList();
    }

    private async Task<PeriodMetrics> PeriodAsync(IReadOnlyList<MonthFigures> months, DateTime from, DateTime to,
        decimal margin, CancellationToken ct)
    {
        if (months.Count == 0) return RevenueMath.Period(months, [], [], margin);
        var firstMonth = RevenueMonths.TryParse(months[0].Month, out var f) ? f : from;
        var lastMonth = RevenueMonths.TryParse(months[^1].Month, out var l) ? l : to;
        var startRows = await db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month == firstMonth).ToListAsync(ct);
        var endRows = await db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month == lastMonth).ToListAsync(ct);
        return RevenueMath.Period(months, startRows, endRows, margin);
    }

    public async Task<List<TrialCohort>> CohortsAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var history = (await db.SubscriptionChanges.AsNoTracking()
                .Where(c => c.Field == SubscriptionChangeFields.Status).ToListAsync(ct))
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SubscriptionChange>)g.OrderBy(c => c.ChangedUtc).ToList());
        return RevenueMath.Cohorts(
            accounts.Select(a => (a, history.TryGetValue(a.Id, out var h) ? h : (IReadOnlyList<SubscriptionChange>)[])),
            from, to);
    }

    /// <summary>The accounts behind a movement (or every paying account at the end, for "paying").</summary>
    public async Task<RevenueAccountsDto> AccountsAsync(DateTime from, DateTime to, string movement, CancellationToken ct)
    {
        await snapshots.EnsureFreshAsync(ct);
        var query = db.Set<MrrSnapshot>().AsNoTracking().Where(s => s.Month >= from && s.Month <= to);
        query = movement switch
        {
            "paying" => query.Where(s => s.Month == to && s.MrrCents > 0),
            "all" => query.Where(s => s.Movement != MrrMovements.None),
            _ => query.Where(s => s.Movement == movement),
        };
        var rows = await query.OrderByDescending(s => s.Month).ThenBy(s => s.Id).Take(MaxDrillRows + 1).ToListAsync(ct);
        var total = rows.Count > MaxDrillRows ? await query.CountAsync(ct) : rows.Count;
        rows = rows.Take(MaxDrillRows).ToList();
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.PracticeName, a.OrgNumber }).ToDictionaryAsync(a => a.Id, ct);
        return new RevenueAccountsDto(RevenueMonths.Label(from), RevenueMonths.Label(to), movement, total,
            total > MaxDrillRows,
            rows.Select(r => new RevenueAccountRowDto(RevenueMonths.Label(r.Month), r.AccountId,
                    names.TryGetValue(r.AccountId, out var n) ? OrgNumbers.Format(n.OrgNumber) : "",
                    n?.PracticeName ?? "(removed)", r.PlanCode, r.Status, r.PreviousMrrCents, r.MrrCents, r.Movement,
                    r.MrrCents - r.PreviousMrrCents))
                .ToList());
    }
}
