using System.Globalization;
using System.Text;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>What one move step found or changed. Problems are plain sentences naming the row.</summary>
public sealed record ZohoMoveResult(bool Preview, int Rows, int Matched, int Updated, int Skipped, IReadOnlyList<string> Problems);

/// <summary>
/// Moving every practice off Zoho Billing onto the Back Office (Stripe). Three steps, each safe to run again:
/// <list type="number">
/// <item>Refresh from Kavanii: every account not yet on Stripe takes its status, plan, places, trial end and old Zoho subscription
/// id from Kavanii (the practice sync only reads them when it first creates an account).</item>
/// <item>Zoho subscriptions CSV (Zoho Billing → Subscriptions → Export): fills in when Zoho was paid up to (Stripe's first charge
/// waits for it), monthly or yearly, what Zoho charged, and the Stripe customer Zoho used, so saved cards are reused.</item>
/// <item>Zoho invoices CSV (Zoho Billing → Invoices → Export): past invoices and what is still owed on each, kept as read-only history.</item>
/// <item>Zoho customers, credit notes and payments CSVs: ABN, billing address and billing contact; credit notes and unused credit;
/// payments received. Together with the invoices they give the reconciliation report, which must balance before cut-over.</item>
/// </list>
/// Rows are matched by the Zoho subscription id Kavanii holds for the practice, or by the Zoho customer id the subscriptions
/// import saves. Accounts already on Stripe are never changed.
/// Nothing here talks to Zoho. Every import can be previewed first: preview reports what would change and saves nothing.
/// </summary>
public sealed class ZohoMove(BackOfficeDbContext db, KavaniiServiceClient kavanii, IStripeGateway stripe, BillingService billing,
    TimeProvider clock, ILogger<ZohoMove> logger)
{
    public const int MaxRows = 20000;
    public const int MaxProblems = 200;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    // ---------- 1. Refresh from Kavanii ----------

    public async Task<ZohoMoveResult> RefreshFromKavaniiAsync(bool preview, CancellationToken ct)
    {
        if (!kavanii.IsConfigured) throw new KavaniiServiceException("The Kavanii connection isn't set up on this server.");
        var accounts = await db.BillingAccounts.Where(a => a.StripeSubscriptionId == null).OrderBy(a => a.CreatedUtc).ToListAsync(ct);
        var plans = await db.Plans.AsNoTracking().Select(p => p.Code).ToListAsync(ct);
        var problems = new List<string>();
        int matched = 0, updated = 0, skipped = 0;
        foreach (var account in accounts)
        {
            KavaniiPracticeSummary? summary;
            try
            {
                summary = await kavanii.GetPracticeSummaryAsync(account.PracticeId, ct);
            }
            catch (KavaniiServiceException e)
            {
                skipped++;
                Note(problems, $"{account.PracticeName}: Kavanii couldn't be read ({e.Message}).");
                continue;
            }
            var sub = summary?.Subscription;
            if (sub is null)
            {
                skipped++;
                Note(problems, $"{account.PracticeName}: Kavanii has no subscription details for this practice.");
                continue;
            }
            matched++;
            var before = Snapshot(account);
            account.Status = BillingStatuses.FromKavanii(sub.Status);
            if (sub.PlanCode is { } code && plans.Contains(code.Trim().ToUpperInvariant()))
                account.PlanCode = code.Trim().ToUpperInvariant();
            if (sub.Places is > 0 and var places) account.Places = places;
            if (sub.TrialEndsAt is { } t && t.Year > 2000) account.TrialEndsUtc = AsUtc(t);
            if (ZohoId(sub.Id) is { } zohoId)
            {
                account.ZohoSubscriptionId = zohoId;
                account.MovedFromZohoUtc ??= Now;
            }
            if (Snapshot(account) != before)
            {
                updated++;
                account.UpdatedUtc = Now;
            }
        }
        if (!preview) await db.SaveChangesAsync(ct);
        else db.ChangeTracker.Clear();
        return new ZohoMoveResult(preview, accounts.Count, matched, updated, skipped, problems);
    }

    /// <summary>Kavanii's subscription id is Zoho's, unless it's empty or the old placeholder "string".</summary>
    public static string? ZohoId(string? id)
    {
        var value = (id ?? "").Trim();
        return value.Length == 0 || value.Equals("string", StringComparison.OrdinalIgnoreCase) || value.Length > 100 ? null : value;
    }

    // ---------- 2. Zoho subscriptions CSV ----------

    private static readonly string[] SubscriptionIdColumns = ["subscription id", "subscription_id", "subscriptionid"];
    private static readonly string[] StatusColumns = ["status", "subscription status"];
    private static readonly string[] NextBillingColumns = ["next billing date", "next billing at", "next_billing_at", "current term ends at", "current term end date"];
    private static readonly string[] IntervalUnitColumns = ["interval unit", "interval_unit", "billing frequency unit", "billing cycle"];
    private static readonly string[] PlanCodeColumns = ["plan code", "plan_code"];
    private static readonly string[] AmountColumns = ["amount", "subscription amount", "total", "sub total", "recurring amount"];
    private static readonly string[] EmailColumns = ["email", "customer email", "email id", "customer email id"];
    private static readonly string[] StripeCustomerColumns = ["stripe customer id", "gateway customer id", "payment gateway customer id"];
    private static readonly string[] CustomerIdColumns = ["customer id", "customer_id", "customerid"];

    public async Task<ZohoMoveResult> ImportSubscriptionsAsync(string csv, bool preview, CancellationToken ct)
    {
        var table = ZohoCsv.Parse(csv, MaxRows);
        var id = table.Column(SubscriptionIdColumns)
                 ?? throw new ZohoImportException("This file has no \"Subscription ID\" column. Export Subscriptions from Zoho Billing as CSV and try again.");
        var status = table.Column(StatusColumns);
        var next = table.Column(NextBillingColumns);
        var unit = table.Column(IntervalUnitColumns);
        var plan = table.Column(PlanCodeColumns);
        var amount = table.Column(AmountColumns);
        var email = table.Column(EmailColumns);
        var stripeCustomer = table.Column(StripeCustomerColumns);
        var customerId = table.Column(CustomerIdColumns);

        var accounts = await db.BillingAccounts.Where(a => a.ZohoSubscriptionId != null).ToListAsync(ct);
        var byZohoId = accounts.GroupBy(a => a.ZohoSubscriptionId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var plans = await db.Plans.AsNoTracking().Select(p => p.Code).ToListAsync(ct);
        var problems = new List<string>();
        int matched = 0, updated = 0, skipped = 0;

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var line = r + 2; // the header is line 1
            var zohoId = ZohoId(row.Get(id));
            if (zohoId is null || !byZohoId.TryGetValue(zohoId, out var account))
            {
                skipped++;
                Note(problems, $"Line {line}: no practice has Zoho subscription {row.Get(id) ?? "(blank)"}. Run \"Refresh from Kavanii\" first, or check the practice in Kavanii.");
                continue;
            }
            matched++;
            if (account.StripeSubscriptionId is not null)
            {
                skipped++;
                Note(problems, $"Line {line}: {account.PracticeName} already pays through Stripe, so it was left as it is.");
                continue;
            }

            var before = Snapshot(account);
            if (ZohoStatus(row.Get(status)) is { } s)
            {
                account.Status = s.Status;
                account.CancelAtPeriodEnd = s.CancelAtPeriodEnd;
            }
            if (ZohoCsv.Date(row.Get(next)) is { } paidTo) account.CurrentPeriodEndUtc = paidTo;
            else if (next is not null && !string.IsNullOrWhiteSpace(row.Get(next)))
                Note(problems, $"Line {line}: \"{row.Get(next)}\" isn't a date Kavanii can read; the paid-to date wasn't changed.");
            var u = (row.Get(unit) ?? "").Trim().ToLowerInvariant();
            if (u.StartsWith("year") || u is "annually" or "annual") account.Interval = BillingIntervals.Year;
            else if (u.StartsWith("month") || u is "monthly") account.Interval = BillingIntervals.Month;
            if (row.Get(plan) is { } p && plans.Contains(p.Trim().ToUpperInvariant())) account.PlanCode = p.Trim().ToUpperInvariant();
            if (ZohoCsv.Cents(row.Get(amount)) is { } cents) account.ZohoAmountCents = cents;
            if (ZohoId(row.Get(customerId)) is { } zohoCustomer) account.ZohoCustomerId = zohoCustomer;
            account.MovedFromZohoUtc ??= Now;

            if (account.StripeCustomerId is null)
            {
                var given = (row.Get(stripeCustomer) ?? "").Trim();
                if (given.StartsWith("cus_", StringComparison.Ordinal) && given.Length <= 100) account.StripeCustomerId = given;
                else if (!preview && stripe.IsConfigured && (row.Get(email) ?? "").Trim() is { Length: > 3 } address)
                {
                    try
                    {
                        account.StripeCustomerId = await stripe.FindCustomerIdByEmailAsync(address, ct);
                        if (account.StripeCustomerId is null)
                            Note(problems, $"Line {line}: {account.PracticeName}: no single Stripe customer has that email, so the owner adds their card again.");
                    }
                    catch (StripeGatewayException e)
                    {
                        Note(problems, $"Line {line}: {account.PracticeName}: Stripe couldn't be searched ({e.Message}).");
                    }
                }
            }

            if (Snapshot(account) != before)
            {
                updated++;
                account.UpdatedUtc = Now;
                if (!preview && BillingService.PayloadFor(account) != before.Payload) await billing.EnqueuePushAsync(account, ct);
            }
        }

        if (!preview) await db.SaveChangesAsync(ct);
        else db.ChangeTracker.Clear();
        logger.LogInformation("Zoho subscriptions import ({Mode}): {Rows} rows, {Matched} matched, {Updated} updated",
            preview ? "preview" : "saved", table.Rows.Count, matched, updated);
        return new ZohoMoveResult(preview, table.Rows.Count, matched, updated, skipped, problems);
    }

    /// <summary>Zoho's subscription status to ours, and whether it ends at the period end. Null = unknown, left alone.</summary>
    public static (string Status, bool CancelAtPeriodEnd)? ZohoStatus(string? value) => (value ?? "").Trim().ToLowerInvariant().Replace(' ', '_') switch
    {
        "live" or "active" or "future" => (BillingStatuses.Active, false),
        "non_renewing" => (BillingStatuses.CancellationScheduled, true),
        "trial" or "in_trial" => (BillingStatuses.Trial, false),
        "unpaid" or "dunning" or "past_due" or "payment_due" => (BillingStatuses.PastDue, false),
        "cancelled" or "canceled" or "cancelled_from_dunning" or "expired" => (BillingStatuses.Cancelled, false),
        "trial_expired" => (BillingStatuses.TrialExpired, false),
        _ => null,
    };

    // ---------- 3. Zoho invoices and credit notes CSVs ----------

    private static readonly string[] InvoiceNumberColumns = ["invoice number", "invoice#", "invoice no", "invoice_number"];
    private static readonly string[] InvoiceDateColumns = ["invoice date", "date", "invoice_date"];
    private static readonly string[] TotalColumns = ["total", "invoice total", "credit note total", "amount", "total (bcy)", "total (fcy)"];
    private static readonly string[] BalanceColumns = ["balance", "balance due", "balance (bcy)", "balance (fcy)", "credits remaining", "unused credits"];
    private static readonly string[] InvoiceStatusColumns = ["invoice status", "credit note status", "status"];
    private static readonly string[] CreditNoteNumberColumns = ["credit note number", "creditnote number", "credit note#", "credit note no", "creditnote_number"];
    private static readonly string[] CreditNoteDateColumns = ["credit note date", "date", "creditnote_date"];

    public Task<ZohoMoveResult> ImportInvoicesAsync(string csv, bool preview, CancellationToken ct) =>
        ImportDocumentsAsync(csv, preview, ImportedDocumentKinds.Invoice, InvoiceNumberColumns, InvoiceDateColumns,
            "Invoices", "Invoice Number", "Invoice Date", ct);

    public Task<ZohoMoveResult> ImportCreditNotesAsync(string csv, bool preview, CancellationToken ct) =>
        ImportDocumentsAsync(csv, preview, ImportedDocumentKinds.CreditNote, CreditNoteNumberColumns, CreditNoteDateColumns,
            "Credit Notes", "Credit Note Number", "Credit Note Date", ct);

    /// <summary>
    /// Invoices or credit notes, kept as read-only history. A row already imported is updated (its status and balance may have
    /// changed since the last export), so a fresh export can be imported again just before cut-over.
    /// </summary>
    private async Task<ZohoMoveResult> ImportDocumentsAsync(string csv, bool preview, string kind, string[] numberColumns,
        string[] dateColumns, string exportName, string numberName, string dateName, CancellationToken ct)
    {
        var table = ZohoCsv.Parse(csv, MaxRows);
        var number = table.Column(numberColumns)
                     ?? throw new ZohoImportException($"This file has no \"{numberName}\" column. Export {exportName} from Zoho Billing as CSV and try again.");
        var match = Matcher.For(table)
                    ?? throw new ZohoImportException("This file has no \"Subscription ID\" or \"Customer ID\" column, so its rows can't be matched to practices. Include one in the export and try again.");
        var date = table.Column(dateColumns) ?? throw new ZohoImportException($"This file has no \"{dateName}\" column.");
        var total = table.Column(TotalColumns) ?? throw new ZohoImportException("This file has no \"Total\" column.");
        var balance = table.Column(BalanceColumns);
        var status = table.Column(InvoiceStatusColumns);

        var accounts = await AccountLookupAsync(ct);
        var existing = await db.ImportedInvoices.Where(i => i.Source == "zoho" && i.Kind == kind).ToListAsync(ct);
        var byKey = existing.GroupBy(i => (i.AccountId, i.Number.ToUpperInvariant())).ToDictionary(g => g.Key, g => g.First());
        var seen = new HashSet<(Guid, string)>();
        var problems = new List<string>();
        int matched = 0, changed = 0, skipped = 0;

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var line = r + 2;
            if (match.Find(row, accounts) is not { } accountId)
            {
                skipped++;
                Note(problems, $"Line {line}: no practice matches {match.Describe(row)}.");
                continue;
            }
            matched++;
            var no = Cut((row.Get(number) ?? "").Trim(), 60);
            var when = ZohoCsv.Date(row.Get(date));
            var cents = ZohoCsv.Cents(row.Get(total));
            if (no.Length == 0 || when is null || cents is null)
            {
                skipped++;
                Note(problems, $"Line {line}: the number, date or total is missing or can't be read.");
                continue;
            }
            var key = (accountId, no.ToUpperInvariant());
            if (!seen.Add(key))
            {
                skipped++;
                Note(problems, $"Line {line}: {no} is in the file twice; the first one was used.");
                continue;
            }
            var docStatus = InvoiceStatus(row.Get(status));
            var owed = balance is null ? (docStatus is "paid" or "void" ? 0 : cents.Value) : ZohoCsv.Cents(row.Get(balance)) ?? 0;
            if (docStatus == "void") owed = 0;
            if (byKey.TryGetValue(key, out var doc))
            {
                if (doc.Status == docStatus && doc.BalanceCents == owed && doc.TotalIncGstCents == cents.Value && doc.Date == when.Value)
                    continue;
                changed++;
                if (!preview)
                {
                    doc.Status = docStatus;
                    doc.BalanceCents = owed;
                    doc.TotalIncGstCents = cents.Value;
                    doc.Date = when.Value;
                    doc.ImportedUtc = Now;
                }
                continue;
            }
            changed++;
            if (!preview)
                db.ImportedInvoices.Add(new ImportedInvoice
                {
                    AccountId = accountId, Source = "zoho", Kind = kind, Number = no, Date = when.Value, TotalIncGstCents = cents.Value,
                    BalanceCents = owed, Status = docStatus, ImportedUtc = Now,
                });
        }

        if (!preview) await db.SaveChangesAsync(ct);
        else db.ChangeTracker.Clear();
        return new ZohoMoveResult(preview, table.Rows.Count, matched, changed, skipped, problems);
    }

    // ---------- 4. Zoho payments CSV ----------

    private static readonly string[] PaymentNumberColumns = ["payment number", "payment#", "payment no", "payment id", "payment_number"];
    private static readonly string[] PaymentDateColumns = ["date", "payment date", "payment_date"];
    private static readonly string[] PaymentAmountColumns = ["amount", "payment amount", "amount (bcy)", "amount received"];
    private static readonly string[] PaymentModeColumns = ["mode", "payment mode", "payment method"];
    private static readonly string[] PaymentInvoiceColumns = ["invoice number", "invoice#", "invoice numbers", "invoice no"];

    public async Task<ZohoMoveResult> ImportPaymentsAsync(string csv, bool preview, CancellationToken ct)
    {
        var table = ZohoCsv.Parse(csv, MaxRows);
        var number = table.Column(PaymentNumberColumns)
                     ?? throw new ZohoImportException("This file has no \"Payment Number\" column. Export Payments Received from Zoho Billing as CSV and try again.");
        var match = Matcher.For(table)
                    ?? throw new ZohoImportException("This file has no \"Subscription ID\" or \"Customer ID\" column, so its rows can't be matched to practices. Include one in the export and try again.");
        var date = table.Column(PaymentDateColumns) ?? throw new ZohoImportException("This file has no \"Date\" column.");
        var amount = table.Column(PaymentAmountColumns) ?? throw new ZohoImportException("This file has no \"Amount\" column.");
        var mode = table.Column(PaymentModeColumns);
        var invoices = table.Column(PaymentInvoiceColumns);

        var accounts = await AccountLookupAsync(ct);
        var existing = (await db.ImportedPayments.AsNoTracking().Where(p => p.Source == "zoho")
                .Select(p => new { p.AccountId, p.Number }).ToListAsync(ct))
            .Select(p => (p.AccountId, p.Number.ToUpperInvariant())).ToHashSet();
        var problems = new List<string>();
        int matched = 0, added = 0, skipped = 0;
        // Zoho writes one row per invoice a payment was applied to: those rows are joined into one payment.
        var pending = new Dictionary<(Guid, string), ImportedPayment>();

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var line = r + 2;
            if (match.Find(row, accounts) is not { } accountId)
            {
                skipped++;
                Note(problems, $"Line {line}: no practice matches {match.Describe(row)}.");
                continue;
            }
            matched++;
            var no = Cut((row.Get(number) ?? "").Trim(), 60);
            var when = ZohoCsv.Date(row.Get(date));
            var cents = ZohoCsv.Cents(row.Get(amount));
            if (no.Length == 0 || when is null || cents is null)
            {
                skipped++;
                Note(problems, $"Line {line}: the payment number, date or amount is missing or can't be read.");
                continue;
            }
            var key = (accountId, no.ToUpperInvariant());
            if (existing.Contains(key))
            {
                skipped++; // imported before
                continue;
            }
            var invoice = (row.Get(invoices) ?? "").Trim();
            if (pending.TryGetValue(key, out var same))
            {
                if (invoice.Length > 0 && !(same.InvoiceNumbers ?? "").Split(", ").Contains(invoice))
                    same.InvoiceNumbers = Cut(string.IsNullOrEmpty(same.InvoiceNumbers) ? invoice : same.InvoiceNumbers + ", " + invoice, 500);
                continue;
            }
            added++;
            pending[key] = new ImportedPayment
            {
                AccountId = accountId, Source = "zoho", Number = no, Date = when.Value, AmountCents = cents.Value,
                Mode = row.Get(mode) is { } m ? Cut(m, 60) : null, InvoiceNumbers = invoice.Length > 0 ? Cut(invoice, 500) : null,
                ImportedUtc = Now,
            };
        }

        if (!preview)
        {
            db.ImportedPayments.AddRange(pending.Values);
            await db.SaveChangesAsync(ct);
        }
        return new ZohoMoveResult(preview, table.Rows.Count, matched, added, skipped, problems);
    }

    // ---------- 5. Zoho customers CSV ----------

    private static readonly string[] CustomerNameColumns = ["display name", "customer name", "contact name", "company name"];
    private static readonly string[] CustomerEmailColumns = ["email", "emailid", "email id", "customer email"];
    private static readonly string[] CustomerPhoneColumns = ["phone", "mobile phone", "mobile", "work phone"];
    private static readonly string[] AbnColumns = ["abn", "tax registration number", "tax reg. no.", "tax reg no", "tax id", "trn"];
    private static readonly string[] StreetColumns = ["billing address", "billing street", "billing street1", "billing address line 1"];
    private static readonly string[] Street2Columns = ["billing street2", "billing address line 2", "billing address2"];
    private static readonly string[] CityColumns = ["billing city", "billing suburb"];
    private static readonly string[] StateColumns = ["billing state"];
    private static readonly string[] PostcodeColumns = ["billing code", "billing zip", "billing postcode", "billing zip code"];
    private static readonly string[] CountryColumns = ["billing country"];

    /// <summary>
    /// ABN, billing address and the billing contact for each practice. Values already typed in by staff are kept: the file only
    /// fills what is blank, apart from the billing contact, which is added once (matched by email).
    /// </summary>
    public async Task<ZohoMoveResult> ImportCustomersAsync(string csv, bool preview, CancellationToken ct)
    {
        var table = ZohoCsv.Parse(csv, MaxRows);
        var id = table.Column(CustomerIdColumns)
                 ?? throw new ZohoImportException("This file has no \"Customer ID\" column. Export Customers from Zoho Billing as CSV and try again.");
        var name = table.Column(CustomerNameColumns);
        var email = table.Column(CustomerEmailColumns);
        var phone = table.Column(CustomerPhoneColumns);
        var abn = table.Column(AbnColumns);
        int? street = table.Column(StreetColumns), street2 = table.Column(Street2Columns), city = table.Column(CityColumns),
            state = table.Column(StateColumns), postcode = table.Column(PostcodeColumns), country = table.Column(CountryColumns);

        var accounts = await db.BillingAccounts.Where(a => a.ZohoCustomerId != null).ToListAsync(ct);
        var byCustomer = accounts.GroupBy(a => a.ZohoCustomerId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ids = accounts.Select(a => a.Id).ToList();
        var contacts = await db.Set<Customers.CustomerContact>().Where(c => ids.Contains(c.AccountId) && !c.IsArchived).ToListAsync(ct);
        var problems = new List<string>();
        int matched = 0, updated = 0, skipped = 0;

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var line = r + 2;
            if (ZohoId(row.Get(id)) is not { } customerId || !byCustomer.TryGetValue(customerId, out var account))
            {
                skipped++;
                Note(problems, $"Line {line}: no practice has Zoho customer {row.Get(id) ?? "(blank)"}. Import the subscriptions file first; it links each practice to its Zoho customer.");
                continue;
            }
            matched++;
            var changed = false;
            if (account.Abn is null && row.Get(abn) is { } rawAbn)
            {
                if (Abn(rawAbn) is { } good) { account.Abn = good; changed = true; }
                else Note(problems, $"Line {line}: {account.PracticeName}: \"{rawAbn}\" isn't a valid ABN, so it wasn't saved.");
            }
            if (account.BillingAddress is null)
            {
                var address = string.Join("\n", new[]
                {
                    row.Get(street), row.Get(street2),
                    string.Join(" ", new[] { row.Get(city), row.Get(state), row.Get(postcode) }.Where(v => v is not null)),
                    row.Get(country),
                }.Where(v => !string.IsNullOrWhiteSpace(v)));
                if (address.Length > 0) { account.BillingAddress = Cut(address, 500); changed = true; }
            }
            var mail = (row.Get(email) ?? "").Trim();
            if (mail.Length is > 3 and <= 254 && mail.Contains('@'))
            {
                if (account.BillingEmail is null) { account.BillingEmail = mail; changed = true; }
                if (!contacts.Any(c => c.AccountId == account.Id && string.Equals(c.Email, mail, StringComparison.OrdinalIgnoreCase)))
                {
                    var contact = new Customers.CustomerContact
                    {
                        AccountId = account.Id, Name = Cut(row.Get(name) ?? mail, 120), Email = mail,
                        Phone = row.Get(phone) is { } ph ? Cut(ph, 40) : null,
                        PhoneDigits = row.Get(phone) is { } pd ? Cut(new string(pd.Where(char.IsAsciiDigit).ToArray()), 20) : null,
                        Role = Customers.ContactRoles.Billing, Notes = "From Zoho Billing", CreatedUtc = Now, UpdatedUtc = Now,
                    };
                    contacts.Add(contact);
                    if (!preview) db.Add(contact);
                    changed = true;
                }
            }
            if (changed)
            {
                updated++;
                account.UpdatedUtc = Now;
            }
        }

        if (!preview) await db.SaveChangesAsync(ct);
        else db.ChangeTracker.Clear();
        return new ZohoMoveResult(preview, table.Rows.Count, matched, updated, skipped, problems);
    }

    /// <summary>An 11-digit ABN that passes the ATO check-digit test, without spaces; otherwise null.</summary>
    public static string? Abn(string? value)
    {
        var digits = new string((value ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length != 11) return null;
        int[] weights = [10, 1, 3, 5, 7, 9, 11, 13, 15, 17, 19];
        var sum = 0;
        for (var i = 0; i < 11; i++)
            sum += ((digits[i] - '0') - (i == 0 ? 1 : 0)) * weights[i];
        return sum % 89 == 0 ? digits : null;
    }

    // ---------- 6. Reconciliation ----------

    /// <summary>
    /// For every practice moved from Zoho: what Zoho invoiced, what was paid, what was credited, and what Zoho says is still
    /// owed. The amounts must agree (invoiced − paid − credit used = owed) and every practice must be ready for Stripe before
    /// the cut-over date is set.
    /// </summary>
    public async Task<ZohoReconciliation> ReconcileAsync(CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking()
            .Where(a => a.ZohoSubscriptionId != null || a.ZohoCustomerId != null || a.MovedFromZohoUtc != null)
            .OrderBy(a => a.PracticeName).ToListAsync(ct);
        var ids = accounts.Select(a => a.Id).ToList();
        var docs = await db.ImportedInvoices.AsNoTracking().Where(i => i.Source == "zoho" && ids.Contains(i.AccountId)).ToListAsync(ct);
        var payments = await db.ImportedPayments.AsNoTracking().Where(p => p.Source == "zoho" && ids.Contains(p.AccountId)).ToListAsync(ct);
        var rows = new List<ZohoReconciliationRow>();
        foreach (var a in accounts)
        {
            var invoices = docs.Where(d => d.AccountId == a.Id && d.Kind == ImportedDocumentKinds.Invoice && d.Status != "void").ToList();
            var credits = docs.Where(d => d.AccountId == a.Id && d.Kind == ImportedDocumentKinds.CreditNote && d.Status != "void").ToList();
            long invoiced = invoices.Sum(i => i.TotalIncGstCents), owed = invoices.Sum(i => i.BalanceCents);
            long credited = credits.Sum(c => c.TotalIncGstCents), unused = credits.Sum(c => c.BalanceCents);
            long paid = payments.Where(p => p.AccountId == a.Id).Sum(p => p.AmountCents);
            var difference = invoiced - paid - (credited - unused) - owed;
            var issues = new List<string>();
            if (difference != 0) issues.Add("amounts don't agree");
            if (owed > 0) issues.Add("owes money");
            if (unused > 0) issues.Add("has unused credit");
            if (a.StripeSubscriptionId is null)
            {
                if (BillingStatuses.PayingStatuses.Contains(a.Status) && a.CurrentPeriodEndUtc is null) issues.Add("no paid-to date");
                if (BillingStatuses.PayingStatuses.Contains(a.Status) && a.StripeCustomerId is null) issues.Add("no Stripe customer");
                if (a.ZohoAmountCents is null && BillingStatuses.PayingStatuses.Contains(a.Status)) issues.Add("not in the subscriptions file");
            }
            rows.Add(new ZohoReconciliationRow(a.Id, a.PracticeName, a.Status, a.ZohoSubscriptionId, a.ZohoCustomerId,
                a.CurrentPeriodEndUtc, a.StripeCustomerId is not null, a.StripeSubscriptionId is not null, invoices.Count, invoiced,
                paid, credited, unused, owed, difference, issues));
        }
        var blocking = rows.Count(r => r.Issues.Any(i => i is "amounts don't agree" or "no paid-to date" or "not in the subscriptions file"));
        return new ZohoReconciliation(Now, rows.Count, rows.Sum(r => r.InvoicedCents), rows.Sum(r => r.PaidCents),
            rows.Sum(r => r.CreditedCents), rows.Sum(r => r.UnusedCreditCents), rows.Sum(r => r.OwedCents),
            rows.Count(r => r.DifferenceCents != 0), blocking, blocking == 0 && rows.Count > 0, rows);
    }

    /// <summary>The reconciliation as a CSV file for finance (amounts in dollars).</summary>
    public static string ReconciliationCsv(ZohoReconciliation report)
    {
        static string Q(string? v) => v is null ? "" : v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : CsvSafe(v);
        static string D(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        var sb = new StringBuilder("Practice,Status,Zoho subscription,Zoho customer,Paid to,Stripe customer,Invoices,Invoiced,Paid,Credited,Unused credit,Owed,Difference,Issues\r\n");
        foreach (var r in report.Rows)
            sb.Append(Q(r.PracticeName)).Append(',').Append(r.Status).Append(',').Append(Q(r.ZohoSubscriptionId)).Append(',')
              .Append(Q(r.ZohoCustomerId)).Append(',').Append(r.PaidToUtc?.ToString("yyyy-MM-dd") ?? "").Append(',')
              .Append(r.HasStripeCustomer ? "yes" : "no").Append(',').Append(r.InvoiceCount).Append(',').Append(D(r.InvoicedCents)).Append(',')
              .Append(D(r.PaidCents)).Append(',').Append(D(r.CreditedCents)).Append(',').Append(D(r.UnusedCreditCents)).Append(',')
              .Append(D(r.OwedCents)).Append(',').Append(D(r.DifferenceCents)).Append(',').Append(Q(string.Join("; ", r.Issues))).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>A text cell that a spreadsheet would run as a formula gets a leading apostrophe.</summary>
    private static string CsvSafe(string v) => v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' ? "'" + v : v;

    // ---------- matching ----------

    private sealed record AccountLookup(Dictionary<string, Guid> BySubscription, Dictionary<string, Guid> ByCustomer);

    private async Task<AccountLookup> AccountLookupAsync(CancellationToken ct)
    {
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => a.ZohoSubscriptionId != null || a.ZohoCustomerId != null)
            .Select(a => new { a.Id, a.ZohoSubscriptionId, a.ZohoCustomerId }).ToListAsync(ct);
        return new AccountLookup(
            accounts.Where(a => a.ZohoSubscriptionId != null).GroupBy(a => a.ZohoSubscriptionId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase),
            accounts.Where(a => a.ZohoCustomerId != null).GroupBy(a => a.ZohoCustomerId!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Finds a row's practice by its Zoho subscription id, or else its Zoho customer id.</summary>
    private sealed record Matcher(int? Subscription, int? Customer)
    {
        public static Matcher? For(ZohoCsv table)
        {
            var sub = table.Column(SubscriptionIdColumns);
            var customer = table.Column(CustomerIdColumns);
            return sub is null && customer is null ? null : new Matcher(sub, customer);
        }

        public Guid? Find(ZohoCsv.Row row, AccountLookup accounts) =>
            ZohoId(row.Get(Subscription)) is { } s && accounts.BySubscription.TryGetValue(s, out var a) ? a
            : ZohoId(row.Get(Customer)) is { } c && accounts.ByCustomer.TryGetValue(c, out var b) ? b
            : null;

        public string Describe(ZohoCsv.Row row) =>
            row.Get(Subscription) is { } s ? $"Zoho subscription {s}"
            : row.Get(Customer) is { } c ? $"Zoho customer {c}"
            : "a blank subscription and customer id";
    }

    public static string InvoiceStatus(string? value) => (value ?? "").Trim().ToLowerInvariant() switch
    {
        "paid" or "closed" => "paid",
        "void" or "voided" => "void",
        "overdue" => "overdue",
        "" => "paid",
        _ => "open",
    };

    // ---------- helpers ----------

    private sealed record AccountSnapshot(string Status, string? PlanCode, string Interval, int Places, DateTime? TrialEnds,
        DateTime? PeriodEnd, bool Cancel, string? ZohoId, DateTime? Moved, long? Amount, string? Customer, KavaniiSubscriptionUpdate Payload);

    private static AccountSnapshot Snapshot(BillingAccount a) => new(a.Status, a.PlanCode, a.Interval, a.Places, a.TrialEndsUtc,
        a.CurrentPeriodEndUtc, a.CancelAtPeriodEnd, a.ZohoSubscriptionId, a.MovedFromZohoUtc, a.ZohoAmountCents, a.StripeCustomerId,
        BillingService.PayloadFor(a));

    private static void Note(List<string> problems, string text)
    {
        if (problems.Count < MaxProblems) problems.Add(text);
        else if (problems.Count == MaxProblems) problems.Add("…and more. Fix the lines above and run it again to see the rest.");
    }

    private static DateTime AsUtc(DateTime t) =>
        t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : DateTime.SpecifyKind(t, DateTimeKind.Utc);

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

public sealed record ZohoReconciliationRow(Guid AccountId, string PracticeName, string Status, string? ZohoSubscriptionId,
    string? ZohoCustomerId, DateTime? PaidToUtc, bool HasStripeCustomer, bool OnStripe, int InvoiceCount, long InvoicedCents,
    long PaidCents, long CreditedCents, long UnusedCreditCents, long OwedCents, long DifferenceCents, IReadOnlyList<string> Issues);

/// <summary>
/// The Zoho reconciliation. Ready is true when every practice's amounts agree and every paying practice has a paid-to date and
/// a subscriptions row; money owed and unused credit are listed for finance but don't block.
/// </summary>
public sealed record ZohoReconciliation(DateTime GeneratedUtc, int Practices, long InvoicedCents, long PaidCents, long CreditedCents,
    long UnusedCreditCents, long OwedCents, int Mismatches, int Blocking, bool Ready, IReadOnlyList<ZohoReconciliationRow> Rows);

/// <summary>An import file Kavanii can't use; the message says what to fix.</summary>
public sealed class ZohoImportException(string message) : Exception(message);

/// <summary>A small CSV reader (RFC 4180: quoted fields, doubled quotes, line breaks inside quotes) for Zoho's exports.</summary>
public sealed class ZohoCsv
{
    private readonly Dictionary<string, int> _columns;

    private ZohoCsv(Dictionary<string, int> columns, List<Row> rows)
    {
        _columns = columns;
        Rows = rows;
    }

    public IReadOnlyList<Row> Rows { get; }

    /// <summary>The first of these header names the file has (any case, spaces trimmed), or null.</summary>
    public int? Column(IEnumerable<string> names)
    {
        foreach (var name in names)
            if (_columns.TryGetValue(name, out var i)) return i;
        return null;
    }

    public sealed class Row(IReadOnlyList<string> cells)
    {
        public string? Get(int? column) => column is { } c && c < cells.Count && cells[c].Trim().Length > 0 ? cells[c].Trim() : null;
    }

    public static ZohoCsv Parse(string text, int maxRows)
    {
        var records = Records(text ?? "").ToList();
        if (records.Count == 0) throw new ZohoImportException("The file is empty.");
        var header = records[0];
        var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < header.Count; i++)
        {
            var name = header[i].Trim().TrimStart('﻿').Trim();
            if (name.Length > 0) columns.TryAdd(name, i);
        }
        var rows = records.Skip(1).Where(r => r.Any(c => c.Trim().Length > 0)).Select(r => new Row(r)).ToList();
        if (rows.Count > maxRows) throw new ZohoImportException($"The file has more than {maxRows:N0} rows. Split it and import each part.");
        return new ZohoCsv(columns, rows);
    }

    private static IEnumerable<List<string>> Records(string text)
    {
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    break;
                case ',':
                    record.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    record.Add(field.ToString());
                    field.Clear();
                    yield return record;
                    record = new List<string>();
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }
        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            yield return record;
        }
    }

    private static readonly string[] DateFormats =
        ["yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:sszzz", "dd/MM/yyyy", "d/M/yyyy", "dd MMM yyyy", "d MMM yyyy", "dd-MM-yyyy"];

    /// <summary>A Zoho date (ISO, or Australian day-first), as midnight UTC of that day. Null if it can't be read.</summary>
    public static DateTime? Date(string? value)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return null;
        if (DateTime.TryParseExact(v, DateFormats, CultureInfo.GetCultureInfo("en-AU"), DateTimeStyles.AllowWhiteSpaces, out var d))
            return DateTime.SpecifyKind(d.Date, DateTimeKind.Utc);
        return null;
    }

    /// <summary>"$1,234.50", "AUD 93.50" or "93.5" to cents. Null if it can't be read or is negative.</summary>
    public static long? Cents(string? value)
    {
        var v = new string((value ?? "").Where(ch => char.IsDigit(ch) || ch is '.' or '-').ToArray());
        return decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) && amount >= 0
            ? (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero)
            : null;
    }
}
