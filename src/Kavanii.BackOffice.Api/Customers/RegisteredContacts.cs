using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Customers;

/// <summary>
/// Copies the owners a practice registered with in Kavanii (name and email only: business contacts, never patients)
/// onto the customer as Owner contacts. Each email is added once: a contact staff archived or edited is never re-added
/// or overwritten. The first one becomes primary when the customer has no primary contact.
/// </summary>
public static class RegisteredContacts
{
    public const string Note = "From the practice's Kavanii registration.";

    /// <summary>Adds the missing owners. Doesn't save. Returns how many were added.</summary>
    public static async Task<int> AddOwnersAsync(BackOfficeDbContext db, BillingAccount account,
        IEnumerable<KavaniiOwner>? owners, DateTime now, CancellationToken ct)
    {
        if (owners is null) return 0;
        var candidates = owners
            .Select(o => (Name: (o.Name ?? "").Trim(), Email: (o.Email ?? "").Trim().ToLowerInvariant()))
            .Where(o => o.Email.Length is > 0 and <= 254 && SupportText.LooksLikeEmail(o.Email))
            .DistinctBy(o => o.Email)
            .ToList();
        if (candidates.Count == 0) return 0;

        var set = db.Set<CustomerContact>();
        var existing = await set.Where(c => c.AccountId == account.Id).Select(c => new { c.Email, c.IsPrimary, c.IsArchived })
            .ToListAsync(ct);
        var local = set.Local.Where(c => c.AccountId == account.Id).ToList();
        var known = existing.Select(c => c.Email).Concat(local.Select(c => c.Email))
            .Where(e => e is not null).Select(e => e!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasPrimary = existing.Any(c => c.IsPrimary && !c.IsArchived) || local.Any(c => c.IsPrimary && !c.IsArchived);

        var added = 0;
        foreach (var (name, email) in candidates)
        {
            if (!known.Add(email)) continue;
            set.Add(new CustomerContact
            {
                AccountId = account.Id,
                Name = Cut(name.Length > 0 ? name : email, 200),
                Email = email,
                Role = ContactRoles.Owner,
                IsPrimary = !hasPrimary,
                Notes = Note,
                CreatedUtc = now,
                UpdatedUtc = now,
            });
            hasPrimary = true;
            added++;
        }
        return added;
    }

    /// <summary>
    /// For a customer with no contacts at all: reads the registered owners from Kavanii and saves them. Quietly does
    /// nothing when Kavanii isn't connected or can't answer.
    /// </summary>
    public static async Task<int> FillEmptyAsync(BackOfficeDbContext db, KavaniiServiceClient kavanii, Guid accountId,
        DateTime now, ILogger logger, CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return 0;
        if (await db.Set<CustomerContact>().AnyAsync(c => c.AccountId == accountId, ct)) return 0;
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == accountId, ct);
        if (account is null) return 0;
        KavaniiPracticeSummary? summary;
        try
        {
            summary = await kavanii.GetPracticeSummaryAsync(account.PracticeId, ct);
        }
        catch (KavaniiServiceException e)
        {
            logger.LogInformation("Couldn't read the registered owners for practice {PracticeId}: {Error}", account.PracticeId, e.Message);
            return 0;
        }
        var added = await AddOwnersAsync(db, account, summary?.Owners, now, ct);
        if (added > 0)
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Someone added a contact at the same moment: theirs stands.
                db.ChangeTracker.Clear();
                return 0;
            }
        }
        return added;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
