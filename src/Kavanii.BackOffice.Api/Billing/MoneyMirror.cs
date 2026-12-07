using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// Keeps the Back Office's copy of Stripe invoices, refunds, credit notes and disputes. Filled from webhooks and from
/// "Refresh from Stripe". Each row remembers the newest Stripe event applied to it, so an older event that arrives late
/// doesn't roll it back. Nothing here saves; callers do.
/// </summary>
public sealed class MoneyMirror(BackOfficeDbContext db, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>
    /// subscription, credits or one-off: the invoice's "kind" metadata when it has one, a subscription invoice when it
    /// belongs to a subscription, otherwise credits (Kavanii's credit purchases and top-ups, decision D8).
    /// </summary>
    public static string KindOf(StripeInvoiceInfo i)
    {
        var kind = (i.Kind ?? "").Trim().ToLowerInvariant();
        if (InvoiceKinds.All.Contains(kind)) return kind;
        if (kind is "oneoff" or "one_off") return InvoiceKinds.OneOff;
        if (kind is "credit" or "ai-credits" or "sms-credits" or "topup" or "top-up") return InvoiceKinds.Credits;
        if (i.SubscriptionId is not null || (i.BillingReason ?? "").StartsWith("subscription", StringComparison.Ordinal))
            return InvoiceKinds.Subscription;
        // Kavanii's credit purchases, and invoices made in Stripe's dashboard by hand, have neither.
        return i.BillingReason == "manual" ? InvoiceKinds.OneOff : InvoiceKinds.Credits;
    }

    private async Task<BillingInvoice?> FindInvoiceAsync(string stripeId, CancellationToken ct) =>
        db.BillingInvoices.Local.FirstOrDefault(x => x.StripeInvoiceId == stripeId)
        ?? await db.BillingInvoices.FirstOrDefaultAsync(x => x.StripeInvoiceId == stripeId, ct);

    /// <summary>
    /// Adds or updates the invoice. <paramref name="eventCreated"/> is the Stripe event's time (null for a refresh, which
    /// reads the invoice as it is now). Returns null when the row belongs to another account or the event is older.
    /// </summary>
    public async Task<BillingInvoice?> UpsertInvoiceAsync(Guid accountId, StripeInvoiceInfo i, DateTime? eventCreated,
        CancellationToken ct)
    {
        var row = await FindInvoiceAsync(i.Id, ct);
        if (row is not null && row.AccountId != accountId) return null;
        if (row is not null && eventCreated is { } at && row.LastStripeEventUtc is { } last && at < last) return null;
        if (row is null)
        {
            row = new BillingInvoice { AccountId = accountId, StripeInvoiceId = Cut(i.Id, 100)!, CreatedUtc = Now };
            db.BillingInvoices.Add(row);
        }

        var tax = i.Gst ?? 0;
        row.Number = Cut(i.Number, 60);
        row.Kind = KindOf(i);
        row.Status = Cut(i.Status, 20) ?? "open";
        row.TotalIncGstCents = i.TotalIncGst;
        row.GstCents = tax;
        row.AmountExGstCents = i.ExGst ?? i.TotalIncGst - tax;
        row.AmountPaidCents = i.AmountPaid ?? (i.Status == "paid" ? i.TotalIncGst : row.AmountPaidCents);
        row.AmountRemainingCents = i.AmountRemaining ?? (i.Status == "open" ? i.TotalIncGst - row.AmountPaidCents : 0);
        if (i.Status is "paid" or "void" or "uncollectible" && i.AmountRemaining is null) row.AmountRemainingCents = 0;
        row.InvoiceDate = i.Date;
        row.DueDate = i.DueDate;
        row.PaidUtc = i.PaidAt ?? (i.Status == "paid" ? row.PaidUtc ?? eventCreated ?? Now : row.PaidUtc);
        row.AttemptCount = i.AttemptCount ?? row.AttemptCount;
        row.NextPaymentAttemptUtc = i.Status == "open" ? i.NextPaymentAttempt : null;
        row.HostedUrl = Cut(i.HostedUrl, 500) ?? row.HostedUrl;
        row.PdfUrl = Cut(i.PdfUrl, 500) ?? row.PdfUrl;
        row.ChargeId = Cut(i.ChargeId, 100) ?? row.ChargeId;
        row.PaymentIntentId = Cut(i.PaymentIntentId, 100) ?? row.PaymentIntentId;
        row.StripeSubscriptionId = Cut(i.SubscriptionId, 100) ?? row.StripeSubscriptionId;
        row.Description = Cut(i.Description, 500) ?? row.Description;
        row.LastStripeEventUtc = eventCreated ?? Now;
        row.UpdatedUtc = Now;
        return row;
    }

    /// <summary>The mirrored invoice a charge or payment belongs to, if any.</summary>
    public async Task<BillingInvoice?> InvoiceForPaymentAsync(string? chargeId, string? paymentIntentId, string? invoiceId,
        CancellationToken ct)
    {
        if (invoiceId is not null && await FindInvoiceAsync(invoiceId, ct) is { } byId) return byId;
        if (chargeId is not null)
        {
            var byCharge = db.BillingInvoices.Local.FirstOrDefault(x => x.ChargeId == chargeId)
                           ?? await db.BillingInvoices.FirstOrDefaultAsync(x => x.ChargeId == chargeId, ct);
            if (byCharge is not null) return byCharge;
        }
        if (paymentIntentId is not null)
            return db.BillingInvoices.Local.FirstOrDefault(x => x.PaymentIntentId == paymentIntentId)
                   ?? await db.BillingInvoices.FirstOrDefaultAsync(x => x.PaymentIntentId == paymentIntentId, ct);
        return null;
    }

    public async Task<BillingRefund> UpsertRefundAsync(Guid accountId, StripeRefundInfo r, long? invoiceRowId,
        long? moneyRequestId, CancellationToken ct)
    {
        var row = db.BillingRefunds.Local.FirstOrDefault(x => x.StripeRefundId == r.Id)
                  ?? await db.BillingRefunds.FirstOrDefaultAsync(x => x.StripeRefundId == r.Id, ct);
        if (row is null)
        {
            row = new BillingRefund { AccountId = accountId, StripeRefundId = Cut(r.Id, 120)!, CreatedUtc = r.Created == default ? Now : r.Created };
            db.BillingRefunds.Add(row);
        }
        row.ChargeId = Cut(r.ChargeId, 100) ?? row.ChargeId;
        row.PaymentIntentId = Cut(r.PaymentIntentId, 100) ?? row.PaymentIntentId;
        row.AmountCents = r.Amount;
        row.Status = Cut(r.Status, 30) ?? row.Status;
        row.Reason ??= Cut(r.Reason, 500);
        row.BillingInvoiceId ??= invoiceRowId;
        row.MoneyRequestId ??= moneyRequestId ?? (long.TryParse(r.MoneyRequestId, out var id) ? id : null);
        row.UpdatedUtc = Now;
        return row;
    }

    /// <summary>
    /// charge.refunded: records each refund Stripe lists. When Stripe sends only the total (newer API versions leave the
    /// list out), the part not already known is kept as one "charge:ch_..." row, so refunds made in Stripe's dashboard
    /// still count.
    /// </summary>
    public async Task<string> ApplyChargeAsync(Guid accountId, StripeChargeInfo c, CancellationToken ct)
    {
        var invoice = await InvoiceForPaymentAsync(c.Id, c.PaymentIntentId, c.InvoiceId, ct);
        if (invoice is not null && invoice.AccountId != accountId) invoice = null;
        foreach (var r in c.Refunds ?? [])
            await UpsertRefundAsync(accountId, r with { ChargeId = r.ChargeId ?? c.Id, PaymentIntentId = r.PaymentIntentId ?? c.PaymentIntentId },
                invoice?.Id, null, ct);

        var syntheticId = "charge:" + c.Id;
        var known = db.BillingRefunds.Local.Where(x => x.ChargeId == c.Id && x.StripeRefundId != syntheticId && BillingRefund.Counts(x.Status))
            .Select(x => x.Id == 0 ? x.AmountCents : 0).Sum()
            + await db.BillingRefunds.Where(x => x.ChargeId == c.Id && x.StripeRefundId != syntheticId &&
                                                 x.Status != "failed" && x.Status != "canceled")
                .SumAsync(x => x.AmountCents, ct);
        var unexplained = c.AmountRefunded - known;
        var synthetic = db.BillingRefunds.Local.FirstOrDefault(x => x.StripeRefundId == syntheticId)
                        ?? await db.BillingRefunds.FirstOrDefaultAsync(x => x.StripeRefundId == syntheticId, ct);
        if (unexplained > 0 || synthetic is not null)
        {
            if (synthetic is null)
            {
                synthetic = new BillingRefund
                {
                    AccountId = accountId, StripeRefundId = syntheticId, ChargeId = Cut(c.Id, 100), CreatedUtc = Now,
                    Reason = "Refunded in Stripe",
                };
                db.BillingRefunds.Add(synthetic);
            }
            synthetic.PaymentIntentId = Cut(c.PaymentIntentId, 100);
            synthetic.BillingInvoiceId ??= invoice?.Id;
            synthetic.AmountCents = Math.Max(0, unexplained);
            synthetic.Status = "succeeded";
            synthetic.UpdatedUtc = Now;
        }
        return $"{Money(c.AmountRefunded)} of {Money(c.Amount)} refunded on the charge";
    }

    public async Task<BillingCreditNote> UpsertCreditNoteAsync(Guid accountId, StripeCreditNoteInfo n, long? moneyRequestId,
        CancellationToken ct)
    {
        var row = db.BillingCreditNotes.Local.FirstOrDefault(x => x.StripeCreditNoteId == n.Id)
                  ?? await db.BillingCreditNotes.FirstOrDefaultAsync(x => x.StripeCreditNoteId == n.Id, ct);
        if (row is null)
        {
            row = new BillingCreditNote { AccountId = accountId, StripeCreditNoteId = Cut(n.Id, 100)!, CreatedUtc = n.Created == default ? Now : n.Created };
            db.BillingCreditNotes.Add(row);
        }
        var invoice = n.InvoiceId is null ? null : await FindInvoiceAsync(n.InvoiceId, ct);
        row.StripeInvoiceId = Cut(n.InvoiceId, 100);
        row.BillingInvoiceId ??= invoice?.AccountId == accountId ? invoice.Id : null;
        row.Number = Cut(n.Number, 60);
        row.AmountCents = n.Amount;
        row.Status = Cut(n.Status, 20) ?? "issued";
        row.Mode = n.Mode;
        row.Reason ??= Cut(n.Memo, 500);
        row.RefundId = Cut(n.RefundId, 100) ?? row.RefundId;
        row.MoneyRequestId ??= moneyRequestId ?? (long.TryParse(n.MoneyRequestId, out var id) ? id : null);
        row.UpdatedUtc = Now;
        return row;
    }

    /// <summary>Adds or updates a dispute; finds its account through the disputed charge. Null when the event is older.</summary>
    public async Task<BillingDispute?> UpsertDisputeAsync(StripeDisputeInfo d, DateTime? eventCreated, CancellationToken ct)
    {
        var row = db.BillingDisputes.Local.FirstOrDefault(x => x.StripeDisputeId == d.Id)
                  ?? await db.BillingDisputes.FirstOrDefaultAsync(x => x.StripeDisputeId == d.Id, ct);
        if (row is not null && eventCreated is { } at && row.LastStripeEventUtc is { } last && at < last) return null;
        if (row is null)
        {
            row = new BillingDispute { StripeDisputeId = Cut(d.Id, 100)!, CreatedUtc = d.Created == default ? Now : d.Created };
            db.BillingDisputes.Add(row);
        }

        if (row.AccountId is null)
        {
            var invoice = await InvoiceForPaymentAsync(d.ChargeId, d.PaymentIntentId, null, ct);
            if (invoice is not null)
            {
                row.AccountId = invoice.AccountId;
                row.BillingInvoiceId = invoice.Id;
            }
            else if (d.ChargeId is not null)
            {
                row.AccountId = (await db.BillingRefunds.AsNoTracking().FirstOrDefaultAsync(r => r.ChargeId == d.ChargeId, ct))?.AccountId;
            }
        }

        row.ChargeId = Cut(d.ChargeId, 100) ?? row.ChargeId;
        row.PaymentIntentId = Cut(d.PaymentIntentId, 100) ?? row.PaymentIntentId;
        row.AmountCents = d.Amount;
        row.Reason = Cut(d.Reason, 60) ?? "general";
        row.Status = Cut(d.Status, 30) ?? row.Status;
        row.EvidenceDueUtc = d.EvidenceDueBy;
        if (!DisputeStatuses.IsOpen(row.Status)) row.ClosedUtc ??= eventCreated ?? Now;
        else row.ClosedUtc = null;
        row.LastStripeEventUtc = eventCreated ?? Now;
        row.UpdatedUtc = Now;
        return row;
    }

    /// <summary>Reads the account's Stripe invoices (up to 100, newest first) into the mirror. Saves.</summary>
    public async Task<int> RefreshAccountAsync(BillingAccount account, IStripeGateway stripe, CancellationToken ct)
    {
        if (account.StripeCustomerId is null) return 0;
        var invoices = await stripe.ListInvoicesAsync(account.StripeCustomerId, 100, ct);
        var count = 0;
        foreach (var i in invoices.Where(i => i.CustomerId == account.StripeCustomerId && i.Status != "draft"))
            if (await UpsertInvoiceAsync(account.Id, i, null, ct) is not null) count++;
        await db.SaveChangesAsync(ct);
        return count;
    }

    internal static string Money(long cents) => (cents / 100m).ToString("$#,##0.00");

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
