using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// Keeps a practice's plan in line with the practitioners it has in Kavanii: the smallest active practitioner plan that
/// covers them, or the largest plan when there are more practitioners than any plan includes.
/// <para>Only for practices not yet on a Stripe subscription (Stripe owns a paying practice's plan). A trial always follows
/// its practitioner count, because it hasn't chosen a plan. Any other practice keeps the plan Kavanii reports (for example
/// the one it paid for in Zoho) and only takes a plan by practitioners when it has none.</para>
/// </summary>
public static class PlanAlignment
{
    /// <summary>How the change log's reason starts for a plan set by practitioner count (not chosen by the practice).</summary>
    public const string Reason = "Plan matched";

    /// <summary>The plan for <paramref name="practitioners"/> practitioners, or null when no practitioner plan is active.</summary>
    public static Plan? ForPractitioners(IEnumerable<Plan> plans, int practitioners)
    {
        var tiers = plans.Where(p => p.Active && p.Practitioners > 0 &&
                                     p.PricingModel == Pricing.PricingModels.PerPractitioner)
            .OrderBy(p => p.Practitioners).ThenBy(p => p.SortOrder).ThenBy(p => p.Code).ToList();
        if (tiers.Count == 0) return null;
        var needed = Math.Max(1, practitioners);
        return tiers.FirstOrDefault(p => p.Practitioners >= needed) ?? tiers[^1];
    }

    /// <summary>
    /// Records Kavanii's practitioner count and sets the plan and places from it (not saved). True when the plan or places
    /// changed, so the caller can tell Kavanii.
    /// </summary>
    public static async Task<bool> AlignAsync(BackOfficeDbContext db, BillingAccount account, KavaniiPracticeSummary? summary,
        CancellationToken ct)
    {
        if (summary is null) return false;
        account.KavaniiPractitioners = Math.Max(0, summary.ActivePractitioners);
        if (account.StripeSubscriptionId is not null) return false;

        var plans = await db.Plans.AsNoTracking().ToListAsync(ct);
        var reported = summary.Subscription?.PlanCode?.Trim().ToUpperInvariant() is { Length: > 0 } code
            ? plans.FirstOrDefault(p => p.Code == code)
            : null;
        var plan = BillingStatuses.IsTrial(account.Status) || account.Status == BillingStatuses.TrialExpired
            ? ForPractitioners(plans, summary.ActivePractitioners)
            : reported ?? (account.PlanCode is null ? ForPractitioners(plans, summary.ActivePractitioners) : null);
        if (plan is null) return false;
        // A plan Kavanii reports keeps the places it reports (what was paid for); a matched plan gives its full places.
        var places = plan == reported && summary.Subscription?.Places is > 0 and var paid ? paid : plan.Practitioners;
        if (account.PlanCode == plan.Code && account.Places == places) return false;

        account.PlanCode = plan.Code;
        account.Places = places;
        return true;
    }
}
