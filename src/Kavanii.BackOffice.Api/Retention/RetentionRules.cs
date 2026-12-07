using System.Globalization;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Api.Retention;

/// <summary>Everything the risk score reads about one paying customer.</summary>
public sealed record RetentionInputs(
    string Status,
    bool CancelAtPeriodEnd,
    DateTime? CurrentPeriodEndUtc,
    DateTime? GraceEndsUtc,
    string? CancellationReason,
    int PaymentFailures180Days,
    bool GraceOrSuspendedLastYear,
    bool Downgraded90Days,
    int? SmsLast30Days,
    int? PreviousSmsLast30Days,
    int? ActiveStaff,
    int? PreviousActiveStaff,
    int Tickets90Days,
    int Severe90Days,
    DateTime? LastActiveUtc,
    DateTime? LegacyPriceUntilUtc);

/// <summary>One reason the score went up: a short code, plain words and the points it added.</summary>
public sealed record RetentionReason(string Code, string Label, int Points);

public sealed record RetentionScore(int Score, string Band, IReadOnlyList<RetentionReason> Reasons,
    IReadOnlyList<string> Actions, string? SuggestedOffer);

/// <summary>
/// Churn risk, 0 to 100, from plain rules so anyone can see why: each warning sign adds points (capped at 100). 60 and
/// over is high risk, 30 to 59 some risk, under 30 low. The opposite way round to customer health (where 100 is good)
/// because it answers a different question: who might leave, and why.
/// </summary>
public static class RetentionRules
{
    public const int CancellationPoints = 50;
    public const int GracePoints = 35;
    public const int PastDuePoints = 25;
    public const int RepeatedFailuresPoints = 15;   // 2 or more failed payments in 180 days
    public const int OneFailurePoints = 8;
    public const int GraceHistoryPoints = 10;        // last days to pay or suspended in the past year (not now)
    public const int DowngradePoints = 15;           // moved to a cheaper plan in 90 days
    public const int BigUsageDropPoints = 20;        // texts down by half or more
    public const int UsageDropPoints = 10;           // texts down by a quarter or more
    public const int FewerStaffPoints = 10;          // fewer active staff
    public const int ManyTicketsPoints = 10;         // 6 or more in 90 days
    public const int SomeTicketsPoints = 5;          // 3 to 5
    public const int SevereTicketPoints = 5;         // each S1/S2, up to 10
    public const int QuietTwoWeeksPoints = 15;
    public const int QuietWeekPoints = 5;
    public const int LegacyEndingPoints = 10;        // legacy price ends within 60 days

    /// <summary>Usage is compared with the newest reading at least this many days older (a month apart).</summary>
    public const int UsageCompareDays = 28;

    /// <summary>Usage readings are kept this long.</summary>
    public const int UsageKeepDays = 120;

    /// <summary>Below this many texts a month, a drop says little.</summary>
    public const int MinTextsToCompare = 20;

    public static RetentionScore Score(RetentionInputs s, DateTime now)
    {
        var reasons = new List<RetentionReason>();
        var actions = new List<string>();
        string? offer = null;

        if (s.Status == BillingStatuses.CancellationScheduled || s.CancelAtPeriodEnd)
        {
            var when = s.CurrentPeriodEndUtc is { } end ? $" for {Date(end)}" : "";
            var why = s.CancellationReason is null ? "" : $" ({CancellationReasons.Label(s.CancellationReason).ToLowerInvariant()})";
            reasons.Add(new("cancellation", $"Cancellation scheduled{when}{why}", CancellationPoints));
            actions.Add($"Call the owner{(s.CurrentPeriodEndUtc is { } e2 ? $" before {Date(e2)}" : "")} to understand why.");
            switch (s.CancellationReason)
            {
                case CancellationReasons.TooExpensive:
                    actions.Add("Offer a smaller plan or a time-limited discount.");
                    offer = RetentionOfferKinds.PercentOff;
                    break;
                case CancellationReasons.MissingFeatures:
                    actions.Add("Find out what's missing and tell them what's coming soon.");
                    break;
                case CancellationReasons.Switching:
                    actions.Add("Ask what the other product does better and offer a walkthrough of Kavanii.");
                    offer = RetentionOfferKinds.PercentOff;
                    break;
                case CancellationReasons.Closing:
                    actions.Add("No offer needed. Make sure they know how to export their records before they go.");
                    break;
                case CancellationReasons.NotUsing:
                    actions.Add("Offer a free set-up session; free AI credits can help them try more features.");
                    offer = RetentionOfferKinds.FreeCredits;
                    break;
            }
        }

        if (s.Status == BillingStatuses.GracePeriod)
        {
            var graceNote = s.GraceEndsUtc is { } g ? $" (suspended on {Date(g)} if not paid)" : "";
            reasons.Add(new("grace", $"In the last days to pay{graceNote}", GracePoints));
            actions.Add("Ask Billing to call about the payment. More time to pay can help if they're waiting on funds.");
            offer ??= RetentionOfferKinds.ExtendedGrace;
        }
        else if (s.Status == BillingStatuses.PastDue)
        {
            reasons.Add(new("past-due", "A payment failed and Stripe is retrying", PastDuePoints));
            actions.Add("Ask Billing to check the card or direct debit details with them.");
        }

        if (s.PaymentFailures180Days >= 2)
            reasons.Add(new("failures", $"{s.PaymentFailures180Days} failed payments in 180 days", RepeatedFailuresPoints));
        else if (s.PaymentFailures180Days == 1 && !BillingStatuses.IsOverdue(s.Status))
            reasons.Add(new("failures", "A failed payment in the last 180 days", OneFailurePoints));

        if (s.GraceOrSuspendedLastYear && s.Status != BillingStatuses.GracePeriod)
            reasons.Add(new("grace-history", "Reached the last days to pay, or was suspended, in the past year", GraceHistoryPoints));

        if (s.Downgraded90Days)
        {
            reasons.Add(new("downgrade", "Moved to a smaller plan in the last 90 days", DowngradePoints));
            actions.Add("Check the smaller plan still fits how they work.");
        }

        if (s.SmsLast30Days is { } texts && s.PreviousSmsLast30Days is { } before && before >= MinTextsToCompare)
        {
            var drop = (before - texts) * 100 / before;
            if (drop >= 50)
                reasons.Add(new("usage", $"Texts sent fell by {drop}% ({before} to {texts} a month)", BigUsageDropPoints));
            else if (drop >= 25)
                reasons.Add(new("usage", $"Texts sent fell by {drop}% ({before} to {texts} a month)", UsageDropPoints));
            if (drop >= 25)
            {
                actions.Add("Check in: they're using Kavanii less. Offer training on the features they've stopped using.");
                offer ??= RetentionOfferKinds.FreeCredits;
            }
        }
        if (s.ActiveStaff is { } staff && s.PreviousActiveStaff is { } staffBefore && staff < staffBefore)
            reasons.Add(new("staff", $"Active staff went from {staffBefore} to {staff}", FewerStaffPoints));

        if (s.Tickets90Days >= 6) reasons.Add(new("tickets", $"{s.Tickets90Days} support tickets in 90 days", ManyTicketsPoints));
        else if (s.Tickets90Days >= 3) reasons.Add(new("tickets", $"{s.Tickets90Days} support tickets in 90 days", SomeTicketsPoints));
        if (s.Severe90Days > 0)
            reasons.Add(new("severe-tickets",
                $"{s.Severe90Days} serious (S1 or S2) {(s.Severe90Days == 1 ? "ticket" : "tickets")} in 90 days",
                Math.Min(2, s.Severe90Days) * SevereTicketPoints));
        if (s.Tickets90Days >= 3 || s.Severe90Days > 0)
            actions.Add("Review their recent tickets with Support and fix anything that keeps coming back.");

        if (s.LastActiveUtc is { } seen)
        {
            var quiet = (int)Math.Floor((now - seen).TotalDays);
            if (quiet > 14) reasons.Add(new("quiet", $"No one has used Kavanii for {quiet} days", QuietTwoWeeksPoints));
            else if (quiet > 7) reasons.Add(new("quiet", $"No one has used Kavanii for {quiet} days", QuietWeekPoints));
            if (quiet > 7) actions.Add("Check in: they've gone quiet.");
        }

        if (s.LegacyPriceUntilUtc is { } until && until > now && until - now <= TimeSpan.FromDays(60))
        {
            reasons.Add(new("price-rise", $"Their legacy price ends {Date(until)}, so their price goes up", LegacyEndingPoints));
            actions.Add("Tell them about the price change early and check their plan still fits.");
        }

        var score = Math.Clamp(reasons.Sum(r => r.Points), 0, 100);
        if (actions.Count == 0) actions.Add("Nothing needed now.");
        return new RetentionScore(score, RetentionBands.For(score), reasons, actions.Distinct().ToList(), offer);
    }

    public static string Date(DateTime utc) => utc.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string EncodeReasons(IEnumerable<RetentionReason> reasons) =>
        Cut(string.Join("\n", reasons.Select(r => $"{r.Code}|{r.Label.Replace('|', '/').Replace('\n', ' ')}|{r.Points}")), 2000);

    public static List<RetentionReason> DecodeReasons(string? stored) =>
        (stored ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('|'))
            .Where(p => p.Length == 3 && int.TryParse(p[2], out _))
            .Select(p => new RetentionReason(p[0], p[1], int.Parse(p[2], CultureInfo.InvariantCulture)))
            .ToList();

    public static string Cut(string s, int max) => s.Length <= max ? s : s[..max];
}
