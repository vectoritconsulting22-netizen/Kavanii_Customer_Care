using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Trials;

/// <summary>
/// Onboarding progress from what Kavanii reports about the practice (business data only: counts, never patients).
/// Each step is a fact Kavanii holds; the percentage is the share of steps done.
/// </summary>
public static class TrialOnboarding
{
    public sealed record Step(string Key, string Label, bool Done);

    public static List<Step> Steps(KavaniiPracticeSummary summary, KavaniiPracticeOwners? owners) =>
    [
        new("signed-in", "An owner has signed in", owners?.Owners.Any(o => o.LastLoginUtc is not null) == true),
        new("practitioner", "A practitioner is set up", summary.ActivePractitioners > 0),
        new("location", "A location is set up", summary.Locations > 0),
        new("team", "Another team member is added", summary.ActiveStaff + summary.ActivePractitioners > 1),
        new("reminders", "Appointment SMS reminders are being sent", summary.SmsSentLast30Days > 0),
    ];

    /// <summary>Every step, for showing which are done from the stored keys.</summary>
    public static readonly (string Key, string Label)[] All =
    [
        ("signed-in", "An owner has signed in"), ("practitioner", "A practitioner is set up"),
        ("location", "A location is set up"), ("team", "Another team member is added"),
        ("reminders", "Appointment SMS reminders are being sent"),
    ];

    public static int Percent(IReadOnlyList<Step> steps) =>
        steps.Count == 0 ? 0 : (int)Math.Round(steps.Count(s => s.Done) * 100.0 / steps.Count);

    /// <summary>The latest owner sign-in Kavanii reports (null when none).</summary>
    public static DateTime? LastActive(KavaniiPracticeOwners? owners) =>
        owners?.Owners.Select(o => o.LastLoginUtc).Where(t => t is not null)
            .Select(t => t!.Value.Kind == DateTimeKind.Local ? t.Value.ToUniversalTime() : DateTime.SpecifyKind(t.Value, DateTimeKind.Utc))
            .DefaultIfEmpty().Max() is { } max && max != default ? max : null;
}

public sealed record TrialActivityResult(int Checked, int Updated, int Failed);

/// <summary>
/// Pulls onboarding progress and last-active for trials (and recently expired trials) from Kavanii. Runs hourly from
/// the billing background service, and on demand from a trial. Replaces staff-typed values only with Kavanii's.
/// </summary>
public sealed class TrialActivitySync(BackOfficeDbContext db, KavaniiServiceClient kavanii, BillingService billing,
    TimeProvider clock, ILogger<TrialActivitySync> logger)
{
    public const int MaxPerRun = 200;

    public async Task<TrialActivityResult> RunAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return new(0, 0, 0);
        var now = clock.GetUtcNow().UtcDateTime;
        var recent = now.AddDays(-30);
        var accounts = await db.BillingAccounts
            .Where(a => BillingStatuses.TrialStatuses.Contains(a.Status) ||
                        (a.Status == BillingStatuses.TrialExpired && a.TrialEndsUtc != null && a.TrialEndsUtc >= recent))
            .OrderBy(a => a.ActivitySyncedUtc ?? DateTime.MinValue).Take(MaxPerRun).ToListAsync(ct);
        int updated = 0, failed = 0;
        foreach (var a in accounts)
        {
            var result = await SyncAsync(a, now, ct);
            if (result is null) failed++;
            else if (result.Value) updated++;
        }
        await db.SaveChangesAsync(ct);
        return new(accounts.Count, updated, failed);
    }

    /// <summary>Refreshes one account. Null when Kavanii couldn't answer; true when something changed. Doesn't save.</summary>
    public async Task<bool?> SyncAsync(BillingAccount a, DateTime now, CancellationToken ct)
    {
        KavaniiPracticeSummary? summary;
        try
        {
            summary = await kavanii.GetPracticeSummaryAsync(a.PracticeId, ct);
        }
        catch (KavaniiServiceException e)
        {
            logger.LogInformation("Couldn't read Kavanii activity for practice {PracticeId}: {Error}", a.PracticeId, e.Message);
            return null;
        }
        if (summary is null) return null;
        // The owners (last sign-in) need the access.reset scope. Without it (403) or on any other failure the rest still runs:
        // the owner's confirmation comes from the summary, so a trial still starts when they confirm.
        KavaniiPracticeOwners? owners = null;
        try
        {
            owners = await kavanii.GetPracticeOwnersAsync(a.PracticeId, ct);
        }
        catch (KavaniiServiceException e)
        {
            if (e.Status == System.Net.HttpStatusCode.Forbidden)
                logger.LogWarning("Kavanii refused the owners of practice {PracticeId} (403): add the access.reset scope to the Back Office's "
                                  + "client on Kavanii (ServiceApi:Clients:backoffice:Scopes). Last sign-in isn't updated until then.", a.PracticeId);
            else
                logger.LogInformation("Couldn't read the owners of practice {PracticeId}: {Error}", a.PracticeId, e.Message);
        }
        var steps = TrialOnboarding.Steps(summary, owners);
        var pct = TrialOnboarding.Percent(steps);
        var done = string.Join(",", steps.Where(s => s.Done).Select(s => s.Key));
        var last = TrialOnboarding.LastActive(owners);
        var changed = a.OnboardingPercent != pct || a.OnboardingSteps != done ||
                      (last is not null && (a.LastActiveUtc is null || last > a.LastActiveUtc));
        a.OnboardingPercent = pct;
        a.OnboardingSteps = done;
        // The first time every step is done: the trial is activated (strategy KPI: 60% within 7 days of starting).
        if (a.ActivatedUtc is null && steps.Count > 0 && steps.All(s => s.Done))
        {
            a.ActivatedUtc = now;
            changed = true;
        }
        if (last is not null && (a.LastActiveUtc is null || last > a.LastActiveUtc)) a.LastActiveUtc = last;
        a.ActivitySyncedUtc = now;
        // The owner has confirmed their email (contract 7.5): the trial proper starts.
        if (a.Status == BillingStatuses.PendingActivation && summary.OwnerActivated == true)
        {
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii);
            billing.SetStatus(a, BillingStatuses.Trial, "The owner confirmed their email.");
            await billing.EnqueuePushAsync(a, ct);
            changed = true;
        }
        // The plan follows the practitioners set up in Kavanii; Kavanii is told the new plan and places.
        if (await Billing.PlanAlignment.AlignAsync(db, a, summary, ct))
        {
            // Automatic, not the practice's choice: the practice's history doesn't show it as a plan they chose.
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.System, null,
                $"{Billing.PlanAlignment.Reason} to {a.KavaniiPractitioners} practitioner{(a.KavaniiPractitioners == 1 ? "" : "s")} in Kavanii.");
            await billing.EnqueuePushAsync(a, ct);
            changed = true;
        }
        if (changed) a.UpdatedUtc = now;
        // Trials found before owners were copied across get their registered owners as contacts.
        await Customers.RegisteredContacts.AddOwnersAsync(db, a, summary.Owners, now, ct);
        return changed;
    }
}

/// <summary>Trial states that enrol a practice in a lifecycle email sequence.</summary>
public static class TrialStates
{
    /// <summary>Started in the last 14 days: the welcome sequence.</summary>
    public const string Started = "trial-started";

    /// <summary>Three or more days in and under half set up: the education sequence.</summary>
    public const string LowSetup = "trial-low-setup";

    /// <summary>Ends within 5 days: the expiry reminder.</summary>
    public const string Ending = "trial-ending";

    /// <summary>Ended without paying, in the last 30 days: the conversion sequence.</summary>
    public const string Expired = "trial-expired";

    public static readonly string[] All = [Started, LowSetup, Ending, Expired];

    public static string Label(string state) => state switch
    {
        Started => "Trial started (welcome)",
        LowSetup => "Trial under half set up (education)",
        Ending => "Trial ending within 5 days (expiry reminder)",
        Expired => "Trial ended without paying (conversion)",
        _ => state,
    };

    public const int WelcomeDays = 14;
    public const int LowSetupAfterDays = 3;
    public const int EndingDays = 5;
    public const int ExpiredDays = 30;

    public static bool InState(BillingAccount a, string state, DateTime now)
    {
        var started = a.TrialStartedUtc ?? a.CreatedUtc;
        return state switch
        {
            Started => BillingStatuses.TrialStatuses.Contains(a.Status) && started >= now.AddDays(-WelcomeDays),
            LowSetup => BillingStatuses.TrialStatuses.Contains(a.Status) && started <= now.AddDays(-LowSetupAfterDays) &&
                        (a.OnboardingPercent ?? 0) < 50,
            Ending => BillingStatuses.TrialStatuses.Contains(a.Status) && a.TrialEndsUtc is { } end && end > now && end <= now.AddDays(EndingDays),
            Expired => a.Status == BillingStatuses.TrialExpired && a.TrialEndsUtc is { } ended && ended >= now.AddDays(-ExpiredDays),
            _ => false,
        };
    }

    /// <summary>Why a practice leaves a lifecycle sequence: it paid, or the state no longer fits.</summary>
    public static string? StopReason(BillingAccount? a, string state, DateTime now)
    {
        if (a is null) return "Trial account not found";
        if (BillingStatuses.PayingStatuses.Contains(a.Status)) return "Converted";
        if (a.Status == BillingStatuses.Cancelled) return "Account cancelled";
        return state switch
        {
            // Welcome and education run their course during the trial; the others stop once the moment has passed.
            Started or LowSetup => BillingStatuses.TrialStatuses.Contains(a.Status) ? null : "Trial ended",
            Ending => BillingStatuses.TrialStatuses.Contains(a.Status) ? null : "Trial ended",
            Expired => a.Status == BillingStatuses.TrialExpired ? null : "Trial restarted",
            _ => null,
        };
    }
}
