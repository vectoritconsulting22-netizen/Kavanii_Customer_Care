using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Billing;

// Phase 2, money operations: Stripe mirror tables, money requests (maker-checker, decision D16) and reminders.

/// <summary>
/// A Stripe invoice as the Back Office last saw it, kept from webhooks and "Refresh from Stripe". With the Zoho
/// <see cref="ImportedInvoice"/> rows it makes the account's one billing history (decision D8). Stripe is the master;
/// staff never edit these rows.
/// </summary>
public sealed class BillingInvoice
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>in_... Unique.</summary>
    public string StripeInvoiceId { get; set; } = "";

    public string? Number { get; set; }

    /// <summary>subscription, credits or one-off (<see cref="InvoiceKinds"/>).</summary>
    public string Kind { get; set; } = InvoiceKinds.Subscription;

    /// <summary>Stripe's status: draft, open, paid, void or uncollectible.</summary>
    public string Status { get; set; } = "open";

    public long AmountExGstCents { get; set; }

    public long GstCents { get; set; }

    public long TotalIncGstCents { get; set; }

    public long AmountPaidCents { get; set; }

    public long AmountRemainingCents { get; set; }

    /// <summary>When Stripe issued (or created) the invoice.</summary>
    public DateTime InvoiceDate { get; set; }

    /// <summary>Only for invoices sent to pay by a date; card and direct debit invoices are due when issued.</summary>
    public DateTime? DueDate { get; set; }

    public DateTime? PaidUtc { get; set; }

    public int AttemptCount { get; set; }

    public DateTime? NextPaymentAttemptUtc { get; set; }

    public string? HostedUrl { get; set; }

    public string? PdfUrl { get; set; }

    public string? ChargeId { get; set; }

    public string? PaymentIntentId { get; set; }

    public string? StripeSubscriptionId { get; set; }

    public string? Description { get; set; }

    public DateTime? LastReminderUtc { get; set; }

    /// <summary>The created time of the newest Stripe event applied to this row, so a late older event is skipped.</summary>
    public DateTime? LastStripeEventUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    /// <summary>The day the invoice counts as due: its due date, or the day it was issued.</summary>
    public DateTime DueOn => DueDate ?? InvoiceDate;
}

public static class InvoiceKinds
{
    public const string Subscription = "subscription";
    public const string Credits = "credits";
    public const string OneOff = "one-off";

    public static readonly string[] All = [Subscription, Credits, OneOff];

    public static string Label(string kind) => kind switch
    {
        Subscription => "Subscription",
        Credits => "Credits",
        OneOff => "One-off charge",
        _ => kind,
    };
}

/// <summary>A refund on a Stripe charge: made here, from a credit note, or in Stripe's dashboard.</summary>
public sealed class BillingRefund
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public long? BillingInvoiceId { get; set; }

    /// <summary>re_..., or "charge:ch_..." for refunds Stripe reported only as a total on the charge. Unique.</summary>
    public string StripeRefundId { get; set; } = "";

    public string? ChargeId { get; set; }

    public string? PaymentIntentId { get; set; }

    public long AmountCents { get; set; }

    /// <summary>Stripe's status: pending, succeeded, failed, canceled or requires_action.</summary>
    public string Status { get; set; } = "pending";

    public string? Reason { get; set; }

    public long? MoneyRequestId { get; set; }

    /// <summary>When Stripe made the refund.</summary>
    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public static bool Counts(string status) => status is not ("failed" or "canceled");
}

/// <summary>A Stripe credit note: it lowers what's owed on an open invoice, or credits or refunds a paid one.</summary>
public sealed class BillingCreditNote
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public long? BillingInvoiceId { get; set; }

    /// <summary>cn_... Unique.</summary>
    public string StripeCreditNoteId { get; set; } = "";

    public string? StripeInvoiceId { get; set; }

    public string? Number { get; set; }

    public long AmountCents { get; set; }

    /// <summary>issued or void.</summary>
    public string Status { get; set; } = "issued";

    /// <summary>reduce, credit or refund (<see cref="CreditNoteModes"/>).</summary>
    public string Mode { get; set; } = CreditNoteModes.Reduce;

    public string? Reason { get; set; }

    public string? RefundId { get; set; }

    public long? MoneyRequestId { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class CreditNoteModes
{
    /// <summary>Open invoice: lowers what's still owed.</summary>
    public const string Reduce = "reduce";

    /// <summary>Paid invoice: the amount goes to the customer's Stripe balance and comes off their next invoice.</summary>
    public const string Credit = "credit";

    /// <summary>Paid invoice: the amount goes back to their card or bank account.</summary>
    public const string Refund = "refund";

    public static readonly string[] All = [Reduce, Credit, Refund];
}

/// <summary>A dispute (chargeback) on a charge. Evidence is handled in Stripe's dashboard.</summary>
public sealed class BillingDispute
{
    public long Id { get; set; }

    /// <summary>Null when no account could be matched to the disputed charge yet.</summary>
    public Guid? AccountId { get; set; }

    public long? BillingInvoiceId { get; set; }

    /// <summary>dp_... (or du_...). Unique.</summary>
    public string StripeDisputeId { get; set; } = "";

    public string? ChargeId { get; set; }

    public string? PaymentIntentId { get; set; }

    public long AmountCents { get; set; }

    public string Reason { get; set; } = "";

    /// <summary>Stripe's status: warning_needs_response, needs_response, under_review, won, lost ...</summary>
    public string Status { get; set; } = "needs_response";

    public DateTime? EvidenceDueUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? ClosedUtc { get; set; }

    public DateTime? LastStripeEventUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class DisputeStatuses
{
    public static readonly string[] Open = ["warning_needs_response", "warning_under_review", "needs_response", "under_review"];

    public static bool IsOpen(string status) => Open.Contains(status);

    public static string Label(string status) => status switch
    {
        "warning_needs_response" or "needs_response" => "Needs a response",
        "warning_under_review" or "under_review" => "Being reviewed",
        "won" => "Won",
        "lost" => "Lost",
        "warning_closed" => "Closed",
        "charge_refunded" => "Refunded",
        _ => status,
    };

    /// <summary>won or lost once closed, otherwise null.</summary>
    public static string? Outcome(string status) => status switch
    {
        "won" or "warning_closed" => "won",
        "lost" => "lost",
        "charge_refunded" => "refunded",
        _ => null,
    };
}

/// <summary>
/// A money action asked for by a staff member: a refund, credit note, one-off charge, credit adjustment or discount.
/// At or under the approval limit it runs straight away; over it, a different staff member must approve it first
/// (decision D16). Never deleted.
/// </summary>
public sealed class MoneyRequest
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary><see cref="MoneyRequestKinds"/>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// What the request is worth, in cents, as the server worked it out: the refund, credit note or charge including GST,
    /// the credits at their set value, or the discount's value over its months. Compared with the approval limit.
    /// </summary>
    public long AmountCents { get; set; }

    /// <summary>One-off charges: the amount before GST that goes on the invoice line.</summary>
    public long? AmountExGstCents { get; set; }

    /// <summary>Credit adjustments: ai or sms.</summary>
    public string? CreditType { get; set; }

    /// <summary>Credit adjustments: credits to add (positive) or take away (negative).</summary>
    public long? Credits { get; set; }

    /// <summary>Discounts.</summary>
    public decimal? PercentOff { get; set; }

    public int? Months { get; set; }

    /// <summary>Refunds and credit notes: the Stripe invoice (in_...).</summary>
    public string? StripeInvoiceId { get; set; }

    /// <summary>Credit notes: reduce, credit or refund.</summary>
    public string? CreditNoteMode { get; set; }

    /// <summary>One-off charges: the invoice line.</summary>
    public string? Description { get; set; }

    /// <summary>One-off charges: charge the saved card or bank account now (true) or email an invoice to pay (false).</summary>
    public bool? ChargeNow { get; set; }

    public string Reason { get; set; } = "";

    /// <summary><see cref="MoneyRequestStatuses"/>.</summary>
    public string Status { get; set; } = MoneyRequestStatuses.PendingApproval;

    /// <summary>True when the amount was over the limit, so a second person had to approve it.</summary>
    public bool NeedsApproval { get; set; }

    public string RequestedById { get; set; } = "";

    public string RequestedByName { get; set; } = "";

    public string? RequestedByEmail { get; set; }

    public DateTime RequestedUtc { get; set; }

    public string? DecidedById { get; set; }

    public string? DecidedByName { get; set; }

    public string? DecidedByEmail { get; set; }

    public DateTime? DecidedUtc { get; set; }

    public string? RejectReason { get; set; }

    /// <summary>What happened, in plain words.</summary>
    public string? Outcome { get; set; }

    /// <summary>The Stripe object (re_, cn_, in_, coupon) or Kavanii reference it made.</summary>
    public string? Reference { get; set; }

    public int Attempts { get; set; }

    public DateTime? LastAttemptUtc { get; set; }

    public DateTime? DoneUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class MoneyRequestKinds
{
    public const string Refund = "refund";
    public const string CreditNote = "credit_note";
    public const string OneOffCharge = "one_off_charge";
    public const string CreditAdjustment = "credit_adjustment";
    public const string Discount = "discount";

    /// <summary>
    /// A referral program reward (D6): a one-off amount off, made by the program itself, never asked for by staff. Not in
    /// <see cref="All"/>, which lists what staff can ask for.
    /// </summary>
    public const string ReferralReward = "referral_reward";

    public static readonly string[] All = [Refund, CreditNote, OneOffCharge, CreditAdjustment, Discount];

    public static string Label(string kind) => kind switch
    {
        Refund => "Refund",
        CreditNote => "Credit note",
        OneOffCharge => "One-off charge",
        CreditAdjustment => "Credit adjustment",
        Discount => "Discount",
        ReferralReward => "Referral reward",
        _ => kind,
    };
}

public static class MoneyRequestStatuses
{
    public const string PendingApproval = "pending_approval";
    public const string Approved = "approved";
    public const string Done = "done";
    public const string Failed = "failed";
    public const string Rejected = "rejected";
    public const string Cancelled = "cancelled";

    public static readonly string[] All = [PendingApproval, Approved, Done, Failed, Rejected, Cancelled];

    public static string Label(string status) => status switch
    {
        PendingApproval => "Waiting for approval",
        Approved => "Approved, sending",
        Done => "Done",
        Failed => "Didn't go through",
        Rejected => "Rejected",
        Cancelled => "Cancelled",
        _ => status,
    };
}

/// <summary>A reminder or "new card details" email sent to a practice about money owed. Every one is recorded.</summary>
public sealed class BillingReminder
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    public long? BillingInvoiceId { get; set; }

    /// <summary>overdue (the daily job), manual or new-card (<see cref="ReminderKinds"/>).</summary>
    public string Kind { get; set; } = ReminderKinds.Overdue;

    /// <summary>For the daily job: the days-overdue step it was for (1, 7, 14 ...).</summary>
    public int? Step { get; set; }

    /// <summary>"inv:{id}:day:{step}" for the daily job, so each step goes once per invoice. Null for manual ones.</summary>
    public string? DedupeKey { get; set; }

    public string? SentTo { get; set; }

    /// <summary>sent or failed.</summary>
    public string Outcome { get; set; } = "sent";

    public string? Error { get; set; }

    public string? SentById { get; set; }

    /// <summary>The staff member, or "Daily reminders".</summary>
    public string? SentByName { get; set; }

    public DateTime SentUtc { get; set; }
}

public static class ReminderKinds
{
    public const string Overdue = "overdue";
    public const string Manual = "manual";
    public const string NewCard = "new-card";
}

internal sealed class BillingInvoiceConfiguration : IEntityTypeConfiguration<BillingInvoice>
{
    public void Configure(EntityTypeBuilder<BillingInvoice> e)
    {
        e.ToTable("BillingInvoice");
        e.HasKey(x => x.Id);
        e.Property(x => x.StripeInvoiceId).HasMaxLength(100).IsRequired();
        e.HasIndex(x => x.StripeInvoiceId).IsUnique();
        e.Property(x => x.Number).HasMaxLength(60);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.HostedUrl).HasMaxLength(500);
        e.Property(x => x.PdfUrl).HasMaxLength(500);
        e.Property(x => x.ChargeId).HasMaxLength(100);
        e.HasIndex(x => x.ChargeId);
        e.Property(x => x.PaymentIntentId).HasMaxLength(100);
        e.HasIndex(x => x.PaymentIntentId);
        e.Property(x => x.StripeSubscriptionId).HasMaxLength(100);
        e.Property(x => x.Description).HasMaxLength(500);
        e.HasIndex(x => new { x.AccountId, x.InvoiceDate });
        e.HasIndex(x => new { x.Status, x.AmountRemainingCents });
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BillingRefundConfiguration : IEntityTypeConfiguration<BillingRefund>
{
    public void Configure(EntityTypeBuilder<BillingRefund> e)
    {
        e.ToTable("BillingRefund");
        e.HasKey(x => x.Id);
        e.Property(x => x.StripeRefundId).HasMaxLength(120).IsRequired();
        e.HasIndex(x => x.StripeRefundId).IsUnique();
        e.Property(x => x.ChargeId).HasMaxLength(100);
        e.HasIndex(x => x.ChargeId);
        e.Property(x => x.PaymentIntentId).HasMaxLength(100);
        e.Property(x => x.Status).HasMaxLength(30).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(500);
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
        e.HasIndex(x => x.BillingInvoiceId);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BillingCreditNoteConfiguration : IEntityTypeConfiguration<BillingCreditNote>
{
    public void Configure(EntityTypeBuilder<BillingCreditNote> e)
    {
        e.ToTable("BillingCreditNote");
        e.HasKey(x => x.Id);
        e.Property(x => x.StripeCreditNoteId).HasMaxLength(100).IsRequired();
        e.HasIndex(x => x.StripeCreditNoteId).IsUnique();
        e.Property(x => x.StripeInvoiceId).HasMaxLength(100);
        e.Property(x => x.Number).HasMaxLength(60);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Mode).HasMaxLength(20).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(500);
        e.Property(x => x.RefundId).HasMaxLength(100);
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
        e.HasIndex(x => x.BillingInvoiceId);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BillingDisputeConfiguration : IEntityTypeConfiguration<BillingDispute>
{
    public void Configure(EntityTypeBuilder<BillingDispute> e)
    {
        e.ToTable("BillingDispute");
        e.HasKey(x => x.Id);
        e.Property(x => x.StripeDisputeId).HasMaxLength(100).IsRequired();
        e.HasIndex(x => x.StripeDisputeId).IsUnique();
        e.Property(x => x.ChargeId).HasMaxLength(100);
        e.Property(x => x.PaymentIntentId).HasMaxLength(100);
        e.Property(x => x.Reason).HasMaxLength(60).IsRequired();
        e.Property(x => x.Status).HasMaxLength(30).IsRequired();
        e.HasIndex(x => x.AccountId);
        e.HasIndex(x => x.Status);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class MoneyRequestConfiguration : IEntityTypeConfiguration<MoneyRequest>
{
    public void Configure(EntityTypeBuilder<MoneyRequest> e)
    {
        e.ToTable("MoneyRequest");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        e.Property(x => x.CreditType).HasMaxLength(10);
        e.Property(x => x.PercentOff).HasPrecision(5, 2);
        e.Property(x => x.StripeInvoiceId).HasMaxLength(100);
        e.Property(x => x.CreditNoteMode).HasMaxLength(20);
        e.Property(x => x.Description).HasMaxLength(200);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.Status).HasMaxLength(30).IsRequired();
        e.Property(x => x.RequestedById).HasMaxLength(64).IsRequired();
        e.Property(x => x.RequestedByName).HasMaxLength(200).IsRequired();
        e.Property(x => x.RequestedByEmail).HasMaxLength(256);
        e.Property(x => x.DecidedById).HasMaxLength(64);
        e.Property(x => x.DecidedByName).HasMaxLength(200);
        e.Property(x => x.DecidedByEmail).HasMaxLength(256);
        e.Property(x => x.RejectReason).HasMaxLength(500);
        e.Property(x => x.Outcome).HasMaxLength(500);
        e.Property(x => x.Reference).HasMaxLength(120);
        e.HasIndex(x => new { x.Status, x.RequestedUtc });
        e.HasIndex(x => new { x.AccountId, x.RequestedUtc });
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class BillingReminderConfiguration : IEntityTypeConfiguration<BillingReminder>
{
    public void Configure(EntityTypeBuilder<BillingReminder> e)
    {
        e.ToTable("BillingReminder");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.DedupeKey).HasMaxLength(80);
        e.HasIndex(x => x.DedupeKey).IsUnique();
        e.Property(x => x.SentTo).HasMaxLength(254);
        e.Property(x => x.Outcome).HasMaxLength(20).IsRequired();
        e.Property(x => x.Error).HasMaxLength(500);
        e.Property(x => x.SentById).HasMaxLength(64);
        e.Property(x => x.SentByName).HasMaxLength(200);
        e.HasIndex(x => new { x.AccountId, x.SentUtc });
        e.HasIndex(x => x.BillingInvoiceId);
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
    }
}
