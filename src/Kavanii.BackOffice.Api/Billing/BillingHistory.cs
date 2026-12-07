using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// One line of a practice's billing history. AmountCents is inc GST; money back to the practice (refunds, credit notes)
/// is negative. Source is stripe or zoho.
/// </summary>
public sealed record BillingHistoryItem(string Id, DateTime Date, string Kind, string KindLabel, string? Number, string? Description,
    long AmountCents, string Status, string? Link, string Source);

public sealed record BillingHistoryDto(IReadOnlyList<BillingHistoryItem> Items, string? Warning);

/// <summary>
/// Decision D8: one billing history per practice, for staff. Subscription invoices, credit purchases and one-off charges
/// (from the Stripe mirror, plus any Stripe invoice the mirror hasn't seen), refunds, credit notes and everything imported
/// from Zoho, newest first.
/// </summary>
public static class BillingHistory
{
    public const int MaxItems = 300;

    public static class Kinds
    {
        public const string Subscription = "subscription";
        public const string Credits = "credits";
        public const string OneOff = "one-off";
        public const string Refund = "refund";
        public const string CreditNote = "credit-note";
        public const string ZohoInvoice = "zoho-invoice";
        public const string ZohoCreditNote = "zoho-credit-note";
        public const string ZohoPayment = "zoho-payment";
    }

    public static string Label(string kind) => kind switch
    {
        Kinds.Subscription => "Subscription invoice",
        Kinds.Credits => "Credit purchase",
        Kinds.OneOff => "One-off charge",
        Kinds.Refund => "Refund",
        Kinds.CreditNote => "Credit note",
        Kinds.ZohoInvoice => "Invoice (from Zoho)",
        Kinds.ZohoCreditNote => "Credit note (from Zoho)",
        Kinds.ZohoPayment => "Payment (from Zoho)",
        _ => kind,
    };

    public static void MapBillingHistory(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/billing/accounts/{id:guid}/billing-history", Get).WithTags("Billing").RequireAuthorization(Policies.BillingView);

    private static async Task<IResult> Get(Guid id, BackOfficeDbContext db, IStripeGateway stripe, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Results.Problem(title: "That billing account wasn't found.", statusCode: StatusCodes.Status404NotFound);
        var (items, warning) = await ForAsync(db, stripe, a, ct);
        return Results.Ok(new BillingHistoryDto(items, warning));
    }

    public static async Task<(IReadOnlyList<BillingHistoryItem> Items, string? Warning)> ForAsync(BackOfficeDbContext db,
        IStripeGateway stripe, BillingAccount a, CancellationToken ct)
    {
        var items = new List<BillingHistoryItem>();
        var invoices = await db.BillingInvoices.AsNoTracking().Where(i => i.AccountId == a.Id).ToListAsync(ct);
        foreach (var i in invoices)
        {
            var kind = i.Kind switch { InvoiceKinds.Credits => Kinds.Credits, InvoiceKinds.OneOff => Kinds.OneOff, _ => Kinds.Subscription };
            items.Add(new BillingHistoryItem("inv-" + i.Id, i.InvoiceDate, kind, Label(kind), i.Number, i.Description,
                i.TotalIncGstCents, i.Status, i.PdfUrl ?? i.HostedUrl, "stripe"));
        }

        foreach (var r in await db.BillingRefunds.AsNoTracking().Where(r => r.AccountId == a.Id).ToListAsync(ct))
            items.Add(new BillingHistoryItem("ref-" + r.Id, r.CreatedUtc, Kinds.Refund, Label(Kinds.Refund), null, r.Reason,
                -r.AmountCents, r.Status, null, "stripe"));

        foreach (var c in await db.BillingCreditNotes.AsNoTracking().Where(c => c.AccountId == a.Id).ToListAsync(ct))
            items.Add(new BillingHistoryItem("cn-" + c.Id, c.CreatedUtc, Kinds.CreditNote, Label(Kinds.CreditNote), c.Number, c.Reason,
                -c.AmountCents, c.Status, null, "stripe"));

        foreach (var z in await db.ImportedInvoices.AsNoTracking().Where(z => z.AccountId == a.Id).ToListAsync(ct))
        {
            var credit = z.Kind == ImportedDocumentKinds.CreditNote;
            var kind = credit ? Kinds.ZohoCreditNote : Kinds.ZohoInvoice;
            items.Add(new BillingHistoryItem("zoho-" + z.Id, z.Date, kind, Label(kind), z.Number, null,
                credit ? -z.TotalIncGstCents : z.TotalIncGstCents, z.Status, null, z.Source));
        }

        foreach (var p in await db.ImportedPayments.AsNoTracking().Where(p => p.AccountId == a.Id).ToListAsync(ct))
            items.Add(new BillingHistoryItem("zohopay-" + p.Id, p.Date, Kinds.ZohoPayment, Label(Kinds.ZohoPayment), p.Number, p.Mode,
                p.AmountCents, "paid", null, p.Source));

        // Invoices Stripe has that the mirror hasn't seen yet (older ones, or a missed event).
        string? warning = null;
        if (a.StripeCustomerId is not null && stripe.IsConfigured)
        {
            try
            {
                var known = invoices.Select(i => i.StripeInvoiceId).ToHashSet();
                foreach (var i in await BillingServiceEndpoints.InvoicesFor(stripe, a.StripeCustomerId, ct))
                    if (!known.Contains(i.Id))
                        items.Add(new BillingHistoryItem(i.Id, i.Date, Kinds.Subscription, Label(Kinds.Subscription), i.Number, null,
                            i.TotalIncGst, i.Status, i.PdfUrl, "stripe"));
            }
            catch (StripeGatewayException e)
            {
                warning = "Stripe couldn't be reached, so only the invoices already recorded here are shown. " + e.Message;
            }
        }

        return (items.OrderByDescending(i => i.Date).ThenBy(i => i.Id, StringComparer.Ordinal).Take(MaxItems).ToList(), warning);
    }
}
