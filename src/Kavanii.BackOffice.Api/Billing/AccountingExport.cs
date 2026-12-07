using System.Globalization;
using System.Text;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// CSV files for the accountant: invoices, payments, refunds and credit notes for a date range, one Xero sales invoice
/// import file and one plain list of every transaction. Stripe rows come from the Back Office's copy; Zoho rows from the
/// imports. Amounts are dollars with two decimals.
/// </summary>
public static class AccountingExport
{
    public static readonly string[] Kinds = ["invoices", "payments", "refunds", "credit-notes", "xero", "transactions"];

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// One CSV cell. A value starting with = + - @, a tab or a carriage return gets a leading single quote so a spreadsheet
    /// shows it as text instead of running it as a formula. Quoted when it holds a comma, quote or line break.
    /// </summary>
    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r') v = "'" + v;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    /// <summary>Amounts are written by the app, never typed, so a minus sign on a refund stays a number.</summary>
    private static string Amount(long cents) => (cents / 100m).ToString("0.00", Invariant);

    private static string Day(DateTime? value) => value?.ToString("yyyy-MM-dd", Invariant) ?? "";

    private static string XeroDay(DateTime value) => value.ToString("dd/MM/yyyy", Invariant);

    public static string Build(IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows, IEnumerable<int>? numeric = null)
    {
        var numbers = (numeric ?? []).ToHashSet();
        var sb = new StringBuilder();
        sb.Append(string.Join(",", header.Select(Cell))).Append("\r\n");
        foreach (var row in rows)
            sb.Append(string.Join(",", row.Select((v, i) => numbers.Contains(i) ? v : Cell(v)))).Append("\r\n");
        return sb.ToString();
    }

    public static byte[] Bytes(string csv) => [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(csv)];

    private sealed record AccountInfo(string Name, string Org, string? Email);

    private static async Task<Dictionary<Guid, AccountInfo>> AccountsAsync(BackOfficeDbContext db, CancellationToken ct) =>
        (await db.BillingAccounts.AsNoTracking().Select(a => new { a.Id, a.PracticeName, a.OrgNumber, a.BillingEmail }).ToListAsync(ct))
        .ToDictionary(a => a.Id, a => new AccountInfo(a.PracticeName, OrgNumbers.Format(a.OrgNumber), a.BillingEmail));

    /// <summary>Builds one export. <paramref name="to"/> is inclusive (the whole day). Returns the CSV and how many rows.</summary>
    public static async Task<(string Csv, int Rows)> CreateAsync(BackOfficeDbContext db, string kind, DateTime from, DateTime to,
        CancellationToken ct)
    {
        var end = to.Date.AddDays(1);
        var start = from.Date;
        var accounts = await AccountsAsync(db, ct);
        AccountInfo Of(Guid id) => accounts.TryGetValue(id, out var a) ? a : new AccountInfo("Unknown practice", "", null);
        var settings = await MoneySettings.ReadAsync(db, ct);

        switch (kind)
        {
            case "invoices":
            {
                var stripe = await db.BillingInvoices.AsNoTracking().Where(i => i.InvoiceDate >= start && i.InvoiceDate < end && i.Status != "draft").ToListAsync(ct);
                var zoho = await db.ImportedInvoices.AsNoTracking().Where(i => i.Date >= start && i.Date < end && i.Kind == ImportedDocumentKinds.Invoice).ToListAsync(ct);
                var rows = stripe.Select(i => (i.InvoiceDate, Row: new[]
                    {
                        Day(i.InvoiceDate), i.Number ?? i.StripeInvoiceId, Of(i.AccountId).Name, Of(i.AccountId).Org, "stripe",
                        InvoiceKinds.Label(i.Kind), i.Status, Amount(i.AmountExGstCents), Amount(i.GstCents), Amount(i.TotalIncGstCents),
                        Amount(i.AmountPaidCents), Amount(i.AmountRemainingCents), Day(i.DueDate), Day(i.PaidUtc), i.StripeInvoiceId,
                    }))
                    .Concat(zoho.Select(i => (i.Date, Row: new[]
                    {
                        Day(i.Date), i.Number, Of(i.AccountId).Name, Of(i.AccountId).Org, "zoho", "Subscription", i.Status,
                        Amount(i.TotalIncGstCents - GstIn(i.TotalIncGstCents)), Amount(GstIn(i.TotalIncGstCents)), Amount(i.TotalIncGstCents),
                        Amount(i.TotalIncGstCents - i.BalanceCents), Amount(i.BalanceCents), "", "", "",
                    })))
                    .OrderBy(x => x.Item1).Select(x => x.Row).ToList();
                return (Build(["Date", "Number", "Practice", "Customer number", "Source", "Kind", "Status", "Amount ex GST",
                    "GST", "Total inc GST", "Paid", "Still owed", "Due date", "Paid date", "Stripe id"], rows, [7, 8, 9, 10, 11]), rows.Count);
            }
            case "payments":
            {
                var stripe = await db.BillingInvoices.AsNoTracking().Where(i => i.PaidUtc >= start && i.PaidUtc < end && i.AmountPaidCents > 0).ToListAsync(ct);
                var zoho = await db.ImportedPayments.AsNoTracking().Where(p => p.Date >= start && p.Date < end).ToListAsync(ct);
                var rows = stripe.Select(i => (i.PaidUtc!.Value, Row: new[]
                    {
                        Day(i.PaidUtc), Of(i.AccountId).Name, Of(i.AccountId).Org, "stripe", i.Number ?? i.StripeInvoiceId,
                        Amount(i.AmountPaidCents), "Stripe", i.PaymentIntentId ?? i.ChargeId ?? "",
                    }))
                    .Concat(zoho.Select(p => (p.Date, Row: new[]
                    {
                        Day(p.Date), Of(p.AccountId).Name, Of(p.AccountId).Org, "zoho", p.InvoiceNumbers ?? "", Amount(p.AmountCents),
                        p.Mode ?? "", p.Number,
                    })))
                    .OrderBy(x => x.Item1).Select(x => x.Row).ToList();
                return (Build(["Date", "Practice", "Customer number", "Source", "Invoice", "Amount", "Method", "Reference"], rows, [5]), rows.Count);
            }
            case "refunds":
            {
                var refunds = await db.BillingRefunds.AsNoTracking().Where(r => r.CreatedUtc >= start && r.CreatedUtc < end).OrderBy(r => r.CreatedUtc).ToListAsync(ct);
                var invoices = await InvoiceNumbersAsync(db, refunds.Select(r => r.BillingInvoiceId), ct);
                var rows = refunds.Select(r => new[]
                {
                    Day(r.CreatedUtc), Of(r.AccountId).Name, Of(r.AccountId).Org, r.BillingInvoiceId is { } id ? invoices.GetValueOrDefault(id, "") : "",
                    Amount(r.AmountCents), r.Status, r.Reason ?? "", r.StripeRefundId,
                }).ToList();
                return (Build(["Date", "Practice", "Customer number", "Invoice", "Amount", "Status", "Reason", "Stripe id"], rows, [4]), rows.Count);
            }
            case "credit-notes":
            {
                var notes = await db.BillingCreditNotes.AsNoTracking().Where(n => n.CreatedUtc >= start && n.CreatedUtc < end).ToListAsync(ct);
                var zoho = await db.ImportedInvoices.AsNoTracking().Where(i => i.Date >= start && i.Date < end && i.Kind == ImportedDocumentKinds.CreditNote).ToListAsync(ct);
                var invoices = await InvoiceNumbersAsync(db, notes.Select(n => n.BillingInvoiceId), ct);
                var rows = notes.Select(n => (n.CreatedUtc, Row: new[]
                    {
                        Day(n.CreatedUtc), n.Number ?? n.StripeCreditNoteId, Of(n.AccountId).Name, Of(n.AccountId).Org, "stripe",
                        n.BillingInvoiceId is { } id ? invoices.GetValueOrDefault(id, n.StripeInvoiceId ?? "") : n.StripeInvoiceId ?? "",
                        Amount(n.AmountCents), ModeLabel(n.Mode), n.Status, n.Reason ?? "",
                    }))
                    .Concat(zoho.Select(i => (i.Date, Row: new[]
                    {
                        Day(i.Date), i.Number, Of(i.AccountId).Name, Of(i.AccountId).Org, "zoho", "", Amount(i.TotalIncGstCents),
                        "Credit", i.Status, "",
                    })))
                    .OrderBy(x => x.Item1).Select(x => x.Row).ToList();
                return (Build(["Date", "Number", "Practice", "Customer number", "Source", "Invoice", "Amount", "Type", "Status", "Reason"], rows, [6]), rows.Count);
            }
            case "xero":
            {
                // Xero's sales invoice import. Unit amounts are before GST: choose "Tax exclusive" when importing.
                var invoices = await db.BillingInvoices.AsNoTracking()
                    .Where(i => i.InvoiceDate >= start && i.InvoiceDate < end && (i.Status == "open" || i.Status == "paid"))
                    .OrderBy(i => i.InvoiceDate).ToListAsync(ct);
                var rows = invoices.Select(i => new[]
                {
                    Of(i.AccountId).Name, Of(i.AccountId).Email ?? "", i.Number ?? i.StripeInvoiceId, XeroDay(i.InvoiceDate),
                    XeroDay(i.DueOn), XeroDescription(i), "1", Amount(i.AmountExGstCents), settings.AccountCodeFor(i.Kind),
                    "GST on Income", "AUD",
                }).ToList();
                return (Build(["ContactName", "EmailAddress", "InvoiceNumber", "InvoiceDate", "DueDate", "Description", "Quantity",
                    "UnitAmount", "AccountCode", "TaxType", "Currency"], rows, [6, 7]), rows.Count);
            }
            case "transactions":
            {
                var rows = new List<(DateTime When, string[] Row)>();
                foreach (var i in await db.BillingInvoices.AsNoTracking().Where(i => i.InvoiceDate >= start && i.InvoiceDate < end && i.Status != "draft").ToListAsync(ct))
                    rows.Add((i.InvoiceDate, [Day(i.InvoiceDate), "Invoice", Of(i.AccountId).Name, Of(i.AccountId).Org, "stripe",
                        i.Number ?? i.StripeInvoiceId, Amount(i.AmountExGstCents), Amount(i.GstCents), Amount(i.TotalIncGstCents), i.Status, i.StripeInvoiceId]));
                foreach (var i in await db.BillingInvoices.AsNoTracking().Where(i => i.PaidUtc >= start && i.PaidUtc < end && i.AmountPaidCents > 0).ToListAsync(ct))
                    rows.Add((i.PaidUtc!.Value, [Day(i.PaidUtc), "Payment", Of(i.AccountId).Name, Of(i.AccountId).Org, "stripe",
                        i.Number ?? i.StripeInvoiceId, "", "", Amount(i.AmountPaidCents), "paid", i.PaymentIntentId ?? i.ChargeId ?? ""]));
                foreach (var r in await db.BillingRefunds.AsNoTracking().Where(r => r.CreatedUtc >= start && r.CreatedUtc < end).ToListAsync(ct))
                    rows.Add((r.CreatedUtc, [Day(r.CreatedUtc), "Refund", Of(r.AccountId).Name, Of(r.AccountId).Org, "stripe", "", "", "",
                        Amount(-r.AmountCents), r.Status, r.StripeRefundId]));
                foreach (var n in await db.BillingCreditNotes.AsNoTracking().Where(n => n.CreatedUtc >= start && n.CreatedUtc < end).ToListAsync(ct))
                    rows.Add((n.CreatedUtc, [Day(n.CreatedUtc), "Credit note", Of(n.AccountId).Name, Of(n.AccountId).Org, "stripe",
                        n.Number ?? n.StripeCreditNoteId, "", "", Amount(-n.AmountCents), n.Status, n.StripeCreditNoteId]));
                foreach (var i in await db.ImportedInvoices.AsNoTracking().Where(i => i.Date >= start && i.Date < end).ToListAsync(ct))
                {
                    var credit = i.Kind == ImportedDocumentKinds.CreditNote;
                    rows.Add((i.Date, [Day(i.Date), credit ? "Credit note" : "Invoice", Of(i.AccountId).Name, Of(i.AccountId).Org, "zoho",
                        i.Number, "", "", Amount(credit ? -i.TotalIncGstCents : i.TotalIncGstCents), i.Status, ""]));
                }
                foreach (var p in await db.ImportedPayments.AsNoTracking().Where(p => p.Date >= start && p.Date < end).ToListAsync(ct))
                    rows.Add((p.Date, [Day(p.Date), "Payment", Of(p.AccountId).Name, Of(p.AccountId).Org, "zoho", p.InvoiceNumbers ?? "",
                        "", "", Amount(p.AmountCents), "paid", p.Number]));
                var ordered = rows.OrderBy(r => r.When).Select(r => r.Row).ToList();
                return (Build(["Date", "Type", "Practice", "Customer number", "Source", "Reference", "Amount ex GST", "GST",
                    "Amount", "Status", "Stripe or Zoho id"], ordered, [6, 7, 8]), ordered.Count);
            }
            default:
                throw new ArgumentException("Unknown export.");
        }
    }

    /// <summary>The GST inside a total that includes it (1/11), for Zoho rows that only have the total.</summary>
    private static long GstIn(long totalIncGst) => (long)Math.Round(totalIncGst / 11m, MidpointRounding.AwayFromZero);

    private static string XeroDescription(BillingInvoice i) =>
        (i.Kind switch
        {
            InvoiceKinds.Credits => "Kavanii credits",
            InvoiceKinds.OneOff => "Kavanii charge",
            _ => "Kavanii subscription",
        }) + (string.IsNullOrWhiteSpace(i.Description) ? "" : ": " + i.Description) + $" ({i.Number ?? i.StripeInvoiceId})";

    private static string ModeLabel(string mode) => mode switch
    {
        CreditNoteModes.Refund => "Refund",
        CreditNoteModes.Credit => "Credit",
        _ => "Lowered amount owed",
    };

    private static async Task<Dictionary<long, string>> InvoiceNumbersAsync(BackOfficeDbContext db, IEnumerable<long?> ids,
        CancellationToken ct)
    {
        var wanted = ids.OfType<long>().Distinct().ToList();
        return (await db.BillingInvoices.AsNoTracking().Where(i => wanted.Contains(i.Id)).Select(i => new { i.Id, i.Number, i.StripeInvoiceId }).ToListAsync(ct))
            .ToDictionary(i => i.Id, i => i.Number ?? i.StripeInvoiceId);
    }
}
