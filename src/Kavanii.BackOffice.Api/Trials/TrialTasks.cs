using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Trials;

/// <summary>
/// Makes a "Likely to convert: call ..." sales task for each live trial scoring at least
/// <see cref="TrialRules.LikelyThreshold"/>, once per account (a task done or still open stops another being made).
/// Runs whenever the trials board is loaded, and should also run from the billing background loop
/// (<see cref="RunAsync"/>).
/// </summary>
public static class TrialTasks
{
    public const string AuditAction = "trials.task-made";

    /// <summary>Checks every live trial and makes any missing tasks. Returns how many it made. Saves.</summary>
    public static async Task<int> RunAsync(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var trials = await db.BillingAccounts.AsNoTracking()
            .Where(a => BillingStatuses.TrialStatuses.Contains(a.Status)).ToListAsync(ct);
        return await EnsureAsync(db, trials.Select(a => (a, TrialRules.Score(a, now, trialDays).Score)).ToList(), now, ct);
    }

    /// <summary>Makes the missing tasks for trials already scored. Returns how many it made. Saves when it makes any.</summary>
    internal static async Task<int> EnsureAsync(BackOfficeDbContext db, IReadOnlyList<(BillingAccount Account, int Score)> scored,
        DateTime now, CancellationToken ct)
    {
        // A trial already subscribed through Checkout (a Stripe subscription in its trial) needs no call.
        var likely = scored.Where(x => BillingStatuses.TrialStatuses.Contains(x.Account.Status) && x.Account.StripeSubscriptionId == null &&
                                       x.Score >= TrialRules.LikelyThreshold)
            .ToList();
        if (likely.Count == 0) return 0;

        var ids = likely.Select(x => x.Account.Id).ToList();
        var already = (await db.Set<SalesTask>().AsNoTracking()
                .Where(t => ids.Contains(t.AccountId) && t.Kind == SalesTaskKinds.LikelyToConvert)
                .Select(t => t.AccountId).ToListAsync(ct))
            .ToHashSet();

        var made = 0;
        foreach (var (a, score) in likely)
        {
            if (already.Contains(a.Id)) continue;
            var title = Cut($"Likely to convert: call {a.PracticeName}", 300);
            db.Set<SalesTask>().Add(new SalesTask
            {
                AccountId = a.Id,
                AssigneeId = a.SalesRepId,
                Kind = SalesTaskKinds.LikelyToConvert,
                Title = title,
                DueUtc = now.AddDays(2),
                CreatedBy = SalesTaskKinds.System,
                CreatedUtc = now,
            });
            db.AuditEvents.Add(new AuditEvent
            {
                ActorType = AuditActorTypes.System,
                ActorId = "trial-tasks",
                ActorName = "Trial tasks",
                Action = AuditAction,
                Target = TrialEndpoints.Target(a),
                Status = Audit.AuditStatus.Success,
                Detail = $"Task made: likely to convert ({score}%).",
                OccurredUtc = now,
            });
            made++;
        }

        if (made == 0) return 0;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two runs at once; whatever didn't save will be made on the next run.
            db.ChangeTracker.Clear();
            return 0;
        }
        return made;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
