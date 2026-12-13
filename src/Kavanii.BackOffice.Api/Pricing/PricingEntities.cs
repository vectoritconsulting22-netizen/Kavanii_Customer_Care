using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Pricing;

/// <summary>
/// One price of a plan at a point in time. Changing a plan's price adds a version; the newest is current and is copied
/// onto the Plan row so billing keeps working. Practices already paying keep their Stripe price until they're moved.
/// </summary>
public sealed class PlanPriceVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string PlanCode { get; set; } = "";

    /// <summary>1, 2, 3... per plan.</summary>
    public int Version { get; set; }

    public long MonthlyExGstCents { get; set; }

    public long AnnualExGstCents { get; set; }

    public int IncludedPractitioners { get; set; }

    /// <summary>Price of each practitioner over the included number, a month, ex GST. 0 = not offered.</summary>
    public long ExtraPractitionerCents { get; set; }

    public int IncludedLocations { get; set; } = 1;

    /// <summary>Filled by "Sync plans to Stripe" once Stripe has a Price for this version.</summary>
    public string? StripeMonthlyPriceId { get; set; }

    public string? StripeAnnualPriceId { get; set; }

    public DateTime CreatedUtc { get; set; }

    /// <summary>Staff member's name, or how the version came about (for example the first backfill).</summary>
    public string CreatedBy { get; set; } = "";

    public bool IsCurrent { get; set; }
}

/// <summary>An add-on or credit pack sold beside the plans. Never deleted, only made inactive.</summary>
public sealed class PricingAddOn
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Upper case, unique, for example AI-500.</summary>
    public string Code { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>One of <see cref="AddOnKinds"/>.</summary>
    public string Kind { get; set; } = AddOnKinds.AiCredits;

    /// <summary>Credits in the pack, or null when it isn't a pack.</summary>
    public int? Quantity { get; set; }

    public long PriceExGstCents { get; set; }

    /// <summary>True = charged every month; false = a one-off purchase.</summary>
    public bool Recurring { get; set; }

    public string? StripeProductId { get; set; }

    public string? StripePriceId { get; set; }

    /// <summary>The amount and billing the Stripe price above was made with. A difference means a new Price.</summary>
    public long? StripePriceCents { get; set; }

    public bool? StripeRecurring { get; set; }

    public bool NeedsSync { get; set; } = true;

    public bool Active { get; set; } = true;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A promotion and its code. Live codes are never edited: a change makes a new promotion and ends the old one.</summary>
public sealed class Promotion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>What practices type, upper case, unique.</summary>
    public string Code { get; set; } = "";

    /// <summary>One of <see cref="PromotionKinds"/>.</summary>
    public string Kind { get; set; } = PromotionKinds.Percent;

    /// <summary>Percent off, cents off, number of free months, or number of free credits, depending on <see cref="Kind"/>.</summary>
    public decimal Value { get; set; }

    /// <summary>One of <see cref="PromotionTargets"/>.</summary>
    public string AppliesTo { get; set; } = PromotionTargets.All;

    /// <summary>Comma-separated plan codes (AppliesTo = plans) or the add-on code (AppliesTo = add-on).</summary>
    public string? AppliesToCodes { get; set; }

    /// <summary>One of <see cref="PromotionAudiences"/>.</summary>
    public string Audience { get; set; } = PromotionAudiences.New;

    /// <summary>once, repeating or forever.</summary>
    public string Duration { get; set; } = PromotionDurations.Once;

    public int? DurationMonths { get; set; }

    public DateTime? StartsUtc { get; set; }

    public DateTime? EndsUtc { get; set; }

    public int? MaxRedemptions { get; set; }

    public bool OnePerCustomer { get; set; } = true;

    /// <summary>One of <see cref="PromotionStatuses"/>.</summary>
    public string Status { get; set; } = PromotionStatuses.Draft;

    public string? StripeCouponId { get; set; }

    public string? StripePromotionCodeId { get; set; }

    public string CreatedBy { get; set; } = "";

    public string? ApprovedBy { get; set; }

    /// <summary>The live promotion this one replaced, when a live code was edited.</summary>
    public Guid? ReplacesId { get; set; }

    /// <summary>The marketing partner (association, consultant, accountant) this code belongs to, for partner reporting.</summary>
    public Guid? PartnerId { get; set; }

    /// <summary>Times used, from Stripe when known; 0 otherwise.</summary>
    public int Redemptions { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A one-off discount given to one customer, kept so it can be shown and audited.</summary>
public sealed class CustomerDiscount
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid BillingAccountId { get; set; }

    public decimal PercentOff { get; set; }

    public int Months { get; set; }

    public string Reason { get; set; } = "";

    public string StripeCouponId { get; set; } = "";

    /// <summary>True when it went straight onto a live subscription; false = waiting for the next Checkout.</summary>
    public bool AppliedToSubscription { get; set; }

    public string CreatedBy { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

public static class AddOnKinds
{
    public const string AiCredits = "ai-credits";
    public const string SmsCredits = "sms-credits";
    public const string PhoneUsage = "phone-usage";
    public const string PremiumModule = "premium-module";

    public static readonly string[] All = [AiCredits, SmsCredits, PhoneUsage, PremiumModule];
}

public static class PromotionKinds
{
    public const string Percent = "percent";
    public const string Amount = "amount";
    public const string FreeMonths = "free-months";
    public const string FreeCredits = "free-credits";

    public static readonly string[] All = [Percent, Amount, FreeMonths, FreeCredits];
}

public static class PromotionTargets
{
    public const string All = "all";
    public const string Plans = "plans";
    public const string Yearly = "yearly";
    public const string AddOn = "add-on";

    public static readonly string[] Every = [All, Plans, Yearly, AddOn];
}

public static class PromotionAudiences
{
    public const string New = "new";
    public const string Existing = "existing";
    public const string Specialty = "specialty";
    public const string Partner = "partner";

    public static readonly string[] All = [New, Existing, Specialty, Partner];
}

public static class PromotionDurations
{
    public const string Once = "once";
    public const string Repeating = "repeating";
    public const string Forever = "forever";

    public static readonly string[] All = [Once, Repeating, Forever];
}

public static class PromotionStatuses
{
    public const string Draft = "draft";
    public const string PendingApproval = "pending-approval";
    public const string Live = "live";
    public const string Ended = "ended";
}

public sealed class PlanPriceVersionConfiguration : IEntityTypeConfiguration<PlanPriceVersion>
{
    public void Configure(EntityTypeBuilder<PlanPriceVersion> e)
    {
        e.ToTable("PlanPriceVersion");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlanCode).HasMaxLength(20).IsRequired();
        e.HasIndex(x => new { x.PlanCode, x.Version }).IsUnique();
        e.Property(x => x.StripeMonthlyPriceId).HasMaxLength(100);
        e.Property(x => x.StripeAnnualPriceId).HasMaxLength(100);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class PricingAddOnConfiguration : IEntityTypeConfiguration<PricingAddOn>
{
    public void Configure(EntityTypeBuilder<PricingAddOn> e)
    {
        e.ToTable("PricingAddOn");
        e.HasKey(x => x.Id);
        e.Property(x => x.Code).HasMaxLength(30).IsRequired();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.Name).HasMaxLength(100).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.StripeProductId).HasMaxLength(100);
        e.Property(x => x.StripePriceId).HasMaxLength(100);
    }
}

public sealed class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> e)
    {
        e.ToTable("Promotion");
        e.HasKey(x => x.Id);
        e.Property(x => x.Code).HasMaxLength(30).IsRequired();
        e.HasIndex(x => x.Code).IsUnique();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Value).HasPrecision(12, 2);
        e.Property(x => x.AppliesTo).HasMaxLength(20).IsRequired();
        e.Property(x => x.AppliesToCodes).HasMaxLength(200);
        e.Property(x => x.Audience).HasMaxLength(20).IsRequired();
        e.Property(x => x.Duration).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.Status);
        e.Property(x => x.StripeCouponId).HasMaxLength(100);
        e.Property(x => x.StripePromotionCodeId).HasMaxLength(100);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
    }
}

public sealed class CustomerDiscountConfiguration : IEntityTypeConfiguration<CustomerDiscount>
{
    public void Configure(EntityTypeBuilder<CustomerDiscount> e)
    {
        e.ToTable("CustomerDiscount");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.BillingAccountId);
        e.Property(x => x.PercentOff).HasPrecision(5, 2);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.StripeCouponId).HasMaxLength(100).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}
