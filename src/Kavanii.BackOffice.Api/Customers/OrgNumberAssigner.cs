using System.Data.Common;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Customers;

/// <summary>
/// Gives each customer organisation its permanent number (ORG-000100 upwards) the first time it's listed or opened.
/// Next = highest so far + 1. Two requests at once may pick the same number: the unique index refuses the second, and it
/// tries again with a fresh maximum. A number is only ever set on an account that has none, so it never changes.
/// </summary>
public static class OrgNumberAssigner
{
    public const long First = 100;
    private const int Attempts = 10;

    /// <summary>Numbers every account that has none yet, oldest first. Cheap when there are none.</summary>
    public static async Task EnsureAllAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var missing = await db.BillingAccounts.AsNoTracking().Where(a => a.OrgNumber == null)
            .OrderBy(a => a.CreatedUtc).ThenBy(a => a.PracticeName).Select(a => a.Id).ToListAsync(ct);
        foreach (var id in missing) await EnsureAsync(db, id, ct);
    }

    /// <summary>The account's number, giving it one if it has none. Null when the account doesn't exist.</summary>
    public static async Task<long?> EnsureAsync(BackOfficeDbContext db, Guid accountId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var current = await db.BillingAccounts.AsNoTracking().Where(a => a.Id == accountId)
                .Select(a => new { a.OrgNumber }).FirstOrDefaultAsync(ct);
            if (current is null) return null;
            if (current.OrgNumber is { } existing) return existing;

            var max = await db.BillingAccounts.MaxAsync(a => a.OrgNumber, ct);
            long? next = Math.Max(First, (max ?? First - 1) + 1);
            try
            {
                // Only an account still without a number is changed, so a number already given is never replaced.
                await db.BillingAccounts.Where(a => a.Id == accountId && a.OrgNumber == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.OrgNumber, next), ct);
            }
            catch (Exception e) when ((e is DbException or DbUpdateException) && attempt < Attempts)
            {
                // Another request took that number at the same moment: read the maximum again.
            }
        }
    }
}
