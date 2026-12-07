namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// One practice's usage on one Sydney calendar day, as Kavanii's usage feed reports it (contract 10). One row per practice
/// and day: pulling the same day again replaces the figures, never adds to them. No patient data.
/// </summary>
public sealed class PracticeUsageDay
{
    public long Id { get; set; }

    public Guid PracticeId { get; set; }

    public DateOnly Date { get; set; }

    public int SmsSent { get; set; }

    /// <summary>Phone minutes (AI receptionist calls). Paid with AI credits (D4), shown on its own.</summary>
    public decimal PhoneMinutes { get; set; }

    /// <summary>Telehealth video call minutes. Paid with AI credits (D4), shown on its own.</summary>
    public decimal VideoMinutes { get; set; }

    public long SmsUsed { get; set; }
    public long SmsPurchased { get; set; }
    public long SmsAutoTopUp { get; set; }
    public long SmsPromotion { get; set; }
    public long SmsAdjustment { get; set; }
    public long SmsRefunded { get; set; }
    public long SmsClosingBalance { get; set; }

    public long AiUsed { get; set; }
    public long AiPurchased { get; set; }
    public long AiAutoTopUp { get; set; }
    public long AiPromotion { get; set; }
    public long AiAdjustment { get; set; }
    public long AiRefunded { get; set; }
    public long AiClosingBalance { get; set; }

    public long AiNotes { get; set; }
    public long AiDictation { get; set; }
    public long AiReceptionist { get; set; }
    public long AiTelehealthVideo { get; set; }
    public long AiCopilot { get; set; }
    public long AiOther { get; set; }

    /// <summary>Credit purchases paid that day (both credit types).</summary>
    public int Purchases { get; set; }
    public long PurchaseSubtotalCents { get; set; }
    public long PurchaseGstCents { get; set; }
    public long PurchaseTotalCents { get; set; }
    /// <summary>Money refunded on credit purchases that day, including GST.</summary>
    public long PurchaseRefundedCents { get; set; }

    public DateTime PulledUtc { get; set; }
}

/// <summary>
/// What Kavanii pays for one unit of something, from <see cref="EffectiveFrom"/> until a later row for the same key. Never
/// edited: a new price is a new row with a later date, so past margins stay explained.
/// </summary>
public sealed class UnitCost
{
    public long Id { get; set; }

    /// <summary>One of <see cref="UnitCostKeys"/>.</summary>
    public string Key { get; set; } = "";

    /// <summary>Cents per unit, or a percent for <see cref="UnitCostKeys.StripePercent"/>.</summary>
    public decimal Value { get; set; }

    public DateOnly EffectiveFrom { get; set; }

    public string? Note { get; set; }

    public string? CreatedBy { get; set; }

    public DateTime CreatedUtc { get; set; }
}

public static class UnitCostKeys
{
    public const string Sms = "sms";
    public const string AiNotes = "ai.notes";
    public const string AiDictation = "ai.dictation";
    public const string AiReceptionist = "ai.receptionist";
    public const string AiTelehealthVideo = "ai.telehealthVideo";
    public const string AiCopilot = "ai.copilot";
    public const string AiOther = "ai.other";
    public const string PhoneMinute = "phone.minute";
    public const string VideoMinute = "video.minute";
    public const string StripePercent = "stripe.percent";
    public const string StripeFixed = "stripe.fixed";

    /// <summary>Every key, with a plain label and what the value is per.</summary>
    public static readonly IReadOnlyList<(string Key, string Label, string Unit)> All =
    [
        (Sms, "Burst SMS", "cents per SMS credit"),
        (AiNotes, "AI notes and drafts (Bedrock)", "cents per AI credit"),
        (AiDictation, "AI dictation and transcription (Bedrock)", "cents per AI credit"),
        (AiReceptionist, "AI receptionist (Bedrock)", "cents per AI credit"),
        (AiTelehealthVideo, "Telehealth video AI credits", "cents per AI credit"),
        (AiCopilot, "Kavanii IQ (Bedrock)", "cents per AI credit"),
        (AiOther, "Other AI (Bedrock)", "cents per AI credit"),
        (PhoneMinute, "Amazon Connect", "cents per phone minute"),
        (VideoMinute, "Amazon Chime", "cents per video minute"),
        (StripePercent, "Stripe fee", "percent of each charge"),
        (StripeFixed, "Stripe fee", "cents per charge"),
    ];

    public static bool IsKnown(string? key) => All.Any(k => k.Key == key);
}

/// <summary>
/// A credit notice the Back Office decided on (D17): one row per practice, credit type, cycle and threshold, so each
/// threshold is told at most once a cycle. A cycle starts at the practice's last credit addition.
/// </summary>
public sealed class CreditNotice
{
    public long Id { get; set; }

    public Guid PracticeId { get; set; }

    /// <summary>sms or ai.</summary>
    public string CreditType { get; set; } = "";

    public string CycleReference { get; set; } = "";

    /// <summary>50, 75, 90 or 100.</summary>
    public int Threshold { get; set; }

    /// <summary>Sent to Kavanii as noticeId: the same for a retry, so Kavanii never sends it twice.</summary>
    public string NoticeId { get; set; } = "";

    /// <summary>One of <see cref="CreditNoticeStatuses"/>.</summary>
    public string Status { get; set; } = CreditNoticeStatuses.Failed;

    public long Balance { get; set; }

    public long CycleStartBalance { get; set; }

    public int Attempts { get; set; }

    /// <summary>What Kavanii reported, for example "bell sent 2, email sent 2". Never the message text.</summary>
    public string? DeliverySummary { get; set; }

    public string? LastError { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? SentUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class CreditNoticeStatuses
{
    public const string Sent = "sent";
    /// <summary>Kavanii took it but some deliveries failed: sent again next run (Kavanii retries only the failed ones).</summary>
    public const string PartlySent = "partly_sent";
    public const string Failed = "failed";
    /// <summary>A lower threshold passed at the same time as a higher one: never sent this cycle.</summary>
    public const string Covered = "covered";
    /// <summary>Tried too many times; left for staff to look at.</summary>
    public const string GaveUp = "gave_up";
}
