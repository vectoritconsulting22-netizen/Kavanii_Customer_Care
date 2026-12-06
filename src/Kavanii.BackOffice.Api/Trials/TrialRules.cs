using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Trials;

public static class TrialLanes
{
    public const string Starting = "starting";
    public const string Engaged = "engaged";
    public const string AtRisk = "at-risk";
    public const string Ending = "ending";
    public const string Expired = "expired";
}

public sealed record LikelihoodReason(string Label, int Points);

public sealed record Likelihood(int Score, IReadOnlyList<LikelihoodReason> Reasons);

/// <summary>
/// The trial rules: which lane a trial sits in and how likely it is to convert. Rule-based and transparent on
/// purpose, so sales staff can see exactly why a trial scores what it does.
/// </summary>
public static class TrialRules
{
    /// <summary>The pricing module owns this setting; trials only read it. Whole days, default 14 (decision D2).</summary>
    public const string TrialDaysSetting = "Policy:TrialDays";
    public const int DefaultTrialDays = 14;

    /// <summary>The system makes a "likely to convert" task at or above this score.</summary>
    public const int LikelyThreshold = 70;

    public const int StartingDays = 7;
    public const int EngagedOnboardingPercent = 50;
    public const int EngagedActiveDays = 3;
    public const int AtRiskInactiveDays = 5;
    public const int AtRiskOnboardingPercent = 30;
    public const int EndingDays = 7;
    public const int RecentlyExpiredDays = 30;

    // ---------- Likelihood weights (they add up to 100) ----------

    /// <summary>Everyone who registers starts with this: they chose to try Kavanii.</summary>
    public const int BasePoints = 10;

    /// <summary>Onboarding progress: this many points at 100%, in proportion below that. Not reported = 0.</summary>
    public const int OnboardingPoints = 40;

    /// <summary>Recent activity: used in the last 3 days 25, last 7 days 15, last 14 days 5, otherwise 0.</summary>
    public const int ActiveLast3DaysPoints = 25;
    public const int ActiveLast7DaysPoints = 15;
    public const int ActiveLast14DaysPoints = 5;

    /// <summary>Days left: 7 or more 15 (time to decide), 3 to 6 10, 1 to 2 5, none 0.</summary>
    public const int DaysLeftPlentyPoints = 15;
    public const int DaysLeftSomePoints = 10;
    public const int DaysLeftFewPoints = 5;

    /// <summary>A sales rep is working the trial.</summary>
    public const int RepAssignedPoints = 10;

    public static async Task<int> TrialDaysAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var value = (await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == TrialDaysSetting, ct))?.Value;
        return int.TryParse(value, out var days) && days is > 0 and <= 365 ? days : DefaultTrialDays;
    }

    public static DateTime StartedUtc(BillingAccount a) => a.TrialStartedUtc ?? a.CreatedUtc;

    /// <summary>The trial end, or start + the default trial length when Kavanii never said.</summary>
    public static DateTime EndsUtc(BillingAccount a, int trialDays) => a.TrialEndsUtc ?? StartedUtc(a).AddDays(trialDays);

    /// <summary>Day 1 is the day the trial started.</summary>
    public static int DayNumber(BillingAccount a, DateTime now) => Math.Max(1, (int)Math.Floor((now - StartedUtc(a)).TotalDays) + 1);

    public static int LengthDays(BillingAccount a, int trialDays) =>
        a.TrialEndsUtc is { } ends ? Math.Max(1, (int)Math.Round((ends - StartedUtc(a)).TotalDays)) : trialDays;

    public static int DaysLeft(DateTime ends, DateTime now) => Math.Max(0, (int)Math.Ceiling((ends - now).TotalDays));

    /// <summary>
    /// The lane for a live trial. Ending in 7 days comes first, then Starting (first 7 days), then At risk (no activity
    /// for 5+ days, or under 30% onboarding after day 7; with nothing reported it counts as 0%), then Engaged (50%+ onboarding or active in the last 3 days).
    /// At risk is checked before Engaged so a stalled trial isn't hidden by an old burst of onboarding. A trial that
    /// fits none of them (middling progress, quiet for 3 to 5 days) sits with Engaged.
    /// </summary>
    public static string LaneFor(BillingAccount a, DateTime now, int trialDays)
    {
        var ends = EndsUtc(a, trialDays);
        if (ends - now <= TimeSpan.FromDays(EndingDays)) return TrialLanes.Ending;

        var started = StartedUtc(a);
        if (now - started < TimeSpan.FromDays(StartingDays)) return TrialLanes.Starting;

        // No activity reported isn't the same as inactive, so only a known last-active date counts here. Onboarding
        // nobody has recorded counts as none.
        var quiet = a.LastActiveUtc is { } seen && now - seen >= TimeSpan.FromDays(AtRiskInactiveDays);
        var onboarding = a.OnboardingPercent ?? 0;
        if (quiet || onboarding < AtRiskOnboardingPercent) return TrialLanes.AtRisk;

        return TrialLanes.Engaged;
    }

    /// <summary>Conversion likelihood 0 to 100 and the reasons that make it up (see the weights above).</summary>
    public static Likelihood Score(BillingAccount a, DateTime now, int trialDays)
    {
        var reasons = new List<LikelihoodReason> { new("Registered for a trial", BasePoints) };

        if (a.OnboardingPercent is { } pct)
        {
            var points = (int)Math.Round(OnboardingPoints * Math.Clamp(pct, 0, 100) / 100.0);
            reasons.Add(new($"Onboarding {Math.Clamp(pct, 0, 100)}% done", points));
        }
        else
        {
            reasons.Add(new("Onboarding not reported yet", 0));
        }

        if (a.LastActiveUtc is { } seen)
        {
            var quiet = now - seen;
            reasons.Add(quiet <= TimeSpan.FromDays(3) ? new("Used Kavanii in the last 3 days", ActiveLast3DaysPoints)
                : quiet <= TimeSpan.FromDays(7) ? new("Used Kavanii in the last week", ActiveLast7DaysPoints)
                : quiet <= TimeSpan.FromDays(14) ? new("Used Kavanii in the last fortnight", ActiveLast14DaysPoints)
                : new LikelihoodReason("Not used Kavanii for over 2 weeks", 0));
        }
        else
        {
            reasons.Add(new("No activity reported yet", 0));
        }

        var left = DaysLeft(EndsUtc(a, trialDays), now);
        reasons.Add(left >= 7 ? new($"{left} days left to decide", DaysLeftPlentyPoints)
            : left >= 3 ? new($"{left} days left", DaysLeftSomePoints)
            : left >= 1 ? new($"Only {left} {(left == 1 ? "day" : "days")} left", DaysLeftFewPoints)
            : new LikelihoodReason("Trial has ended", 0));

        reasons.Add(a.SalesRepId is not null
            ? new("A sales rep is working it", RepAssignedPoints)
            : new LikelihoodReason("No sales rep yet", 0));

        return new Likelihood(Math.Clamp(reasons.Sum(r => r.Points), 0, 100), reasons);
    }
}
