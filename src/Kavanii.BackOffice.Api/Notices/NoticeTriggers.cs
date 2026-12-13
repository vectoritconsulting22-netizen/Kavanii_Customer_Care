using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Notices;

/// <summary>A trigger as shipped: what it means and its starting rule and wording.</summary>
public sealed record NoticeTriggerInfo(
    string Key,
    string Name,
    string When,
    string Severity,
    string Channels,
    bool Enabled,
    int? Days,
    string Title,
    string Message,
    string? DaysLabel = null,
    bool Manual = false,
    bool MoneyRelated = false);

/// <summary>
/// Every billing notice trigger. The Back Office is the only sender of trial, payment and suspension notices (Platform
/// Owner, 7 Dec 2026): Kavanii's SubscriptionNoticeRunner only keeps statuses up to date when a Back Office is connected.
/// Credits-low notices are Phase 5. There is no location notice: the price depends only on practitioners.
/// </summary>
public static class NoticeTriggers
{
    public const string DefaultLink = "/settings/subscription";

    public const string TrialEnding7 = "trial_ending_7";
    public const string TrialEnding3 = "trial_ending_3";
    public const string TrialEnding1 = "trial_ending_1";
    public const string TrialEnding0 = "trial_ending_0";
    public const string TrialEnded = "trial_ended";
    public const string PaymentFailed = "payment_failed";
    public const string PaymentOverdue = "payment_overdue";
    public const string GraceEnding = "grace_ending";
    public const string Suspended = "suspended";
    public const string RenewalReminder = "renewal_reminder";

    /// <summary>Billing & subscription (RD 8.3, 2026-12-08): before any paid plan renews, monthly or yearly.</summary>
    public const string RenewalSoonFirst = "renewal_soon_first";

    public const string RenewalSoonSecond = "renewal_soon_second";

    /// <summary>The renewal steps; each rule's Days says how many days before renewal it goes (7 and 3 to start with).</summary>
    public static readonly string[] RenewalSteps = [RenewalSoonFirst, RenewalSoonSecond];
    public const string CardExpiring = "card_expiring";
    public const string CardUpdateRequest = "card_update_request";
    public const string CancellationScheduled = "cancellation_scheduled";
    public const string CancellationConfirmed = "cancellation_confirmed";
    public const string Reactivated = "reactivated";
    public const string PriceChange = "price_change";

    /// <summary>Referral program (D8): a practice joined with this practice's referral link or code.</summary>
    public const string ReferralJoined = "referral_joined";

    /// <summary>Referral program (D8): the referrer's discount is on its next invoice.</summary>
    public const string ReferralRewarded = "referral_rewarded";

    /// <summary>Trial reminder steps, by days left.</summary>
    public static readonly (string Trigger, int DaysLeft)[] TrialSteps =
        [(TrialEnding7, 7), (TrialEnding3, 3), (TrialEnding1, 1), (TrialEnding0, 0)];

    private const string Pay = "Please check your card or bank details in Kavanii: Settings, Subscription.";

    public static readonly NoticeTriggerInfo[] All =
    [
        new(TrialEnding7, "Trial ends in 7 days", "7 days before a trial ends, when no plan has been chosen.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your trial ends in 7 days",
            "Your Kavanii trial ends on {date}. Choose a plan to keep using Kavanii without a break."),
        new(TrialEnding3, "Trial ends in 3 days", "3 days before a trial ends, when no plan has been chosen.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your trial ends in 3 days",
            "Your Kavanii trial ends on {date}. Choose a plan to keep using Kavanii without a break."),
        new(TrialEnding1, "Trial ends tomorrow", "The day before a trial ends, when no plan has been chosen.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "Your trial ends tomorrow",
            "Your Kavanii trial ends on {date}. Choose a plan today to keep working without a break."),
        new(TrialEnding0, "Trial ends today", "The day a trial ends, when no plan has been chosen.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "Your trial ends today",
            "Your Kavanii trial ends today. Choose a plan now to keep working without a break."),
        new(TrialEnded, "Trial ended", "When a trial ends without a plan.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "Your trial has ended",
            "Your Kavanii trial ended on {date}. Choose a plan to start working again. Your records are safe."),
        new(PaymentFailed, "Payment failed", "When a payment fails and Stripe starts trying again.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "We couldn't take your payment",
            "Your payment of {amount} didn't go through. We'll try again soon. " + Pay, MoneyRelated: true),
        new(PaymentOverdue, "Invoice overdue", "The reminder days set under Unpaid invoices (for example 1, 7 and 14 days late), and the Remind button.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "Your invoice is overdue",
            "Your Kavanii invoice for {amount} was due on {date}. Please pay it, or update your card or bank details.",
            MoneyRelated: true),
        new(GraceEnding, "Last days to pay", "This many days before the grace period ends.",
            NoticeSeverities.Critical, "bell,email,sms", true, 2,
            "Pay by {date} to keep using Kavanii",
            "Your Kavanii account is still unpaid. Please pay {amount} by {date}, or Kavanii will be paused.",
            "Days before grace ends", MoneyRelated: true),
        new(Suspended, "Paused for non-payment", "When an account is paused because it wasn't paid.",
            NoticeSeverities.Critical, "bell,email,sms", true, null,
            "Kavanii is paused",
            "Your Kavanii account is paused because it's unpaid. Pay {amount} to start working again. Your records are safe.",
            MoneyRelated: true),
        new(RenewalSoonFirst, "Plan renews soon (first reminder)", "This many days before any paid plan renews.",
            NoticeSeverities.Info, "bell,email", true, 7,
            "Your Kavanii plan renews on {date}",
            "Your {planName} plan renews on {date}. We'll charge {amount} to your card for renewals. Nothing to do if that's fine; to change the card, open Billing & subscription.",
            "Days before renewal", MoneyRelated: true),
        new(RenewalSoonSecond, "Plan renews soon (second reminder)", "This many days before any paid plan renews.",
            NoticeSeverities.Info, "bell,email", true, 3,
            "Your Kavanii plan renews on {date}",
            "Your {planName} plan renews on {date}. We'll charge {amount} to your card for renewals. Nothing to do if that's fine; to change the card, open Billing & subscription.",
            "Days before renewal", MoneyRelated: true),
        new(RenewalReminder, "Yearly plan renews soon", "This many days before a yearly plan renews.",
            NoticeSeverities.Info, "bell,email", true, 14,
            "Your yearly plan renews on {date}",
            "Your {planName} plan renews on {date}. We'll charge {amount}. Nothing to do if that's fine.",
            "Days before renewal", MoneyRelated: true),
        new(CardExpiring, "Card expiring", "This many days before the card on file expires.",
            NoticeSeverities.Warning, "bell,email", true, 30,
            "Your card expires soon",
            "The card you pay Kavanii with expires at the end of {date}. Please add a new card or bank account.",
            "Days before it expires", MoneyRelated: true),
        new(CardUpdateRequest, "New card details asked for", "When staff press Ask for new card details.",
            NoticeSeverities.Warning, "bell,email", true, null,
            "Please update your payment details",
            "We couldn't take your last Kavanii payment, or your card is about to expire. Please update your card or bank details.",
            Manual: true, MoneyRelated: true),
        new(CancellationScheduled, "Cancellation booked", "When a plan is set to end at the end of the paid period.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your plan will end on {date}",
            "You've cancelled your Kavanii plan. You can keep using Kavanii until {date}. Changed your mind? You can undo this before then."),
        new(CancellationConfirmed, "Plan ended", "When a cancelled plan reaches its end date.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your plan has ended",
            "Your Kavanii plan ended on {date}. Your records are safe. Choose a plan any time to start again."),
        new(Reactivated, "Plan active again", "When a practice pays again after a pause, or undoes a cancellation.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your plan is active again",
            "Welcome back. Your Kavanii plan is active again and renews on {date}."),
        new(PriceChange, "Price change", "When a scheduled price change is approved. Goes out by the price change's \"tell customers by\" date.",
            NoticeSeverities.Info, "bell,email", true, null,
            "Your price is changing",
            "From {date}, your {planName} plan will cost {amount} (now {oldAmount}). You don't need to do anything.",
            MoneyRelated: true),
        new(ReferralJoined, "A practice joined with your link", "When a practice joins Kavanii with this practice's referral link or code.",
            NoticeSeverities.Info, "bell,email", true, null,
            "{referredPractice} joined with your link",
            "Thanks for recommending Kavanii. {referredPractice} has joined with your referral link. Once they've paid and stayed {days} days, you'll get {amount} off your next invoice."),
        new(ReferralRewarded, "Referral reward earned", "When a referral reward goes onto this practice's next invoice.",
            NoticeSeverities.Info, "bell,email", true, null,
            "You've earned {amount} off",
            "Thanks for referring {referredPractice}. {amount} comes off your next Kavanii invoice. Refer another practice from Settings, Subscription.",
            MoneyRelated: true),
    ];

    public static NoticeTriggerInfo? Find(string? key) => All.FirstOrDefault(t => t.Key == key);
}

/// <summary>The values a template's placeholders are filled with. Missing ones are left blank.</summary>
public sealed record NoticeValues(string PracticeName, string? PlanName = null, string? Amount = null,
    string? OldAmount = null, string? Date = null, string? Link = null, string? ReferredPractice = null, string? Days = null);

/// <summary>Filling in, checking and naming notices.</summary>
public static partial class NoticeText
{
    public const int MaxTitle = 120;
    public const int MaxMessage = 1000;
    public const int MaxLink = 200;
    public const int MaxNoticeId = 80;

    public static readonly string[] Placeholders =
        ["practiceName", "planName", "amount", "oldAmount", "date", "link", "referredPractice", "days"];

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex Placeholder();

    public static string Fill(string template, NoticeValues v) => Placeholder().Replace(template, m => m.Groups[1].Value switch
    {
        "practiceName" => v.PracticeName,
        "planName" => v.PlanName ?? "Kavanii",
        "amount" => v.Amount ?? "",
        "oldAmount" => v.OldAmount ?? "",
        "date" => v.Date ?? "",
        "link" => v.Link ?? "",
        "referredPractice" => v.ReferredPractice ?? "A practice",
        "days" => v.Days ?? "30",
        _ => m.Value,
    });

    /// <summary>A plain message when the wording or link can't be used, otherwise null.</summary>
    public static string? Check(string? title, string? message, string? link)
    {
        if (string.IsNullOrWhiteSpace(title)) return "Write a title.";
        if (string.IsNullOrWhiteSpace(message)) return "Write the message.";
        if (title.Length > MaxTitle) return $"Keep the title to {MaxTitle} characters.";
        if (message.Length > MaxMessage) return $"Keep the message to {MaxMessage} characters.";
        foreach (Match m in Placeholder().Matches(title + " " + message))
            if (!Placeholders.Contains(m.Groups[1].Value))
                return $"{{{m.Groups[1].Value}}} isn't a placeholder. Use {string.Join(", ", Placeholders.Select(p => "{" + p + "}"))}.";
        if (!IsKavaniiPath(link)) return "The link must be a Kavanii page starting with /, for example /settings/subscription.";
        return null;
    }

    /// <summary>A path inside Kavanii: starts with one /, no scheme, no spaces.</summary>
    public static bool IsKavaniiPath(string? link) =>
        !string.IsNullOrWhiteSpace(link) && link.Length <= MaxLink && link[0] == '/' && !link.StartsWith("//") &&
        !link.Contains("://") && !link.Any(char.IsWhiteSpace) && !link.Contains('\\');

    /// <summary>bo-&lt;trigger&gt;-&lt;account&gt;-&lt;period&gt;; a hash stands in for the period when it would run over 80.</summary>
    public static string NoticeId(string trigger, Guid accountId, string period)
    {
        var id = $"bo-{trigger}-{accountId:N}-{period}";
        if (id.Length <= MaxNoticeId) return id;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(period))).ToLowerInvariant();
        return $"bo-{trigger}-{accountId:N}-{hash}"[..MaxNoticeId];
    }

    public static string Cut(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";

    public static string Day(DateTime value) => value.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-AU"));

    public static string Month(DateTime value) => value.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("en-AU"));

    public static string Money(long cents) => (cents / 100m).ToString("$#,##0.00", CultureInfo.InvariantCulture);

    /// <summary>The words for a template filled with sample values, for previews.</summary>
    public static NoticeValues Sample(string trigger) => new("City Physio", "Up to 5 practitioners",
        trigger == NoticeTriggers.PriceChange ? "$104.50 a month (inc GST)" : "$93.50",
        trigger == NoticeTriggers.PriceChange ? "$93.50 a month (inc GST)" : null,
        trigger == NoticeTriggers.CardExpiring ? "January 2027" : "14 January 2027", NoticeTriggers.DefaultLink,
        "Harbourside Dental", "30");
}
