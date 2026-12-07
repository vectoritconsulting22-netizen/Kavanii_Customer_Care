using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record PlanSyncLine(string Code, string Name, string Result);

public sealed record PlanSyncResult(IReadOnlyList<PlanSyncLine> Plans, string TaxRate);

/// <summary>
/// "Sync plans to Stripe": one Product per plan, one monthly and one annual Price. Stripe prices can't be changed,
/// so a new amount makes a new Price and the old one is archived (subscriptions already on it keep it until moved).
/// Also makes the GST tax rate when <c>Stripe:GstTaxRateId</c> is empty and none has been made yet.
/// </summary>
public sealed class PlanSyncService(BackOfficeDbContext db, IStripeGateway stripe, IOptionsMonitor<StripeOptions> options,
    TimeProvider clock)
{
    public async Task<PlanSyncResult> RunAsync(CancellationToken ct)
    {
        var taxRate = await EnsureTaxRateAsync(ct);
        var lines = new List<PlanSyncLine>();

        foreach (var plan in await db.Plans.OrderBy(p => p.SortOrder).ToListAsync(ct))
        {
            var changes = new List<string>();
            var hadProduct = plan.StripeProductId is not null;
            plan.StripeProductId = await stripe.UpsertProductAsync(plan.StripeProductId, plan.Code, plan.Name, ct);
            changes.Add(hadProduct ? "product updated" : "product created");

            if (plan.StripeMonthlyPriceId is null || plan.StripeMonthlyCents != plan.MonthlyExGstCents)
            {
                var old = plan.StripeMonthlyPriceId;
                plan.StripeMonthlyPriceId = await stripe.CreatePriceAsync(plan.StripeProductId, plan.Code,
                    BillingIntervals.Month, plan.MonthlyExGstCents, ct);
                plan.StripeMonthlyCents = plan.MonthlyExGstCents;
                if (old is not null) await stripe.ArchivePriceAsync(old, ct);
                changes.Add(old is null ? "monthly price created" : "new monthly price (old one archived)");
            }

            if (plan.StripeAnnualPriceId is null || plan.StripeAnnualCents != plan.AnnualExGstCents)
            {
                var old = plan.StripeAnnualPriceId;
                plan.StripeAnnualPriceId = await stripe.CreatePriceAsync(plan.StripeProductId, plan.Code,
                    BillingIntervals.Year, plan.AnnualExGstCents, ct);
                plan.StripeAnnualCents = plan.AnnualExGstCents;
                if (old is not null) await stripe.ArchivePriceAsync(old, ct);
                changes.Add(old is null ? "annual price created" : "new annual price (old one archived)");
            }

            await PricingVersions.RecordStripePricesAsync(db, plan, ct);

            plan.NeedsSync = false;
            plan.SyncedUtc = clock.GetUtcNow().UtcDateTime;
            // Save each plan as it's done, so a failure part-way keeps the ids already made.
            await db.SaveChangesAsync(ct);
            lines.Add(new PlanSyncLine(plan.Code, plan.Name, string.Join(", ", changes)));
        }

        return new PlanSyncResult(lines, taxRate);
    }

    private async Task<string> EnsureTaxRateAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.CurrentValue.GstTaxRateId))
            return "GST tax rate comes from the Stripe:GstTaxRateId setting.";

        var stored = await db.BillingSettings.FirstOrDefaultAsync(s => s.Key == BillingSetting.GstTaxRateId, ct);
        if (!string.IsNullOrWhiteSpace(stored?.Value)) return "GST tax rate already set up.";

        var id = await stripe.CreateGstTaxRateAsync(ct);
        if (stored is null)
            db.BillingSettings.Add(new BillingSetting
            {
                Key = BillingSetting.GstTaxRateId, Value = id, UpdatedUtc = clock.GetUtcNow().UtcDateTime,
            });
        else
        {
            stored.Value = id;
            stored.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        }
        await db.SaveChangesAsync(ct);
        return "GST tax rate (10%, added on top) created in Stripe.";
    }
}
