using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Insights;

/// <summary>
/// The nightly Insights work: scores every active customer's health and keeps it (with the previous score, for the
/// change shown on screen). Safe to run more than once a day. Not scheduled here: call it from a background service
/// once a night (for example from <c>BillingBackgroundService</c>, after midnight Sydney time).
/// </summary>
public static class InsightsJobs
{
    public static async Task<int> RunNightlyAsync(IServiceProvider services, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var now = scope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;

        var scores = await new CustomerHealthService(db).ScoreAllAsync(now, ct);
        var existing = await db.Set<CustomerHealthSnapshot>().ToDictionaryAsync(s => s.AccountId, ct);
        foreach (var h in scores)
        {
            if (!existing.TryGetValue(h.AccountId, out var row))
            {
                row = new CustomerHealthSnapshot { AccountId = h.AccountId };
                db.Set<CustomerHealthSnapshot>().Add(row);
            }
            else
            {
                row.PreviousScore = row.Score;
            }
            row.Score = h.Score;
            row.Band = h.Band;
            row.Reasons = string.Join("\n", h.Reasons.Select(r => $"{r.Label}|{r.Points}"));
            if (row.Reasons.Length > 2000) row.Reasons = row.Reasons[..2000];
            row.ComputedUtc = now;
        }
        // Customers no longer active drop out.
        var active = scores.Select(s => s.AccountId).ToHashSet();
        db.Set<CustomerHealthSnapshot>().RemoveRange(existing.Values.Where(s => !active.Contains(s.AccountId)));
        await db.SaveChangesAsync(ct);
        return scores.Count;
    }
}
