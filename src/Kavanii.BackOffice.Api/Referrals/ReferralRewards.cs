using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Referrals;

/// <summary>
/// Putting a referral discount onto an invoice. One discount at a time is kept (D3): a reward waits while another discount
/// is running, and the welcome discount takes the first checkout's one discount slot, so a promotion code can't be added.
/// </summary>
public static class ReferralRewards
{
    /// <summary>
    /// Puts a ready reward onto the practice's live Stripe subscription, so its next invoice takes it, when no other
    /// discount is running. Saves. False when it has to wait (no subscription yet, another discount, Stripe not set up or
    /// refusing); the referral job tries again.
    /// </summary>
    public static async Task<bool> TryApplyAsync(BackOfficeDbContext db, IStripeGateway stripe, ReferralReward reward,
        BillingAccount account, DateTime now, CancellationToken ct)
    {
        if (reward.Status != ReferralRewardStatuses.Ready || reward.StripeCouponId is null || !stripe.IsConfigured) return false;
        if (account.StripeSubscriptionId is null || account.Status == BillingStatuses.Cancelled ||
            !(BillingStatuses.IsPaying(account.Status) || BillingStatuses.IsTrial(account.Status))) return false;
        if (await RunningDiscountAsync(db, account, reward.Id, now, ct) is not null) return false;
        try
        {
            await stripe.ApplyDiscountCouponAsync(account.StripeSubscriptionId, reward.StripeCouponId, $"referral-{reward.Id:N}-apply", ct);
        }
        catch (StripeGatewayException)
        {
            return false;
        }
        reward.Status = ReferralRewardStatuses.Applied;
        reward.AppliedUtc = now;
        reward.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>What other discount is running on the practice's subscription, in plain words, or null when none.</summary>
    public static async Task<string?> RunningDiscountAsync(BackOfficeDbContext db, BillingAccount account, Guid? exceptReward,
        DateTime now, CancellationToken ct)
    {
        if (account.LegacyCouponId is not null && account.LegacyPriceUntilUtc > now) return "a legacy price";
        var discounts = await db.Set<CustomerDiscount>().AsNoTracking()
            .Where(d => d.BillingAccountId == account.Id && d.AppliedToSubscription).ToListAsync(ct);
        if (discounts.Any(d => d.CreatedUtc.AddMonths(d.Months) > now)) return "a discount from staff";
        if (await db.Set<ReferralReward>().AnyAsync(r => r.AccountId == account.Id && r.Status == ReferralRewardStatuses.Applied &&
                                                         (exceptReward == null || r.Id != exceptReward), ct))
            return "another referral discount";

        var redemptions = await db.Set<PromotionRedemption>().AsNoTracking().Where(r => r.AccountId == account.Id)
            .Join(db.Set<Promotion>().AsNoTracking(), r => r.PromotionId, p => p.Id,
                (r, p) => new { r.CreatedUtc, p.Duration, p.DurationMonths })
            .ToListAsync(ct);
        foreach (var r in redemptions)
        {
            if (r.Duration == PromotionDurations.Forever) return "a promotion";
            if (r.Duration == PromotionDurations.Repeating && r.CreatedUtc.AddMonths(r.DurationMonths ?? 0) > now) return "a promotion";
            if (r.Duration == PromotionDurations.Once)
            {
                var since = r.CreatedUtc;
                var paidSince = await db.BillingInvoices.AnyAsync(i => i.AccountId == account.Id &&
                    i.Kind == InvoiceKinds.Subscription && i.PaidUtc != null && i.PaidUtc > since, ct);
                if (!paidSince) return "a promotion";
            }
        }
        return null;
    }

    /// <summary>
    /// The welcome discount for a practice's first checkout, or null. Only before its first payment, and only when it
    /// hasn't already gone onto a live subscription.
    /// </summary>
    public static async Task<string?> WelcomeCouponAsync(BackOfficeDbContext db, BillingAccount account, CancellationToken ct)
    {
        if (account.FirstPaidUtc is not null) return null;
        var reward = await db.Set<ReferralReward>().AsNoTracking()
            .Where(r => r.AccountId == account.Id && r.Side == ReferralRewardSides.Referred && r.StripeCouponId != null &&
                        (r.Status == ReferralRewardStatuses.Ready || r.Status == ReferralRewardStatuses.Applied))
            .FirstOrDefaultAsync(ct);
        if (reward is null) return null;
        // Applied at an earlier checkout that never finished: there's still no subscription, so it can go on this one.
        if (reward.Status == ReferralRewardStatuses.Applied && account.StripeSubscriptionId is not null &&
            account.Status != BillingStatuses.Cancelled) return null;
        return reward.StripeCouponId;
    }

    /// <summary>Records that a checkout or new subscription carried the welcome discount. Doesn't save.</summary>
    public static async Task MarkCheckoutAsync(BackOfficeDbContext db, Guid accountId, string? couponId, DateTime now, CancellationToken ct)
    {
        if (couponId is null) return;
        var reward = await db.Set<ReferralReward>().FirstOrDefaultAsync(r => r.AccountId == accountId &&
            r.Side == ReferralRewardSides.Referred && r.StripeCouponId == couponId, ct);
        if (reward is null || reward.Status is not (ReferralRewardStatuses.Ready or ReferralRewardStatuses.Applied)) return;
        reward.Status = ReferralRewardStatuses.Applied;
        reward.AppliedUtc = now;
        reward.UpdatedUtc = now;
    }
}
