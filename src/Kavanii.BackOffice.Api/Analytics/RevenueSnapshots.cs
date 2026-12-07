using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Analytics;

public sealed record SnapshotRunResult(int MonthsWritten, int Rows, string FirstMonth, string LastMonth, bool Backfilled);

/// <summary>
/// Works out MRR snapshots (<see cref="MrrSnapshot"/>, <see cref="MrrMonth"/>) for every month from the first account to
/// this month, from the accounts and their subscription history (<see cref="SubscriptionChange"/>). The first run
/// backfills every month; later runs rewrite only this month and last month (late changes) unless asked to rebuild.
/// Safe to run at any time and more than once: each month is replaced whole.
/// </summary>
public sealed class RevenueSnapshotService(BackOfficeDbContext db, TimeProvider clock)
{
    /// <summary>The furthest back a backfill goes.</summary>
    public const int MaxMonths = 60;

    /// <summary>Snapshots older than this are refreshed when someone opens the page.</summary>
    public static readonly TimeSpan FreshFor = TimeSpan.FromHours(6);

    // One run at a time in this process (the nightly job and a page load can overlap).
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<SnapshotRunResult> RunAsync(bool rebuild, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return await RunLockedAsync(rebuild, ct); }
        finally { Gate.Release(); }
    }

    /// <summary>Runs when this month hasn't been worked out lately (for example the first time the page opens).</summary>
    public async Task EnsureFreshAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var current = RevenueMonths.Of(now);
        var row = await db.Set<MrrMonth>().AsNoTracking().FirstOrDefaultAsync(m => m.Month == current, ct);
        if (row is not null && now - row.ComputedUtc < FreshFor) return;
        await Gate.WaitAsync(ct);
        try
        {
            row = await db.Set<MrrMonth>().AsNoTracking().FirstOrDefaultAsync(m => m.Month == current, ct);
            if (row is null || now - row.ComputedUtc >= FreshFor) await RunLockedAsync(false, ct);
        }
        finally { Gate.Release(); }
    }

    private async Task<SnapshotRunResult> RunLockedAsync(bool rebuild, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var current = RevenueMonths.Of(now);
        var accounts = await db.BillingAccounts.AsNoTracking().ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var history = (await db.SubscriptionChanges.AsNoTracking().ToListAsync(ct))
            .GroupBy(c => c.AccountId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<SubscriptionChange>)g.OrderBy(c => c.ChangedUtc).ThenBy(c => c.Id).ToList());
        IReadOnlyList<SubscriptionChange> HistoryOf(Guid id) => history.TryGetValue(id, out var h) ? h : [];

        var earliest = accounts.Count == 0 ? now : accounts.Min(a => a.CreatedUtc);
        if (history.Count > 0) earliest = new[] { earliest, history.Values.Min(h => h[0].ChangedUtc) }.Min();
        var first = RevenueMonths.Of(earliest);
        if (RevenueMonths.Count(first, current) > MaxMonths) first = current.AddMonths(-(MaxMonths - 1));

        var done = await db.Set<MrrMonth>().AsNoTracking().Select(m => new { m.Month, m.Provisional }).ToListAsync(ct);
        var backfill = done.Count == 0;
        var finished = done.Where(d => !d.Provisional).Select(d => d.Month).ToHashSet();

        var paidBefore = new HashSet<Guid>();
        var written = 0;
        var rows = 0;
        // The month before the first: what each account paid going in.
        var previous = accounts.ToDictionary(a => a.Id, a => MrrAtEnd(a, first.AddMonths(-1)));
        foreach (var id in previous.Where(p => p.Value > 0).Select(p => p.Key)) paidBefore.Add(id);

        foreach (var month in RevenueMonths.Range(first, current))
        {
            var end = month == current ? now : RevenueMonths.EndUtc(month);
            var start = RevenueMonths.StartUtc(month);
            var snapshots = new List<MrrSnapshot>();
            var currentMrr = new Dictionary<Guid, long>();
            foreach (var a in accounts)
            {
                var changes = HistoryOf(a.Id);
                var (status, plan) = RevenueMath.StateAt(a, changes, end);
                var mrr = RevenueMath.MrrAt(a, status, plan, plans, end);
                currentMrr[a.Id] = mrr;
                var prev = previous.GetValueOrDefault(a.Id);
                if (mrr == 0 && prev == 0) continue;
                var everPaid = paidBefore.Contains(a.Id) || (a.FirstPaidUtc is { } fp && fp < start);
                var movement = RevenueMath.Classify(prev, mrr, everPaid);
                snapshots.Add(new MrrSnapshot
                {
                    Month = month, AccountId = a.Id, Status = status, PlanCode = plan, Interval = a.Interval,
                    MrrCents = mrr, PreviousMrrCents = prev, Movement = movement,
                    MovementCents = movement == MrrMovements.None ? 0 : mrr - prev, ComputedUtc = now,
                });
            }
            foreach (var (id, mrr) in currentMrr.Where(x => x.Value > 0)) paidBefore.Add(id);
            previous = currentMrr;

            var rewrite = rebuild || month >= current.AddMonths(-1) || !finished.Contains(month);
            if (!rewrite) continue;

            await db.Set<MrrSnapshot>().Where(s => s.Month == month).ExecuteDeleteAsync(ct);
            await db.Set<MrrMonth>().Where(s => s.Month == month).ExecuteDeleteAsync(ct);
            var totals = RevenueMath.Totals(month, snapshots);
            totals.Provisional = month == current;
            totals.Source = backfill ? "backfill" : "job";
            totals.ComputedUtc = now;
            db.Set<MrrSnapshot>().AddRange(snapshots);
            db.Set<MrrMonth>().Add(totals);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            written++;
            rows += snapshots.Count;
        }

        return new SnapshotRunResult(written, rows, RevenueMonths.Label(first), RevenueMonths.Label(current), backfill);

        long MrrAtEnd(BillingAccount a, DateTime month)
        {
            var at = RevenueMonths.EndUtc(month);
            var (status, plan) = RevenueMath.StateAt(a, HistoryOf(a.Id), at);
            return RevenueMath.MrrAt(a, status, plan, plans, at);
        }
    }
}
