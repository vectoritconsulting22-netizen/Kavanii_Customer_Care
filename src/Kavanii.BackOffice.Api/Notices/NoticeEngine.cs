using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Notices;

public sealed record NoticeScanResult(int Checked, int Queued, IReadOnlyDictionary<string, int> ByTrigger);

/// <summary>
/// Works out which notices are due from each account's state, and makes them (once each: the notice id is
/// bo-&lt;trigger&gt;-&lt;account&gt;-&lt;period&gt;). Sending is <see cref="NoticeService.DeliverDueAsync"/>. Overdue invoice
/// reminders are made by <see cref="BillingReminderService"/> through the same service, on the reminder days.
/// A status notice is only made while the status is new (<see cref="FreshFor"/>), so turning a rule on doesn't tell
/// practices about something that happened weeks ago.
/// </summary>
public sealed class NoticeEngine(BackOfficeDbContext db, NoticeService notices, TimeProvider clock)
{
    public const string JobName = "Billing notices";

    /// <summary>How long after a status change its notice may still be made.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromDays(3);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static string DayKey(DateTime value) => value.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Whole days from today to <paramref name="when"/> (by date, UTC).</summary>
    public static int DaysUntil(DateTime when, DateTime now) => (when.Date - now.Date).Days;

    /// <summary>
    /// The trial reminder due with this many days left: the nearest step not yet passed (7, 3, 1 or 0) among those
    /// switched on. A missed earlier step is never sent late.
    /// </summary>
    public static string? TrialStepFor(int daysLeft, IReadOnlyCollection<string> enabled)
    {
        if (daysLeft < 0) return null;
        return NoticeTriggers.TrialSteps.Where(s => s.DaysLeft >= daysLeft).OrderBy(s => s.DaysLeft)
            .Select(s => s.Trigger).FirstOrDefault() is { } step && enabled.Contains(step) ? step : null;
    }

    /// <summary>The renewal reminder due with this many days left: the enabled step with the fewest days not yet passed.</summary>
    public static string? RenewalStepFor(int daysLeft, IReadOnlyDictionary<string, NoticeRule> enabled)
    {
        if (daysLeft < 0) return null;
        return NoticeTriggers.RenewalSteps.Where(enabled.ContainsKey).Select(t => (Trigger: t, Days: enabled[t].Days ?? 0))
            .Where(s => s.Days >= daysLeft).OrderBy(s => s.Days).Select(s => s.Trigger).FirstOrDefault();
    }

    public async Task<NoticeScanResult> ScanAsync(CancellationToken ct)
    {
        var now = Now;
        await NoticeService.EnsureRulesAsync(db, now, ct);
        var rules = await db.Set<NoticeRule>().AsNoTracking().Where(r => r.Enabled).ToDictionaryAsync(r => r.Trigger, ct);
        var counts = new Dictionary<string, int>();
        if (rules.Count == 0) return new NoticeScanResult(0, 0, counts);

        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var fresh = now - FreshFor;
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => !a.NoticesHeld).ToListAsync(ct);
        var owed = await db.BillingInvoices.AsNoTracking().Where(i => i.Status == "open" && i.AmountRemainingCents > 0)
            .GroupBy(i => i.AccountId).Select(g => new { g.Key, Cents = g.Sum(i => i.AmountRemainingCents) })
            .ToDictionaryAsync(x => x.Key, x => x.Cents, ct);
        var queued = 0;

        async Task Queue(BillingAccount a, string trigger, string period, NoticeValues values, string? related = null)
        {
            var result = await notices.QueueAsync(a, trigger, period, values, JobName, related, ct: ct);
            if (!result.Created) return;
            queued++;
            counts[trigger] = counts.GetValueOrDefault(trigger) + 1;
        }

        NoticeValues Values(BillingAccount a, string? amount = null, DateTime? date = null, string? dateText = null) =>
            new(a.PracticeName, a.PlanCode is { } c && plans.TryGetValue(c, out var p) ? p.Name : null, amount,
                Date: dateText ?? (date is { } d ? NoticeText.Day(d) : null), Link: NoticeTriggers.DefaultLink);

        string Owed(BillingAccount a)
        {
            if (owed.TryGetValue(a.Id, out var cents) && cents > 0) return NoticeText.Money(cents);
            var plan = a.PlanCode is { } c && plans.TryGetValue(c, out var p) ? p : null;
            return plan is null ? "what's owed" : NoticeText.Money(BillingMath.IncGst(plan.PriceFor(a.Interval)));
        }

        var trialSteps = NoticeTriggers.TrialSteps.Select(s => s.Trigger).Where(rules.ContainsKey).ToList();
        foreach (var a in accounts)
        {
            var since = a.StatusChangedUtc ?? a.UpdatedUtc;
            var isFresh = since >= fresh;
            switch (a.Status)
            {
                case var s when BillingStatuses.IsTrial(s):
                    if (a.TrialEndsUtc is { } ends && a.StripeSubscriptionId is null &&
                        TrialStepFor(DaysUntil(ends, now), trialSteps) is { } step)
                        await Queue(a, step, DayKey(ends), Values(a, date: ends));
                    break;
                case BillingStatuses.TrialExpired when rules.ContainsKey(NoticeTriggers.TrialEnded) && isFresh:
                    await Queue(a, NoticeTriggers.TrialEnded, DayKey(a.TrialEndsUtc ?? since), Values(a, date: a.TrialEndsUtc ?? since));
                    break;
                case BillingStatuses.PastDue when rules.ContainsKey(NoticeTriggers.PaymentFailed) && isFresh:
                    await Queue(a, NoticeTriggers.PaymentFailed, DayKey(since), Values(a, Owed(a)));
                    break;
                case BillingStatuses.GracePeriod when rules.TryGetValue(NoticeTriggers.GraceEnding, out var grace) &&
                                                      a.GraceEndsUtc is { } graceEnds &&
                                                      DaysUntil(graceEnds, now) is var left && left >= 0 && left <= (grace.Days ?? 2):
                    await Queue(a, NoticeTriggers.GraceEnding, DayKey(graceEnds), Values(a, Owed(a), graceEnds));
                    break;
                case BillingStatuses.Suspended when rules.ContainsKey(NoticeTriggers.Suspended) && isFresh:
                    await Queue(a, NoticeTriggers.Suspended, DayKey(since), Values(a, Owed(a)));
                    break;
                case BillingStatuses.CancellationScheduled when rules.ContainsKey(NoticeTriggers.CancellationScheduled) && isFresh:
                    await Queue(a, NoticeTriggers.CancellationScheduled, DayKey(a.CurrentPeriodEndUtc ?? since),
                        Values(a, date: a.CurrentPeriodEndUtc));
                    break;
                case BillingStatuses.Cancelled when rules.ContainsKey(NoticeTriggers.CancellationConfirmed) && isFresh:
                    await Queue(a, NoticeTriggers.CancellationConfirmed, DayKey(a.CancelledUtc ?? since),
                        Values(a, date: a.CancelledUtc ?? since));
                    break;
                case BillingStatuses.Reactivated when rules.ContainsKey(NoticeTriggers.Reactivated) && isFresh:
                    await Queue(a, NoticeTriggers.Reactivated, DayKey(since), Values(a, date: a.CurrentPeriodEndUtc));
                    break;
            }

            // Yearly plans: a reminder before they renew.
            if (rules.TryGetValue(NoticeTriggers.RenewalReminder, out var renewal) && a.Interval == BillingIntervals.Year &&
                a.Status is BillingStatuses.Active or BillingStatuses.Reactivated && !a.CancelAtPeriodEnd &&
                a.StripeSubscriptionId is not null && a.CurrentPeriodEndUtc is { } renews &&
                DaysUntil(renews, now) is var until && until >= 0 && until <= (renewal.Days ?? 14))
            {
                var next = a.PlanCode is { } code && plans.TryGetValue(code, out var plan) ? BillingMath.Next(a, plan) : null;
                await Queue(a, NoticeTriggers.RenewalReminder, DayKey(renews),
                    Values(a, next is null ? "your yearly price" : NoticeText.Money(next.AmountIncGst), renews));
            }

            // Any paid plan: reminders before it renews (RD 8.3). The nearest step not yet passed; a missed one isn't sent late.
            if (a.Status is BillingStatuses.Active or BillingStatuses.Reactivated && !a.CancelAtPeriodEnd &&
                a.StripeSubscriptionId is not null && a.CurrentPeriodEndUtc is { } renewsOn &&
                RenewalStepFor(DaysUntil(renewsOn, now), rules) is { } renewalStep)
            {
                // A downgrade starting at this renewal is charged at the new plan's price.
                var renewPlan = a.ScheduledPlanCode is { } sc && a.ScheduledChangeUtc is { } at && Math.Abs((at - renewsOn).TotalDays) < 1
                    && plans.TryGetValue(sc, out var scheduled) ? scheduled
                    : a.PlanCode is { } pc && plans.TryGetValue(pc, out var mine) ? mine : null;
                var renewInterval = a.ScheduledPlanCode is not null && renewPlan?.Code == a.ScheduledPlanCode ? a.ScheduledInterval ?? a.Interval : a.Interval;
                var values = Values(a, renewPlan is null ? "your plan's price" : NoticeText.Money(BillingMath.IncGst(renewPlan.PriceFor(renewInterval))), renewsOn);
                await Queue(a, renewalStep, DayKey(renewsOn), renewPlan is null ? values : values with { PlanName = renewPlan.Name });
            }

            // A card that is about to stop working.
            if (rules.TryGetValue(NoticeTriggers.CardExpiring, out var card) && a.PaymentMethodType == "card" &&
                a.CardExpiresUtc is { } expires && BillingStatuses.IsPaying(a.Status) && !a.CancelAtPeriodEnd &&
                DaysUntil(expires, now) is var toExpiry && toExpiry > 0 && toExpiry <= (card.Days ?? 30))
            {
                var lastMonth = expires.AddMonths(-1);
                await Queue(a, NoticeTriggers.CardExpiring, lastMonth.ToString("yyyyMM"), Values(a, dateText: NoticeText.Month(lastMonth)));
            }
        }

        if (rules.ContainsKey(NoticeTriggers.PriceChange)) queued += await QueuePriceMovesAsync(null, counts, ct);
        return new NoticeScanResult(accounts.Count, queued, counts);
    }

    /// <summary>
    /// Price change notices for approved price moves that haven't started yet (all of them, or one): each practice that
    /// will move (paying, on the plan and billing period, not cancelling) is told once. Returns how many were made.
    /// </summary>
    public async Task<int> QueuePriceMovesAsync(Guid? moveId, Dictionary<string, int>? counts, CancellationToken ct)
    {
        var now = Now;
        var moves = await db.Set<PriceMove>().AsNoTracking()
            .Where(m => (m.Status == PriceMoveStatuses.Scheduled || m.Status == PriceMoveStatuses.Started) &&
                        m.EffectiveUtc > now && (moveId == null || m.Id == moveId))
            .ToListAsync(ct);
        var made = 0;
        foreach (var move in moves)
        {
            var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == move.PlanCode, ct);
            foreach (var a in await AffectedAsync(db, move, ct))
            {
                var per = move.Interval == BillingIntervals.Year ? "a year" : "a month";
                var from = PricingEndpoints.FirstRenewalOnOrAfter(a.CurrentPeriodEndUtc, move.EffectiveUtc, a.Interval) ?? move.EffectiveUtc;
                var values = new NoticeValues(a.PracticeName, plan?.Name, $"{NoticeText.Money(BillingMath.IncGst(move.ToCents))} {per} (inc GST)",
                    $"{NoticeText.Money(BillingMath.IncGst(move.FromCents))} {per} (inc GST)", NoticeText.Day(from), NoticeTriggers.DefaultLink);
                var result = await notices.QueueAsync(a, NoticeTriggers.PriceChange, PricePeriod(move), values, JobName,
                    move.Id.ToString(), ct: ct);
                if (!result.Created) continue;
                made++;
                if (counts is not null) counts[NoticeTriggers.PriceChange] = counts.GetValueOrDefault(NoticeTriggers.PriceChange) + 1;
            }
        }
        return made;
    }

    /// <summary>The period part of a price change notice id: the effective day and the move.</summary>
    public static string PricePeriod(PriceMove move) => $"{DayKey(move.EffectiveUtc)}-{move.Id:N}"[..21];

    /// <summary>Practices a price move will reach: paying, on its plan and period, and not cancelling.</summary>
    public static Task<List<BillingAccount>> AffectedAsync(BackOfficeDbContext db, PriceMove move, CancellationToken ct)
    {
        var paying = BillingStatuses.PayingStatuses;
        return db.BillingAccounts.AsNoTracking()
            .Where(a => a.PlanCode == move.PlanCode && a.Interval == move.Interval && paying.Contains(a.Status) &&
                        a.Status != BillingStatuses.CancellationScheduled && !a.CancelAtPeriodEnd)
            .OrderBy(a => a.PracticeName).ToListAsync(ct);
    }
}
