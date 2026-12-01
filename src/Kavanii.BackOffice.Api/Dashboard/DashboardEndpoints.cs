using System.Globalization;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Dashboard;

public sealed record FailedPaymentsDto(int Count, long MrrCents);

public sealed record ChurnDto(int Cancelled, int ActiveAtStart, decimal? RatePercent, string Note);

public sealed record TrialConversionDto(int Converted, int LeftTrial, decimal? RatePercent, string Note);

public sealed record GstEstimateDto(long EstimatedCents, string Quarter, DateTime QuarterStartUtc, decimal MonthsElapsed,
    bool Estimated, string Note);

public sealed record DashboardMoneyDto(long MrrCents, long ArrCents, int PayingAccounts, FailedPaymentsDto FailedPayments,
    ChurnDto Churn, TrialConversionDto TrialConversion, GstEstimateDto Gst);

public sealed record DashboardCustomersDto(int ActiveTrials, int TrialsEndingIn7Days);

public sealed record DashboardSupportDto(int OpenTickets, int WaitingOnUs);

public sealed record PlanRevenueDto(string Code, string Name, int Accounts, long MrrCents);

public sealed record SpecialtyRevenueDto(string Specialty, int Accounts, long MrrCents);

public sealed record AttentionItemDto(string Key, string Text, int Count, string Link);

/// <summary>
/// <c>Money</c>, <c>RevenueByPlan</c> and <c>BySpecialty</c> are null for roles that don't see money (Support).
/// </summary>
public sealed record DashboardDto(DateTime GeneratedUtc, bool ShowsMoney, DashboardMoneyDto? Money,
    DashboardCustomersDto Customers, DashboardSupportDto Support, IReadOnlyList<PlanRevenueDto>? RevenueByPlan,
    IReadOnlyList<SpecialtyRevenueDto>? BySpecialty, IReadOnlyList<AttentionItemDto> Attention);

/// <summary>
/// The executive dashboard on Home. Everyone who can see customers can call it; money figures are only worked out and
/// sent for Admin, Platform Owner, Billing and Sales.
/// </summary>
public static class DashboardEndpoints
{
    public const string NotSet = "Not set";
    public static readonly TimeSpan WaitingOnUsAfter = TimeSpan.FromHours(4);

    public const string ChurnNote =
        "Approximate: accounts cancelled in the last 30 days, over accounts created more than 30 days ago that are paying now or cancelled in that time. There's no status history yet.";

    public const string ConversionNote =
        "Approximate: accounts out of trial whose trial ended (or was due to end) in the last 90 days. Converted means active or past due now.";

    public const string GstNote =
        "Estimated: 10% of today's MRR for each month of the quarter so far. Not a BAS figure; check Stripe and Xero.";

    public static void MapDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dashboard", Get).WithTags("Dashboard").RequireAuthorization(Policies.CustomersView);
    }

    public static bool SeesMoney(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Role)?.Value is
        nameof(StaffRole.Admin) or nameof(StaffRole.PlatformOwner) or nameof(StaffRole.Billing) or nameof(StaffRole.Sales);

    private static async Task<IResult> Get(ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var money = SeesMoney(user);

        // ---------- Customers ----------
        var weekAhead = now.AddDays(7);
        var activeTrials = await db.BillingAccounts.CountAsync(a => a.Status == BillingStatuses.Trial, ct);
        var endingSoon = await db.BillingAccounts.CountAsync(a => a.Status == BillingStatuses.Trial &&
            a.TrialEndsUtc != null && a.TrialEndsUtc >= now && a.TrialEndsUtc <= weekAhead, ct);

        // ---------- Support ----------
        var openTickets = db.SupportTickets.Where(t =>
            TicketStatuses.Active.Contains(t.Status));
        var openCount = await openTickets.CountAsync(ct);
        var lastPublicIds = db.SupportMessages
            .Where(m => m.Visibility == MessageVisibility.Public && m.From != MessageFrom.System &&
                        openTickets.Any(t => t.Id == m.TicketId))
            .GroupBy(m => m.TicketId)
            .Select(g => g.Max(m => m.Id));
        var waitingBefore = now - WaitingOnUsAfter;
        var waitingOnUs = await db.SupportMessages.CountAsync(m => lastPublicIds.Contains(m.Id) &&
            m.From == MessageFrom.Customer && m.CreatedUtc <= waitingBefore, ct);

        var attention = new List<AttentionItemDto>();
        DashboardMoneyDto? moneyDto = null;
        List<PlanRevenueDto>? byPlan = null;
        List<SpecialtyRevenueDto>? bySpecialty = null;

        if (money)
        {
            var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
            var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
            Plan? PlanOf(BillingAccount a) =>
                a.PlanCode is not null && plans.TryGetValue(a.PlanCode, out var plan) ? plan : null;
            decimal Mrr(BillingAccount a) => BillingMath.MrrCents(a, PlanOf(a), now);

            var paying = accounts
                .Where(a => a.Status is BillingStatuses.Active or BillingStatuses.PastDue)
                .ToList();
            var mrr = BillingMath.RoundCents(paying.Sum(Mrr));

            var pastDue = paying.Where(a => a.Status == BillingStatuses.PastDue).ToList();
            var failed = new FailedPaymentsDto(pastDue.Count, BillingMath.RoundCents(pastDue.Sum(Mrr)));

            // Churn, last 30 days.
            var monthAgo = now.AddDays(-30);
            var cancelled = accounts.Count(a => a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthAgo);
            var activeAtStart = accounts.Count(a => a.CreatedUtc <= monthAgo &&
                (a.Status is BillingStatuses.Active or BillingStatuses.PastDue ||
                 (a.Status == BillingStatuses.Cancelled && a.CancelledUtc >= monthAgo)));
            var churn = new ChurnDto(cancelled, activeAtStart, Percent(cancelled, activeAtStart), ChurnNote);

            // Trial conversion, last 90 days.
            var quarterAgo = now.AddDays(-90);
            var left = accounts
                .Where(a => a.Status != BillingStatuses.Trial && a.TrialEndsUtc != null && a.TrialEndsUtc >= quarterAgo &&
                            (a.TrialEndsUtc <= now || a.Status is BillingStatuses.Active or BillingStatuses.PastDue))
                .ToList();
            var converted = left.Count(a => a.Status is BillingStatuses.Active or BillingStatuses.PastDue);
            var conversion = new TrialConversionDto(converted, left.Count, Percent(converted, left.Count),
                ConversionNote);

            moneyDto = new DashboardMoneyDto(mrr, mrr * 12, paying.Count, failed, churn, conversion, Gst(mrr, now));

            byPlan = plans.Values
                .OrderBy(p => p.SortOrder).ThenBy(p => p.Code)
                .Select(p =>
                {
                    var on = paying.Where(a => a.PlanCode == p.Code).ToList();
                    return new PlanRevenueDto(p.Code, p.Name, on.Count, BillingMath.RoundCents(on.Sum(Mrr)));
                })
                .Where(r => r.Accounts > 0 || plans[r.Code].Active)
                .ToList();

            bySpecialty = paying
                .GroupBy(a => string.IsNullOrWhiteSpace(a.Specialty) ? NotSet : a.Specialty.Trim())
                .Select(g => new SpecialtyRevenueDto(g.Key, g.Count(), BillingMath.RoundCents(g.Sum(Mrr))))
                .OrderByDescending(r => r.MrrCents).ThenBy(r => r.Specialty)
                .ToList();

            if (failed.Count > 0)
                attention.Add(new AttentionItemDto("failed-payments",
                    failed.Count == 1 ? "1 failed payment to chase" : $"{failed.Count} failed payments to chase",
                    failed.Count, "#/billing"));
        }

        if (endingSoon > 0)
            attention.Add(new AttentionItemDto("trials-ending",
                endingSoon == 1 ? "1 trial ends this week" : $"{endingSoon} trials end this week", endingSoon,
                "#/trials"));

        if (waitingOnUs > 0)
            attention.Add(new AttentionItemDto("waiting-on-us",
                waitingOnUs == 1
                    ? "1 ticket waiting on us for over 4 hours"
                    : $"{waitingOnUs} tickets waiting on us for over 4 hours", waitingOnUs, "#/support"));

        if (money)
        {
            var outboxFailures = await db.KavaniiOutbox.CountAsync(o => o.SentUtc == null && o.LastError != null, ct);
            if (outboxFailures > 0)
                attention.Add(new AttentionItemDto("kavanii-outbox",
                    outboxFailures == 1
                        ? "1 status update to Kavanii is failing"
                        : $"{outboxFailures} status updates to Kavanii are failing", outboxFailures, "#/billing"));
        }

        return Results.Ok(new DashboardDto(now, money, moneyDto,
            new DashboardCustomersDto(activeTrials, endingSoon),
            new DashboardSupportDto(openCount, waitingOnUs),
            byPlan, bySpecialty, attention));
    }

    private static decimal? Percent(int part, int whole) =>
        whole == 0 ? null : Math.Round(part * 100m / whole, 1, MidpointRounding.AwayFromZero);

    /// <summary>10% of MRR for each month of the calendar (BAS) quarter so far, counting part of this month.</summary>
    public static GstEstimateDto Gst(long mrrCents, DateTime now)
    {
        var firstMonth = (now.Month - 1) / 3 * 3 + 1;
        var start = new DateTime(now.Year, firstMonth, 1, 0, 0, 0, DateTimeKind.Utc);
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var daysInMonth = DateTime.DaysInMonth(now.Year, now.Month);
        var months = (now.Month - firstMonth) + (decimal)(now - monthStart).TotalDays / daysInMonth;
        months = Math.Round(months, 2, MidpointRounding.AwayFromZero);
        var end = start.AddMonths(2);
        var label = string.Create(CultureInfo.InvariantCulture, $"{start:MMM}–{end:MMM} {end:yyyy}");
        var cents = BillingMath.RoundCents(mrrCents * BillingMath.GstRate * months);
        return new GstEstimateDto(cents, label, start, months, true, GstNote);
    }
}
