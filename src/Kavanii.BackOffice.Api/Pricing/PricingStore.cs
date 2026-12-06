using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Pricing;

/// <summary>Plan price versions: backfill, drift from the old plan editor, and Stripe ids after a sync.</summary>
public static class PricingVersions
{
    public const string Backfill = "First version (from the plan as it was)";
    public const string OutsidePricing = "Changed on the Billing plans screen";

    /// <summary>
    /// Makes sure every plan has a current version that matches its Plan row: v1 from the plan when it has none, and a
    /// new version when the plan was changed elsewhere. Saves when it adds anything.
    /// </summary>
    public static async Task EnsureAsync(BackOfficeDbContext db, PricingPolicyValues policy, DateTime now,
        CancellationToken ct)
    {
        var plans = await db.Plans.ToListAsync(ct);
        var versions = await db.Set<PlanPriceVersion>().ToListAsync(ct);
        var added = false;

        foreach (var plan in plans)
        {
            var mine = versions.Where(v => v.PlanCode == plan.Code).ToList();
            var current = mine.Where(v => v.IsCurrent).MaxBy(v => v.Version) ?? mine.MaxBy(v => v.Version);
            if (current is not null && Matches(current, plan)) continue;

            if (current is not null) current.IsCurrent = false;
            db.Set<PlanPriceVersion>().Add(new PlanPriceVersion
            {
                PlanCode = plan.Code,
                Version = (mine.Count == 0 ? 0 : mine.Max(v => v.Version)) + 1,
                MonthlyExGstCents = plan.MonthlyExGstCents,
                AnnualExGstCents = plan.AnnualExGstCents,
                IncludedPractitioners = plan.Practitioners,
                ExtraPractitionerCents = current?.ExtraPractitionerCents ?? 0,
                IncludedLocations = current?.IncludedLocations ?? policy.IncludedLocations,
                ExtraLocationCents = current?.ExtraLocationCents ?? policy.ExtraLocationCents,
                StripeMonthlyPriceId = plan.StripeMonthlyCents == plan.MonthlyExGstCents ? plan.StripeMonthlyPriceId : null,
                StripeAnnualPriceId = plan.StripeAnnualCents == plan.AnnualExGstCents ? plan.StripeAnnualPriceId : null,
                CreatedUtc = now,
                CreatedBy = current is null ? Backfill : OutsidePricing,
                IsCurrent = true,
            });
            added = true;
        }

        if (!added) return;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another request backfilled at the same moment; its rows are as good as ours.
            foreach (var entry in db.ChangeTracker.Entries<PlanPriceVersion>().ToList())
                entry.State = EntityState.Detached;
        }
    }

    public static bool Matches(PlanPriceVersion v, Plan plan) =>
        v.MonthlyExGstCents == plan.MonthlyExGstCents && v.AnnualExGstCents == plan.AnnualExGstCents &&
        v.IncludedPractitioners == plan.Practitioners;

    /// <summary>Called by "Sync plans to Stripe" (not saved; the sync saves): the current version gets the new price ids.</summary>
    public static async Task RecordStripePricesAsync(BackOfficeDbContext db, Plan plan, CancellationToken ct)
    {
        var current = await db.Set<PlanPriceVersion>()
            .Where(v => v.PlanCode == plan.Code && v.IsCurrent)
            .OrderByDescending(v => v.Version)
            .FirstOrDefaultAsync(ct);
        if (current is null) return;
        if (current.MonthlyExGstCents == plan.StripeMonthlyCents) current.StripeMonthlyPriceId = plan.StripeMonthlyPriceId;
        if (current.AnnualExGstCents == plan.StripeAnnualCents) current.StripeAnnualPriceId = plan.StripeAnnualPriceId;
    }
}

/// <summary>
/// Subscription policies. TrialDays, GraceDays, TrialAiCredits and UnusedTrialRetentionDays are also Kavanii's
/// (contract 7.3) and are sent to it when they change and once a day.
/// </summary>
public sealed record PricingPolicyValues(int TrialDays, int GraceDays, bool CancelAtPeriodEnd, int IncludedLocations,
    long ExtraLocationCents, int TrialAiCredits = PricingPolicies.DefaultTrialAiCredits,
    int UnusedTrialRetentionDays = PricingPolicies.DefaultUnusedTrialRetentionDays);

/// <summary>Subscription policies, kept in BillingSetting. The trials module reads <see cref="TrialDays"/>.</summary>
public static class PricingPolicies
{
    public const string TrialDays = "Policy:TrialDays";
    public const string GraceDays = "Policy:GraceDays";
    public const string CancelAtPeriodEnd = "Policy:CancelAtPeriodEnd";
    public const string IncludedLocations = "Policy:IncludedLocations";
    public const string ExtraLocationCents = "Policy:ExtraLocationCents";
    public const string TrialAiCredits = "Policy:TrialAiCredits";
    public const string UnusedTrialRetentionDays = "Policy:UnusedTrialRetentionDays";

    public const int DefaultTrialAiCredits = 1000;
    public const int DefaultUnusedTrialRetentionDays = 30;

    /// <summary>Decisions D2 and D13: a 14-day trial, 7 days' grace, 1,000 AI credits (about $20), unused trials kept 30 days.</summary>
    public static readonly PricingPolicyValues Defaults = new(14, 7, true, 1, 0, DefaultTrialAiCredits,
        DefaultUnusedTrialRetentionDays);

    public static async Task<PricingPolicyValues> ReadAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        string[] keys = [TrialDays, GraceDays, CancelAtPeriodEnd, IncludedLocations, ExtraLocationCents, TrialAiCredits,
            UnusedTrialRetentionDays];
        var rows = await db.BillingSettings.AsNoTracking().Where(s => keys.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        var d = Defaults;
        return new PricingPolicyValues(
            Int(rows, TrialDays) ?? d.TrialDays,
            Int(rows, GraceDays) ?? d.GraceDays,
            rows.TryGetValue(CancelAtPeriodEnd, out var c) && bool.TryParse(c, out var cb) ? cb : d.CancelAtPeriodEnd,
            Int(rows, IncludedLocations) ?? d.IncludedLocations,
            rows.TryGetValue(ExtraLocationCents, out var e) && long.TryParse(e, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var el) ? el : d.ExtraLocationCents,
            Int(rows, TrialAiCredits) ?? d.TrialAiCredits,
            Int(rows, UnusedTrialRetentionDays) ?? d.UnusedTrialRetentionDays);
    }

    private static int? Int(Dictionary<string, string?> rows, string key) =>
        rows.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;

    /// <summary>Not saved; the caller saves.</summary>
    public static async Task WriteAsync(BackOfficeDbContext db, PricingPolicyValues values, DateTime now,
        CancellationToken ct)
    {
        var wanted = new Dictionary<string, string>
        {
            [TrialDays] = values.TrialDays.ToString(CultureInfo.InvariantCulture),
            [GraceDays] = values.GraceDays.ToString(CultureInfo.InvariantCulture),
            [CancelAtPeriodEnd] = values.CancelAtPeriodEnd ? "true" : "false",
            [IncludedLocations] = values.IncludedLocations.ToString(CultureInfo.InvariantCulture),
            [ExtraLocationCents] = values.ExtraLocationCents.ToString(CultureInfo.InvariantCulture),
            [TrialAiCredits] = values.TrialAiCredits.ToString(CultureInfo.InvariantCulture),
            [UnusedTrialRetentionDays] = values.UnusedTrialRetentionDays.ToString(CultureInfo.InvariantCulture),
        };
        var keys = wanted.Keys.ToArray();
        var rows = await db.BillingSettings.Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in wanted)
        {
            if (rows.TryGetValue(key, out var row))
            {
                if (row.Value == value) continue;
                row.Value = value;
                row.UpdatedUtc = now;
            }
            else
            {
                db.BillingSettings.Add(new BillingSetting { Key = key, Value = value, UpdatedUtc = now });
            }
        }
    }
}
