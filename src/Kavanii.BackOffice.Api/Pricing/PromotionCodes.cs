// Promotion codes customers type on Kavanii's Plan page (contract 5.9): checked here, applied in Stripe at Checkout or on a
// plan change, and counted once per practice.
using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Pricing;

/// <summary>One practice's use of a promotion code. A practice uses each code once at most (when the code says so).</summary>
public sealed class PromotionRedemption
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid PromotionId { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>checkout (a new subscription through Stripe Checkout) or plan-change (an existing subscription).</summary>
    public string Source { get; set; } = PromotionRedemptionSources.Checkout;

    public DateTime CreatedUtc { get; set; }
}

public static class PromotionRedemptionSources
{
    public const string Checkout = "checkout";
    public const string PlanChange = "plan-change";
}

public sealed class PromotionRedemptionConfiguration : IEntityTypeConfiguration<PromotionRedemption>
{
    public void Configure(EntityTypeBuilder<PromotionRedemption> b)
    {
        b.HasKey(x => x.Id);
        b.Property(x => x.Source).HasMaxLength(20);
        b.HasIndex(x => new { x.PromotionId, x.AccountId }).IsUnique();
    }
}

/// <summary>Body of POST /api/v1/practices/{id}/promotion: the code and the plan it is for.</summary>
public sealed record PromotionCheckRequest(string? Code, string? PlanCode, string? Interval);

/// <summary>A code that can be used: what the customer is told it gives.</summary>
public sealed record PromotionCheckResult(string Code, string Description);

/// <summary>The rules a code must pass before Kavanii offers it. Stripe checks its own limits again when it is applied.</summary>
public static class PromotionCodes
{
    public const int MaxCodeLength = 40;
    public const string InvalidCode = "invalid_promotion_code";
    private static readonly CultureInfo Au = CultureInfo.GetCultureInfo("en-AU");

    /// <summary>The live promotion for <paramref name="code"/> if this practice can use it on this plan, or a plain reason why not.</summary>
    public static async Task<(Promotion? Promotion, string? Error)> CheckAsync(BackOfficeDbContext db, BillingAccount account,
        string? code, Plan plan, string interval, DateTime now, CancellationToken ct)
    {
        var clean = (code ?? "").Trim().ToUpperInvariant();
        if (clean.Length == 0) return (null, "Enter a code.");
        if (clean.Length > MaxCodeLength) return (null, "That code isn't valid. Check it and try again.");

        var promo = (await db.Set<Promotion>().AsNoTracking()
                .Where(p => p.Status == PromotionStatuses.Live && p.StripePromotionCodeId != null)
                .ToListAsync(ct))
            .FirstOrDefault(p => string.Equals(p.Code, clean, StringComparison.OrdinalIgnoreCase));
        if (promo is null) return (null, "That code isn't valid. Check it and try again.");
        if (promo.StartsUtc is { } starts && starts > now)
            return (null, $"That code can't be used yet. It starts on {starts.ToString("d MMMM yyyy", Au)}.");
        if (promo.EndsUtc is { } ends && ends <= now) return (null, "That code has expired.");
        if (promo.MaxRedemptions is { } max && promo.Redemptions >= max) return (null, "That code has been used up.");
        if (promo.AppliesTo == PromotionTargets.AddOn || promo.Kind == PromotionKinds.FreeCredits)
            return (null, "That code is for add-ons or credits, not for a plan.");
        if (promo.AppliesTo == PromotionTargets.Yearly && interval != BillingIntervals.Year)
            return (null, "That code only applies when you pay yearly.");
        if (promo.AppliesTo == PromotionTargets.Plans)
        {
            var codes = (promo.AppliesToCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!codes.Contains(plan.Code, StringComparer.OrdinalIgnoreCase))
                return (null, $"That code doesn't apply to the {plan.Name} plan.");
        }

        var isNew = account.StripeSubscriptionId is null && account.FirstPaidUtc is null && !BillingStatuses.IsPaying(account.Status);
        if (promo.Audience == PromotionAudiences.New && !isNew) return (null, "That code is for new customers only.");
        if (promo.Audience == PromotionAudiences.Existing && isNew) return (null, "That code is for existing customers only.");
        if (promo.OnePerCustomer && await db.Set<PromotionRedemption>().AnyAsync(r => r.PromotionId == promo.Id && r.AccountId == account.Id, ct))
            return (null, "You've already used that code.");
        return (promo, null);
    }

    /// <summary>What the code gives, for the customer: "50% off for 3 months", "$20 off your first payment (before GST)".</summary>
    public static string Describe(Promotion p)
    {
        var months = p.DurationMonths ?? (p.Kind == PromotionKinds.FreeMonths ? (int)p.Value : 1);
        var duration = p.Duration switch
        {
            PromotionDurations.Repeating => months == 1 ? "for 1 month" : $"for {months} months",
            PromotionDurations.Forever => "for as long as you subscribe",
            _ => "on your first payment",
        };
        return p.Kind switch
        {
            PromotionKinds.Percent => $"{p.Value.ToString("0.##", CultureInfo.InvariantCulture)}% off {duration}",
            PromotionKinds.Amount => $"{((long)p.Value / 100m).ToString("C", Au)} off {duration} (before GST)",
            PromotionKinds.FreeMonths => p.Duration == PromotionDurations.Repeating
                ? $"Free {duration}"
                : p.Duration == PromotionDurations.Forever ? "Free for as long as you subscribe" : "Your first payment free",
            _ => p.Code,
        };
    }

    /// <summary>Records one use (once per practice and code) and counts it on the promotion. The caller saves.</summary>
    public static async Task RecordAsync(BackOfficeDbContext db, Guid promotionId, Guid accountId, string source, DateTime now,
        CancellationToken ct)
    {
        if (db.Set<PromotionRedemption>().Local.Any(r => r.PromotionId == promotionId && r.AccountId == accountId) ||
            await db.Set<PromotionRedemption>().AnyAsync(r => r.PromotionId == promotionId && r.AccountId == accountId, ct))
            return;
        db.Set<PromotionRedemption>().Add(new PromotionRedemption
        {
            PromotionId = promotionId, AccountId = accountId, Source = source, CreatedUtc = now,
        });
        var promo = await db.Set<Promotion>().FirstOrDefaultAsync(p => p.Id == promotionId, ct);
        if (promo is not null)
        {
            promo.Redemptions++;
            promo.UpdatedUtc = now;
        }
    }
}
