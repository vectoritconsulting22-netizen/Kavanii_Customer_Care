using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

/// <summary>What the health score reads about one customer (all already in the database).</summary>
public sealed record HealthSignals(
    string Status,
    bool CancelAtPeriodEnd,
    DateTime? CurrentPeriodEndUtc,
    int Tickets90Days,
    int Severe90Days,
    double? AverageCsat,
    int CsatCount,
    int? OnboardingPercent,
    DateTime? LastActiveUtc,
    DateTime? TrialEndsUtc,
    DateTime? LegacyPriceUntilUtc);

/// <summary>One reason: a negative number of points off 100.</summary>
public sealed record HealthReason(string Label, int Points);

public sealed record HealthScore(int Score, string Band, IReadOnlyList<HealthReason> Reasons, IReadOnlyList<string> Actions);

/// <summary>
/// Customer health, 0 to 100, from plain rules so anyone can see why: everyone starts at 100 and loses points for each
/// warning sign. 70 and over is healthy, 40 to 69 worth watching, under 40 at risk.
/// </summary>
public static class HealthRules
{
    public const int PastDuePoints = -30;
    public const int CancellationPoints = -40;
    public const int ManyTicketsPoints = -15;      // 6 or more in 90 days
    public const int SomeTicketsPoints = -7;       // 3 to 5
    public const int SevereTicketPoints = -8;      // each S1/S2 in 90 days, up to -20
    public const int SevereTicketCap = -20;
    public const int LowCsatPoints = -15;          // average under 3 out of 5
    public const int MiddlingCsatPoints = -5;      // under 4
    public const int OnboardingLowPoints = -20;    // trial under 30%
    public const int OnboardingPartPoints = -8;    // trial under 60%
    public const int OnboardingUnknownPoints = -10;
    public const int QuietTwoWeeksPoints = -25;
    public const int QuietWeekPoints = -10;
    public const int TrialEndingPoints = -10;      // ends within 7 days and onboarding under 60%
    public const int LegacyEndingPoints = -10;     // legacy price ends within 60 days

    public static HealthScore Score(HealthSignals s, DateTime now)
    {
        var reasons = new List<HealthReason>();
        var actions = new List<string>();
        var trial = BillingStatuses.TrialStatuses.Contains(s.Status);

        if (s.CancelAtPeriodEnd)
        {
            var when = s.CurrentPeriodEndUtc is { } end ? $" for {Date(end)}" : "";
            reasons.Add(new($"Cancellation scheduled{when}", CancellationPoints));
            actions.Add($"Call the owner{(s.CurrentPeriodEndUtc is { } e2 ? $" before {Date(e2)}" : "")} to understand why and see if anything would change their mind.");
        }
        if (BillingStatuses.OverdueStatuses.Contains(s.Status))
        {
            reasons.Add(new("A payment failed (past due)", PastDuePoints));
            actions.Add("Ask Billing to chase the failed payment and check the card or direct debit details.");
        }

        if (s.Tickets90Days >= 6) reasons.Add(new($"{s.Tickets90Days} support tickets in 90 days", ManyTicketsPoints));
        else if (s.Tickets90Days >= 3) reasons.Add(new($"{s.Tickets90Days} support tickets in 90 days", SomeTicketsPoints));
        if (s.Severe90Days > 0)
            reasons.Add(new($"{s.Severe90Days} high-severity (S1 or S2) {(s.Severe90Days == 1 ? "ticket" : "tickets")} in 90 days",
                Math.Max(SevereTicketCap, s.Severe90Days * SevereTicketPoints)));
        if (s.Tickets90Days >= 3 || s.Severe90Days > 0)
            actions.Add("Review their recent tickets with Support and look for a problem that keeps coming back.");

        if (s.AverageCsat is { } csat && s.CsatCount > 0)
        {
            var label = string.Create(CultureInfo.InvariantCulture,
                $"Satisfaction averages {csat:0.0} out of 5 ({s.CsatCount} {(s.CsatCount == 1 ? "rating" : "ratings")})");
            if (csat < 3) reasons.Add(new(label, LowCsatPoints));
            else if (csat < 4) reasons.Add(new(label, MiddlingCsatPoints));
            if (csat < 4) actions.Add("Follow up the low satisfaction ratings personally.");
        }

        if (trial)
        {
            if (s.OnboardingPercent is not { } pct) reasons.Add(new("Onboarding not reported", OnboardingUnknownPoints));
            else if (pct < 30) reasons.Add(new($"Onboarding only {pct}% done", OnboardingLowPoints));
            else if (pct < 60) reasons.Add(new($"Onboarding {pct}% done", OnboardingPartPoints));
            if ((s.OnboardingPercent ?? 0) < 60) actions.Add("Offer a short onboarding session to get them set up.");

            if (s.TrialEndsUtc is { } ends && ends > now && ends - now <= TimeSpan.FromDays(7) && (s.OnboardingPercent ?? 0) < 60)
            {
                var days = TrialRules.DaysLeft(ends, now);
                reasons.Add(new($"Trial ends in {days} {(days == 1 ? "day" : "days")}", TrialEndingPoints));
                actions.Add("Call before the trial ends; offer an extension if they need more time.");
            }
        }

        if (s.LastActiveUtc is { } seen)
        {
            var quiet = (int)Math.Floor((now - seen).TotalDays);
            if (quiet > 14) reasons.Add(new($"Hasn't used Kavanii for {quiet} days", QuietTwoWeeksPoints));
            else if (quiet > 7) reasons.Add(new($"Hasn't used Kavanii for {quiet} days", QuietWeekPoints));
            if (quiet > 7) actions.Add("Check in: they've gone quiet.");
        }

        if (!trial && s.LegacyPriceUntilUtc is { } until && until > now && until - now <= TimeSpan.FromDays(60))
        {
            reasons.Add(new($"Legacy price ends {Date(until)}, so their price goes up", LegacyEndingPoints));
            actions.Add("Tell them about the price change early and check their plan still fits.");
        }

        var score = Math.Clamp(100 + reasons.Sum(r => r.Points), 0, 100);
        if (reasons.Count == 0) reasons.Add(new("No warning signs", 0));
        if (actions.Count == 0) actions.Add("Nothing needed now.");
        return new HealthScore(score, HealthBands.For(score), reasons, actions.Distinct().ToList());
    }

    public static string Date(DateTime utc) => utc.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}

public sealed record CustomerHealthDto(Guid AccountId, string OrgNumber, string PracticeName, string Status, int Score,
    string Band, int? Change, IReadOnlyList<HealthReason> Reasons, IReadOnlyList<string> Actions);

/// <summary>Loads the signals for every active customer (trial, active, past due) and scores them.</summary>
public sealed class CustomerHealthService(BackOfficeDbContext db)
{
    public static readonly string[] ActiveStatuses = [.. BillingStatuses.TrialStatuses, .. BillingStatuses.PayingStatuses];

    public async Task<List<CustomerHealthDto>> ScoreAllAsync(DateTime now, CancellationToken ct, Guid? onlyAccount = null)
    {
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => ActiveStatuses.Contains(a.Status) && (onlyAccount == null || a.Id == onlyAccount))
            .ToListAsync(ct);
        if (accounts.Count == 0) return [];

        var since = now.AddDays(-90);
        var practiceIds = accounts.Select(a => a.PracticeId).ToList();
        var tickets = await db.SupportTickets.AsNoTracking()
            .Where(t => t.PracticeId != null && practiceIds.Contains(t.PracticeId.Value) && t.CreatedUtc >= since)
            .Select(t => new { PracticeId = t.PracticeId!.Value, t.Severity, t.Status })
            .ToListAsync(ct);
        var csatSince = now.AddDays(-180);
        var csat = await db.SupportTickets.AsNoTracking()
            .Where(t => t.PracticeId != null && practiceIds.Contains(t.PracticeId.Value) && t.CsatScore != null &&
                        t.CsatUtc >= csatSince)
            .Select(t => new { PracticeId = t.PracticeId!.Value, Score = t.CsatScore!.Value })
            .ToListAsync(ct);
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var snapshots = await db.Set<CustomerHealthSnapshot>().AsNoTracking()
            .Where(s => accounts.Select(a => a.Id).Contains(s.AccountId))
            .ToDictionaryAsync(s => s.AccountId, ct);

        var result = new List<CustomerHealthDto>();
        foreach (var a in accounts)
        {
            var mine = tickets.Where(t => t.PracticeId == a.PracticeId && t.Status != TicketStatuses.Duplicate && t.Status != TicketStatuses.Junk).ToList();
            var ratings = csat.Where(c => c.PracticeId == a.PracticeId).Select(c => c.Score).ToList();
            var signals = new HealthSignals(a.Status, a.CancelAtPeriodEnd, a.CurrentPeriodEndUtc, mine.Count,
                mine.Count(t => t.Severity is TicketSeverities.S1 or TicketSeverities.S2),
                ratings.Count > 0 ? ratings.Average() : null, ratings.Count, a.OnboardingPercent, a.LastActiveUtc,
                BillingStatuses.TrialStatuses.Contains(a.Status) ? TrialRules.EndsUtc(a, trialDays) : a.TrialEndsUtc,
                a.LegacyPriceUntilUtc);
            var score = HealthRules.Score(signals, now);
            int? change = snapshots.TryGetValue(a.Id, out var snap) ? score.Score - snap.Score : null;
            result.Add(new CustomerHealthDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName, a.Status, score.Score,
                score.Band, change, score.Reasons, score.Actions));
        }
        return result.OrderBy(r => r.Score).ThenBy(r => r.PracticeName).ToList();
    }
}
