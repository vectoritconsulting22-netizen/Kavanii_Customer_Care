using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Referrals;

// The practice referral program (approved 13 Dec 2026, decisions D1 to D8): a paying practice shares its code, a new
// practice joins with it and gets money off its first invoice, and once that practice has paid and stayed the set days
// the referrer gets the same off its next invoice. Both rewards are one-off Stripe discounts made through money requests.

/// <summary>A practice's referral code. One per practice, made the first time it is asked for. Never deleted.</summary>
public sealed class ReferralCode
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AccountId { get; set; }

    /// <summary>Short and readable, e.g. HARBOUR-7K2. Unique, stored upper case.</summary>
    public string Code { get; set; } = "";

    /// <summary>Set when the practice stops paying (D4) or staff turn it off. A disabled code can't be used to join.</summary>
    public DateTime? DisabledUtc { get; set; }

    public string? DisabledReason { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>One practice referred by another. Moved along by <see cref="ReferralService.RunAsync"/>.</summary>
public sealed class Referral
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ReferrerAccountId { get; set; }

    /// <summary>The practice that joined. Unique: a practice is referred once.</summary>
    public Guid ReferredAccountId { get; set; }

    public string Code { get; set; } = "";

    /// <summary><see cref="ReferralSources"/>.</summary>
    public string Source { get; set; } = ReferralSources.Staff;

    /// <summary><see cref="ReferralStatuses"/>.</summary>
    public string Status { get; set; } = ReferralStatuses.SignedUp;

    /// <summary>The checks raised (D5), comma separated <see cref="ReferralFlags"/>. Empty when none.</summary>
    public string Flags { get; set; } = "";

    /// <summary>Why it lapsed or was rejected, in plain words.</summary>
    public string? StatusReason { get; set; }

    /// <summary>The referred practice's first paid invoice: the wait for the referrer's reward starts here (D2).</summary>
    public DateTime? FirstPaidUtc { get; set; }

    /// <summary>When the referrer's reward can be given: <see cref="FirstPaidUtc"/> plus the days to wait.</summary>
    public DateTime? QualifiesUtc { get; set; }

    public DateTime? RewardedUtc { get; set; }

    /// <summary>True once a person has looked at the flags and let it go ahead.</summary>
    public bool ReviewApproved { get; set; }

    public string? ReviewedById { get; set; }

    public string? ReviewedByName { get; set; }

    public DateTime? ReviewedUtc { get; set; }

    public string? ReviewNote { get; set; }

    /// <summary>The staff member who linked it by hand, or null for the website and Kavanii.</summary>
    public string? CreatedByName { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Money off for one side of a referral: a one-off Stripe discount made through a money request (D3, D6).</summary>
public sealed class ReferralReward
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ReferralId { get; set; }

    /// <summary>The practice that gets the money off.</summary>
    public Guid AccountId { get; set; }

    /// <summary><see cref="ReferralRewardSides"/>.</summary>
    public string Side { get; set; } = ReferralRewardSides.Referrer;

    /// <summary>Amount off before GST, in cents.</summary>
    public long AmountCents { get; set; }

    /// <summary><see cref="ReferralRewardStatuses"/>.</summary>
    public string Status { get; set; } = ReferralRewardStatuses.Pending;

    public long? MoneyRequestId { get; set; }

    public string? StripeCouponId { get; set; }

    /// <summary>When the discount went onto the live subscription (for its next invoice).</summary>
    public DateTime? AppliedUtc { get; set; }

    /// <summary>When an invoice took the discount.</summary>
    public DateTime? UsedUtc { get; set; }

    public DateTime? ReversedUtc { get; set; }

    public string? ReversedReason { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class ReferralSources
{
    public const string Website = "website";
    public const string Kavanii = "kavanii";
    public const string Staff = "staff";

    public static readonly string[] All = [Website, Kavanii, Staff];

    public static string Label(string source) => source switch
    {
        Website => "Website sign-up",
        Kavanii => "Kavanii sign-up",
        Staff => "Linked by staff",
        _ => source,
    };
}

public static class ReferralStatuses
{
    /// <summary>Linked; the practice hasn't started a trial or paid yet.</summary>
    public const string SignedUp = "signed_up";

    public const string Trial = "trial";

    /// <summary>Paid its first invoice; waiting the set days before the referrer's reward (D2).</summary>
    public const string Waiting = "waiting";

    /// <summary>Qualified, but a check was raised (D5) or the yearly cap reached: a person decides.</summary>
    public const string NeedsReview = "needs_review";

    public const string Rewarded = "rewarded";

    public const string Rejected = "rejected";

    /// <summary>Trial ended, cancelled or refunded in the wait, or the referrer stopped paying.</summary>
    public const string Lapsed = "lapsed";

    public static readonly string[] All = [SignedUp, Trial, Waiting, NeedsReview, Rewarded, Rejected, Lapsed];

    /// <summary>Still moving: the job looks at these.</summary>
    public static readonly string[] Open = [SignedUp, Trial, Waiting, NeedsReview];

    public static bool IsOpen(string status) => Open.Contains(status);

    public static string Label(string status) => status switch
    {
        SignedUp => "Signed up",
        Trial => "On trial",
        Waiting => "Paying, waiting",
        NeedsReview => "Needs review",
        Rewarded => "Rewarded",
        Rejected => "Rejected",
        Lapsed => "Lapsed",
        _ => status,
    };
}

public static class ReferralFlags
{
    public const string SameEmail = "same_email";
    public const string SameDomain = "same_domain";
    public const string SameOrganisation = "same_org";
    public const string AlreadyKnown = "already_known";
    public const string OverCap = "over_cap";

    public static string Label(string flag) => flag switch
    {
        SameEmail => "Same owner email as the referrer",
        SameDomain => "Same email domain as the referrer",
        SameOrganisation => "Same organisation as the referrer",
        AlreadyKnown => "Already a customer, trial or lead in the last 12 months",
        OverCap => "The referrer has reached the yearly cap",
        _ => flag,
    };

    public static string[] Split(string flags) => flags.Split(',', StringSplitOptions.RemoveEmptyEntries);

    public static string Join(IEnumerable<string> flags) => string.Join(',', flags.Distinct());
}

public static class ReferralRewardSides
{
    /// <summary>The practice that shared its code.</summary>
    public const string Referrer = "referrer";

    /// <summary>The practice that joined: its welcome discount on the first invoice.</summary>
    public const string Referred = "referred";

    public static string Label(string side) => side == Referred ? "Welcome discount" : "Referrer reward";
}

public static class ReferralRewardStatuses
{
    /// <summary>The money request is waiting for approval, or didn't go through yet.</summary>
    public const string Pending = "pending";

    /// <summary>The Stripe discount exists and is waiting for an invoice: the first checkout, or the next invoice once
    /// the referrer has no other discount running.</summary>
    public const string Ready = "ready";

    /// <summary>On the live subscription, so it comes off the next invoice.</summary>
    public const string Applied = "applied";

    public const string Used = "used";

    public const string Reversed = "reversed";

    /// <summary>The money request was rejected or cancelled.</summary>
    public const string Rejected = "rejected";

    public static readonly string[] All = [Pending, Ready, Applied, Used, Reversed, Rejected];

    /// <summary>Still to come off an invoice.</summary>
    public static readonly string[] Waiting = [Pending, Ready, Applied];

    public static string Label(string status) => status switch
    {
        Pending => "Waiting for approval",
        Ready => "Waiting for an invoice",
        Applied => "On the next invoice",
        Used => "Used",
        Reversed => "Reversed",
        Rejected => "Not given",
        _ => status,
    };
}

public static class ReferralAuditActions
{
    public const string Link = "referrals.link";
    public const string Approve = "referrals.approve";
    public const string Reject = "referrals.reject";
    public const string Reverse = "referrals.reverse";
    public const string Settings = "referrals.settings";
    public const string Code = "referrals.code";
    public const string Run = "referrals.run";
    public const string Joined = "referrals.joined";
}

internal sealed class ReferralCodeConfiguration : IEntityTypeConfiguration<ReferralCode>
{
    public void Configure(EntityTypeBuilder<ReferralCode> e)
    {
        e.ToTable("ReferralCode");
        e.HasKey(x => x.Id);
        e.Property(x => x.Code).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.Code).IsUnique();
        e.HasIndex(x => x.AccountId).IsUnique();
        e.Property(x => x.DisabledReason).HasMaxLength(300);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReferralConfiguration : IEntityTypeConfiguration<Referral>
{
    public void Configure(EntityTypeBuilder<Referral> e)
    {
        e.ToTable("Referral");
        e.HasKey(x => x.Id);
        e.Property(x => x.Code).HasMaxLength(20).IsRequired();
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Flags).HasMaxLength(200).IsRequired();
        e.Property(x => x.StatusReason).HasMaxLength(500);
        e.Property(x => x.ReviewedById).HasMaxLength(64);
        e.Property(x => x.ReviewedByName).HasMaxLength(200);
        e.Property(x => x.ReviewNote).HasMaxLength(500);
        e.Property(x => x.CreatedByName).HasMaxLength(200);
        e.HasIndex(x => x.ReferredAccountId).IsUnique();
        e.HasIndex(x => new { x.ReferrerAccountId, x.CreatedUtc });
        e.HasIndex(x => x.Status);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.ReferrerAccountId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.ReferredAccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReferralRewardConfiguration : IEntityTypeConfiguration<ReferralReward>
{
    public void Configure(EntityTypeBuilder<ReferralReward> e)
    {
        e.ToTable("ReferralReward");
        e.HasKey(x => x.Id);
        e.Property(x => x.Side).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.StripeCouponId).HasMaxLength(100);
        e.Property(x => x.ReversedReason).HasMaxLength(500);
        e.HasIndex(x => new { x.ReferralId, x.Side }).IsUnique();
        e.HasIndex(x => new { x.AccountId, x.Status });
        e.HasIndex(x => x.MoneyRequestId);
        e.HasOne<Referral>().WithMany().HasForeignKey(x => x.ReferralId).OnDelete(DeleteBehavior.Restrict);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
