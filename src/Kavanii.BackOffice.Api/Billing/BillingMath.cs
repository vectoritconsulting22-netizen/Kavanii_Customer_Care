namespace Kavanii.BackOffice.Api.Billing;

public sealed record NextPayment(DateTime DueAt, long AmountExGst, long Gst, long AmountIncGst);

/// <summary>Money maths in cents. GST is 10%, added on top, rounded to the nearest cent (halves away from zero).</summary>
public static class BillingMath
{
    public const decimal GstRate = 0.10m;

    public static long Gst(long amountExGstCents) =>
        (long)Math.Round(amountExGstCents * GstRate, MidpointRounding.AwayFromZero);

    public static long IncGst(long amountExGstCents) => amountExGstCents + Gst(amountExGstCents);

    /// <summary>The plan price for the account's interval, less any legacy discount still in force on <paramref name="at"/>.</summary>
    public static long ChargeExGst(BillingAccount account, Plan plan, DateTime at)
    {
        var price = plan.PriceFor(account.Interval);
        if (account.LegacyPriceUntilUtc is not { } until || at >= until) return price;

        if (account.LegacyAmountOffCents is { } off) return Math.Max(0, price - off);
        if (account.LegacyPercentOff is { } percent)
            return Math.Max(0, price - (long)Math.Round(price * percent / 100m, MidpointRounding.AwayFromZero));
        return price;
    }

    /// <summary>
    /// Monthly recurring revenue for one account, ex GST: monthly price, or annual / 12. Only paying accounts
    /// (active, past due) count; trials and cancelled accounts are 0.
    /// </summary>
    public static decimal MrrCents(BillingAccount account, Plan? plan, DateTime now)
    {
        if (plan is null || !BillingStatuses.IsPaying(account.Status)) return 0;
        var charge = ChargeExGst(account, plan, now);
        return account.Interval == BillingIntervals.Year ? charge / 12m : charge;
    }

    // ---------- Units and locations (Phase 3) ----------

    /// <summary>Annual is 10 times monthly (2 months free, decision D3).</summary>
    public const int AnnualMonths = 10;

    public static long AnnualFromMonthly(long monthlyCents) => monthlyCents * AnnualMonths;

    /// <summary>
    /// A price by units, whatever the unit is (practitioners today, residents later): the base price plus each unit over
    /// the included number at the extra price. Never below the base price.
    /// </summary>
    public static long UnitChargeExGst(long baseCents, int includedUnits, long extraUnitCents, int units) =>
        baseCents + Math.Max(0, units - Math.Max(0, includedUnits)) * Math.Max(0, extraUnitCents);

    /// <summary>What a price difference for one interval is worth a month (a year's difference / 12).</summary>
    public static decimal MonthlyEffectCents(long differenceCents, string interval) =>
        interval == BillingIntervals.Year ? differenceCents / 12m : differenceCents;

    public static long RoundCents(decimal cents) => (long)Math.Round(cents, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The next charge: at the trial end for a trial, else at the end of the current period. None when the account is
    /// cancelled, set to cancel at the period end, has no plan, or there's no date to charge on.
    /// </summary>
    public static NextPayment? Next(BillingAccount account, Plan? plan)
    {
        if (plan is null || account.CancelAtPeriodEnd) return null;
        if (account.Status is BillingStatuses.Cancelled or BillingStatuses.TrialExpired or BillingStatuses.Suspended) return null;

        DateTime? due = BillingStatuses.TrialStatuses.Contains(account.Status)
            ? account.TrialEndsUtc
            : account.CurrentPeriodEndUtc;
        if (due is null) return null;

        var exGst = ChargeExGst(account, plan, due.Value);
        var gst = Gst(exGst);
        return new NextPayment(due.Value, exGst, gst, exGst + gst);
    }
}
