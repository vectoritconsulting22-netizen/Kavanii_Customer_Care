using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Retention;

/// <summary>
/// A paying customer's latest churn-risk score (0 = no warning signs, 100 = very likely to leave), with the reasons and
/// suggested actions, and the usage figures last read from Kavanii (kept so a drop can be seen next time). Worked out
/// nightly and when someone asks; one row per paying account.
/// </summary>
public sealed class RetentionSignal
{
    public Guid AccountId { get; set; }

    public int Score { get; set; }

    public int? PreviousScore { get; set; }

    /// <summary><see cref="RetentionBands"/>.</summary>
    public string Band { get; set; } = RetentionBands.Low;

    /// <summary>One per line: code|label|points.</summary>
    public string Reasons { get; set; } = "";

    /// <summary>One suggested action per line.</summary>
    public string Actions { get; set; } = "";

    /// <summary>The offer kind that best fits the reasons (<see cref="RetentionOfferKinds"/>), or null.</summary>
    public string? SuggestedOffer { get; set; }

    /// <summary>The cancellation reason code (<see cref="CancellationReasons"/>) when a cancellation is scheduled.</summary>
    public string? CancellationReason { get; set; }

    public long MrrCents { get; set; }

    /// <summary>Texts sent in the last 30 days, as Kavanii last said.</summary>
    public int? SmsLast30Days { get; set; }

    public int? ActiveStaff { get; set; }

    public DateTime? UsageUtc { get; set; }

    /// <summary>
    /// The reading the latest one was compared with: the newest kept reading at least
    /// <see cref="RetentionRules.UsageCompareDays"/> older (<see cref="RetentionUsageReading"/>).
    /// </summary>
    public int? PreviousSmsLast30Days { get; set; }

    public int? PreviousActiveStaff { get; set; }

    public DateTime? PreviousUsageUtc { get; set; }

    public DateTime ComputedUtc { get; set; }
}

/// <summary>One usage reading from Kavanii for a paying practice. Kept for 120 days so drops can be measured.</summary>
public sealed class RetentionUsageReading
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public int SmsLast30Days { get; set; }

    public int ActiveStaff { get; set; }

    public DateTime Utc { get; set; }
}

public static class RetentionBands
{
    public const string High = "high";
    public const string Medium = "medium";
    public const string Low = "low";

    public static string For(int score) => score >= 60 ? High : score >= 30 ? Medium : Low;

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [High] = "High risk", [Medium] = "Some risk", [Low] = "Low risk",
    };
}

/// <summary>
/// The reasons a practice gives for cancelling (Phase 4 records them; the codes are shared). Read through
/// <see cref="ICancellationReasonSource"/>.
/// </summary>
public static class CancellationReasons
{
    public const string TooExpensive = "too_expensive";
    public const string MissingFeatures = "missing_features";
    public const string Switching = "switching";
    public const string Closing = "closing";
    public const string NotUsing = "not_using";
    public const string Other = "other";

    public static readonly string[] All = [TooExpensive, MissingFeatures, Switching, Closing, NotUsing, Other];

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [TooExpensive] = "Too expensive",
        [MissingFeatures] = "Missing features",
        [Switching] = "Switching to another product",
        [Closing] = "Closing the practice",
        [NotUsing] = "Not using it",
        [Other] = "Other",
    };

    public static string Label(string? code) => code is not null && Labels.TryGetValue(code, out var l) ? l : "Not given";
}

public static class RetentionOfferKinds
{
    /// <summary>A percentage off the subscription for a number of months (a Stripe coupon).</summary>
    public const string PercentOff = "percent-off";

    /// <summary>More days before a practice in its last days to pay is suspended.</summary>
    public const string ExtendedGrace = "extended-grace";

    /// <summary>Free AI credits added to the practice's wallet in Kavanii.</summary>
    public const string FreeCredits = "free-credits";

    public static readonly string[] All = [PercentOff, ExtendedGrace, FreeCredits];

    public static string Label(string? kind) => kind switch
    {
        PercentOff => "Discount",
        ExtendedGrace => "More time to pay",
        FreeCredits => "Free AI credits",
        _ => kind ?? "",
    };
}

public static class RetentionOfferStatuses
{
    public const string PendingApproval = "pending-approval";
    public const string Applied = "applied";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
    public const string Failed = "failed";
}

public static class RetentionOutcomes
{
    public const string Open = "open";
    public const string Accepted = "accepted";
    public const string Declined = "declined";
    public const string Stayed = "stayed";
    public const string Left = "left";

    public static readonly string[] All = [Open, Accepted, Declined, Stayed, Left];
}

/// <summary>
/// An offer made to keep a customer, its approval (D16: discounts over the limit need a second person; nobody approves
/// their own) and what happened. Never deleted.
/// </summary>
public sealed class RetentionOffer
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AccountId { get; set; }

    public string Kind { get; set; } = RetentionOfferKinds.PercentOff;

    public decimal? PercentOff { get; set; }

    public int? Months { get; set; }

    public int? GraceDays { get; set; }

    public int? Credits { get; set; }

    /// <summary>What the offer is worth, cents ex GST (discount: MRR × percent × months; credits: credits × value each).</summary>
    public long ValueCents { get; set; }

    public string Reason { get; set; } = "";

    public string Status { get; set; } = RetentionOfferStatuses.PendingApproval;

    /// <summary>The permission the approver needs, when approval is needed (billing.prices:edit or billing.accounts:edit).</summary>
    public string? ApproverPermission { get; set; }

    /// <summary>Why it needs approval, in plain words.</summary>
    public string? ApprovalReason { get; set; }

    public string Outcome { get; set; } = RetentionOutcomes.Open;

    public string? OutcomeNote { get; set; }

    public DateTime? OutcomeUtc { get; set; }

    public string RequestedById { get; set; } = "";

    public string RequestedByName { get; set; } = "";

    public string? DecidedById { get; set; }

    public string? DecidedByName { get; set; }

    public DateTime? DecidedUtc { get; set; }

    public string? DecisionNote { get; set; }

    public DateTime? AppliedUtc { get; set; }

    /// <summary>What applying did, in plain words (or why it failed).</summary>
    public string? Result { get; set; }

    public string? StripeCouponId { get; set; }

    /// <summary>Sent to Kavanii with a credit grant so a retry adds the credits once.</summary>
    public string? Reference { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public sealed class RetentionSignalConfiguration : IEntityTypeConfiguration<RetentionSignal>
{
    public void Configure(EntityTypeBuilder<RetentionSignal> e)
    {
        e.ToTable("RetentionSignal");
        e.HasKey(x => x.AccountId);
        e.Property(x => x.Band).HasMaxLength(10).IsRequired();
        e.Property(x => x.Reasons).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Actions).HasMaxLength(2000).IsRequired();
        e.Property(x => x.SuggestedOffer).HasMaxLength(20);
        e.Property(x => x.CancellationReason).HasMaxLength(30);
        e.HasIndex(x => x.Score);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RetentionUsageReadingConfiguration : IEntityTypeConfiguration<RetentionUsageReading>
{
    public void Configure(EntityTypeBuilder<RetentionUsageReading> e)
    {
        e.ToTable("RetentionUsageReading");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.AccountId, x.Utc });
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RetentionOfferConfiguration : IEntityTypeConfiguration<RetentionOffer>
{
    public void Configure(EntityTypeBuilder<RetentionOffer> e)
    {
        e.ToTable("RetentionOffer");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.PercentOff).HasPrecision(5, 2);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ApproverPermission).HasMaxLength(60);
        e.Property(x => x.ApprovalReason).HasMaxLength(300);
        e.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
        e.Property(x => x.OutcomeNote).HasMaxLength(500);
        e.Property(x => x.RequestedById).HasMaxLength(64).IsRequired();
        e.Property(x => x.RequestedByName).HasMaxLength(200).IsRequired();
        e.Property(x => x.DecidedById).HasMaxLength(64);
        e.Property(x => x.DecidedByName).HasMaxLength(200);
        e.Property(x => x.DecisionNote).HasMaxLength(500);
        e.Property(x => x.Result).HasMaxLength(500);
        e.Property(x => x.StripeCouponId).HasMaxLength(100);
        e.Property(x => x.Reference).HasMaxLength(80);
        e.HasIndex(x => x.Reference).IsUnique();
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
        e.HasIndex(x => x.Status);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
