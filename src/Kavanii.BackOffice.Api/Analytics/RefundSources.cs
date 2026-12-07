using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>Money given back in one month, cents ex GST, from one source.</summary>
public sealed record RefundTotal(DateTime Month, long AmountCents);

/// <summary>
/// Somewhere refunds and credit notes are kept. Revenue analytics adds up every registered source, so the Phase 2 refund
/// and credit-note mirror tables plug in by registering another implementation (no change to the analytics code).
/// Refunds are shown beside MRR; they don't change MRR, which is the recurring price.
/// </summary>
public interface IRefundSource
{
    /// <summary>Shown under the figures (for example "Zoho credit notes (imported)").</summary>
    string Name { get; }

    Task<IReadOnlyList<RefundTotal>> MonthlyAsync(DateTime fromMonth, DateTime toMonth, CancellationToken ct);
}

/// <summary>Credit notes brought over from Zoho Billing (<see cref="ImportedInvoice"/> rows of kind credit-note).</summary>
public sealed class ImportedCreditNoteRefunds(BackOfficeDbContext db) : IRefundSource
{
    public string Name => "Zoho credit notes (imported)";

    public async Task<IReadOnlyList<RefundTotal>> MonthlyAsync(DateTime fromMonth, DateTime toMonth, CancellationToken ct)
    {
        var from = RevenueMonths.StartUtc(fromMonth);
        var to = RevenueMonths.EndUtc(toMonth);
        var notes = await db.ImportedInvoices.AsNoTracking()
            .Where(i => i.Kind == ImportedDocumentKinds.CreditNote && i.Date >= from && i.Date <= to)
            .Select(i => new { i.Date, i.TotalIncGstCents })
            .ToListAsync(ct);
        return notes
            .GroupBy(n => RevenueMonths.Of(n.Date))
            // Imported totals include GST; analytics is ex GST (10% GST: ex = inc / 1.1).
            .Select(g => new RefundTotal(g.Key, g.Sum(n => BillingMath.RoundCents(Math.Abs(n.TotalIncGstCents) / 1.1m))))
            .OrderBy(r => r.Month)
            .ToList();
    }
}

/// <summary>
/// Stripe refunds and credit notes from the money operations mirror (<see cref="BillingRefund"/>, <see cref="BillingCreditNote"/>).
/// A credit note in refund mode also makes a Stripe refund, so only credit notes that reduce or credit an invoice are added
/// here; the refund itself is counted once, with the refunds. Failed or cancelled refunds and void credit notes don't count.
/// </summary>
public sealed class StripeRefundsAndCreditNotes(BackOfficeDbContext db) : IRefundSource
{
    public string Name => "Stripe refunds and credit notes";

    public async Task<IReadOnlyList<RefundTotal>> MonthlyAsync(DateTime fromMonth, DateTime toMonth, CancellationToken ct)
    {
        var from = RevenueMonths.StartUtc(fromMonth);
        var to = RevenueMonths.EndUtc(toMonth);
        var refunds = await db.BillingRefunds.AsNoTracking()
            .Where(r => r.CreatedUtc >= from && r.CreatedUtc <= to && r.Status != "failed" && r.Status != "canceled")
            .Select(r => new { Date = r.CreatedUtc, r.AmountCents })
            .ToListAsync(ct);
        var notes = await db.BillingCreditNotes.AsNoTracking()
            .Where(n => n.CreatedUtc >= from && n.CreatedUtc <= to && n.Status != "void" && n.Mode != CreditNoteModes.Refund)
            .Select(n => new { Date = n.CreatedUtc, n.AmountCents })
            .ToListAsync(ct);
        return refunds.Concat(notes)
            .GroupBy(x => RevenueMonths.Of(x.Date))
            // Stripe amounts include GST; analytics is ex GST (10% GST: ex = inc / 1.1).
            .Select(g => new RefundTotal(g.Key, g.Sum(x => BillingMath.RoundCents(Math.Abs(x.AmountCents) / 1.1m))))
            .OrderBy(r => r.Month)
            .ToList();
    }
}
