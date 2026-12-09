using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// Kavanii's own details printed on tax invoices (section TaxInvoice). Each is optional; a blank one is left off the invoice.
/// </summary>
public sealed class TaxInvoiceOptions
{
    public const string Section = "TaxInvoice";

    public string? LegalName { get; set; }

    public string? Abn { get; set; }

    public string? Address { get; set; }

    public string? Email { get; set; }
}

public sealed record SupplierDto(string? LegalName, string? Abn, string? Address, string? Email);

/// <summary>One invoice line, ex GST. UnitExGst is null when there is no single unit price (a pro rata charge).</summary>
public sealed record InvoiceLineDto(string Description, long Quantity, long? UnitExGst, long AmountExGst, DateTime? PeriodStart,
    DateTime? PeriodEnd, bool Proration);

/// <summary>A tax invoice: who it's from, who it's to, the lines and the totals. Cents, AUD.</summary>
public sealed record InvoiceDetailDto(InvoiceDto Invoice, SupplierDto Supplier, BillingProfileDto BillTo,
    IReadOnlyList<InvoiceLineDto> Lines, long DiscountExGst, long SubtotalExGst, long Gst, long Total, long Paid, long Due,
    DateTime? PaidAt, string? PaidWith);

/// <summary>
/// One row of the practice's subscription history. Status is completed, pending or cancelled. By is who made it, in plain
/// words (Automatic, Your practice, Kavanii support).
/// </summary>
public sealed record HistoryItemDto(DateTime At, string Event, string? PreviousPlan, string? NewPlan, DateTime? Effective,
    string Status, string? Details, string By);

public sealed record HistoryList(IReadOnlyList<HistoryItemDto> Items);

/// <summary>
/// The practice's own details as Kavanii holds them (Settings, practice details): ABN, email and address parts. Blank parts
/// are left off. Used wherever staff haven't typed a billing ABN, address or email.
/// </summary>
public sealed record PracticeDetailsRequest(string? Abn, string? Email, string? Line1, string? Line2, string? City, string? State,
    string? Postcode, string? Country);

/// <summary>
/// Billing & subscription in Kavanii (2026-12-08): one invoice as a tax invoice, and the subscription's history. Same service
/// auth as the invoice list; a practice only ever sees its own.
/// </summary>
public static class PracticeBillingEndpoints
{
    public const int MaxHistory = 200;

    public static void MapPracticeBillingEndpoints(this IEndpointRouteBuilder app)
    {
        var practices = app.MapGroup("/api/v1/practices/{practiceId:guid}").WithTags("Service API: billing");
        practices.MapGet("/invoices/{invoiceId}", InvoiceDetail).RequireAuthorization(Policies.SubscriptionsRead);
        practices.MapGet("/history", History).RequireAuthorization(Policies.SubscriptionsRead);
        practices.MapPut("/practice-details", SavePracticeDetails).RequireAuthorization(Policies.SubscriptionsWrite);
    }

    /// <summary>Who invoices are made out to: what staff typed, else the practice's own details from Kavanii.</summary>
    internal static BillingProfileDto Profile(BillingAccount a) =>
        new(a.PracticeName, a.Abn ?? a.PracticeAbn, a.BillingAddress ?? a.PracticeAddress, a.BillingEmail ?? a.PracticeEmail);

    /// <summary>
    /// Kavanii sends the practice's details (decision 2026-12-09: the billing profile follows the practice details). A bad ABN or
    /// email is left off rather than refused: these were typed into Kavanii, not here. When they change, the Stripe customer gets
    /// the email and address too (unless staff typed their own), so Stripe's receipts match.
    /// </summary>
    private static async Task<IResult> SavePracticeDetails(Guid practiceId, PracticeDetailsRequest? request, BackOfficeDbContext db,
        IStripeGateway stripe, TimeProvider clock, ILoggerFactory logs, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (request is null) return Results.Ok(Profile(a));

        var (abn, email, address, stripeAddress) = Clean(request);
        if (abn == a.PracticeAbn && email == a.PracticeEmail && address == a.PracticeAddress) return Results.Ok(Profile(a));
        a.PracticeAbn = abn;
        a.PracticeEmail = email;
        a.PracticeAddress = address;
        a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        if (a.StripeCustomerId is not null && stripe.IsConfigured)
        {
            try
            {
                await stripe.UpdateCustomerDetailsAsync(a.StripeCustomerId, a.BillingEmail ?? email,
                    a.BillingAddress is null ? stripeAddress : null, ct);
            }
            catch (StripeGatewayException e)
            {
                // The profile is saved; Stripe gets it the next time the details change.
                logs.CreateLogger(typeof(PracticeBillingEndpoints)).LogWarning(
                    "Couldn't update the Stripe customer for practice {PracticeId}: {Error}", practiceId, e.Message);
            }
        }
        return Results.Ok(Profile(a));
    }

    /// <summary>Pure: the details cleaned for the account (address one part per line) and for Stripe.</summary>
    public static (string? Abn, string? Email, string? Address, StripeCustomerAddress? StripeAddress) Clean(PracticeDetailsRequest r)
    {
        static string? T(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length > max ? v.Trim()[..max] : v.Trim();
        var abn = ZohoMove.Abn(r.Abn);
        var check = LifecycleStaffEndpoints.CheckBillingDetails(new BillingDetailsRequest(null, null, T(r.Email, 254)));
        var email = check.Error is null ? check.Email : null;
        string? line1 = T(r.Line1, 200), line2 = T(r.Line2, 200), city = T(r.City, 100), state = T(r.State, 50),
            postcode = T(r.Postcode, 20), country = T(r.Country, 60);
        var place = string.Join(" ", new[] { city, state, postcode }.Where(p => p is not null));
        var lines = new[] { line1, line2, place.Length > 0 ? place : null, country }.Where(l => l is not null).ToList();
        var address = lines.Count == 0 ? null : string.Join("\n", lines);
        if (address is { Length: > 500 }) address = address[..500];
        var stripeAddress = line1 is null && city is null && postcode is null ? null
            : new StripeCustomerAddress(line1, line2, city, state, postcode, CountryCode(country));
        return (abn, email, address, stripeAddress);
    }

    /// <summary>Stripe wants a two-letter country; Kavanii practices are Australian unless they say otherwise.</summary>
    private static string CountryCode(string? country) => country?.Trim().ToUpperInvariant() switch
    {
        null or "" or "AU" or "AUS" or "AUSTRALIA" => "AU",
        "NZ" or "NZL" or "NEW ZEALAND" => "NZ",
        { Length: 2 } two => two,
        _ => "AU",
    };

    private static SupplierDto Supplier(TaxInvoiceOptions o) =>
        new(Blank(o.LegalName), Blank(o.Abn), Blank(o.Address), Blank(o.Email));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<IResult> InvoiceDetail(Guid practiceId, string invoiceId, BackOfficeDbContext db,
        IStripeGateway stripe, IOptionsMonitor<TaxInvoiceOptions> supplier, TimeProvider clock, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var from = Supplier(supplier.CurrentValue);

        // Moved from Zoho: no lines were kept, so the invoice is one line for its total.
        if (invoiceId.StartsWith("zoho-", StringComparison.Ordinal))
        {
            if (!long.TryParse(invoiceId[5..], out var rowId)) return NotFound();
            var row = await db.ImportedInvoices.AsNoTracking().FirstOrDefaultAsync(i => i.Id == rowId
                && i.AccountId == account.Id && i.Kind == ImportedDocumentKinds.Invoice, ct);
            if (row is null) return NotFound();
            var dto = (await BillingServiceEndpoints.ImportedFor(db, account.Id, ct)).FirstOrDefault(i => i.Id == invoiceId)
                      ?? new InvoiceDto(invoiceId, row.Number, row.Date, row.TotalIncGstCents, row.Status, null, row.Source);
            var exGst = row.TotalIncGstCents - (long)Math.Round(row.TotalIncGstCents / 11m, MidpointRounding.AwayFromZero);
            return Results.Ok(new InvoiceDetailDto(dto, from, Profile(account),
                [new InvoiceLineDto("Kavanii subscription (from before the move to Stripe)", 1, exGst, exGst, null, null, false)],
                0, exGst, row.TotalIncGstCents - exGst, row.TotalIncGstCents, row.TotalIncGstCents - row.BalanceCents,
                row.BalanceCents, null, null));
        }

        if (account.StripeCustomerId is null || !invoiceId.StartsWith("in_", StringComparison.Ordinal)) return NotFound();
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        try
        {
            var detail = await stripe.GetInvoiceDetailAsync(invoiceId, ct);
            // Another customer's invoice is answered exactly like a missing one.
            if (detail is null || detail.Invoice.CustomerId != account.StripeCustomerId || detail.Invoice.Status == "draft")
                return NotFound();
            var i = detail.Invoice;
            var invoice = BillingServiceEndpoints.ToDto(i, clock.GetUtcNow().UtcDateTime);
            var lines = detail.Lines.Select(l => new InvoiceLineDto(l.Description, l.Quantity, l.UnitAmountExGst, l.AmountExGst,
                l.PeriodStart, l.PeriodEnd, l.Proration)).ToList();
            var gst = i.Gst ?? 0;
            var subtotal = i.ExGst ?? i.TotalIncGst - gst;
            return Results.Ok(new InvoiceDetailDto(invoice, from, Profile(account), lines, detail.DiscountExGst, subtotal, gst,
                i.TotalIncGst, invoice.Paid ?? 0, invoice.Outstanding ?? 0, i.PaidAt, detail.PaidWith));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static IResult NotFound() =>
        BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found", "That invoice wasn't found.");

    private static async Task<IResult> History(Guid practiceId, BackOfficeDbContext db, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, ct);
        var changes = await db.SubscriptionChanges.AsNoTracking().Where(c => c.AccountId == account.Id)
            .OrderByDescending(c => c.ChangedUtc).ThenByDescending(c => c.Id).Take(MaxHistory).ToListAsync(ct);
        var payments = await db.BillingInvoices.AsNoTracking()
            .Where(i => i.AccountId == account.Id && i.Kind == InvoiceKinds.Subscription && i.Status == "paid" && i.PaidUtc != null)
            .OrderByDescending(i => i.PaidUtc).Take(MaxHistory).ToListAsync(ct);
        return Results.Ok(new HistoryList(Build(account, plans, changes, payments)));
    }

    /// <summary>Pure: the history rows, newest first. Plan rows know both plans; status rows show the plan of the moment.</summary>
    public static IReadOnlyList<HistoryItemDto> Build(BillingAccount account, IReadOnlyDictionary<string, Plan> plans,
        IReadOnlyList<SubscriptionChange> changes, IReadOnlyList<BillingInvoice> payments)
    {
        string? Name(string? code) => code is null ? null : plans.TryGetValue(code, out var p) ? p.Name : code;

        // The plan in force at each moment: walk the plan changes from newest to oldest.
        var planAt = new List<(DateTime From, string? Code)>();
        string? current = account.PlanCode;
        foreach (var c in changes.Where(c => c.Field == SubscriptionChangeFields.Plan).OrderByDescending(c => c.ChangedUtc))
        {
            planAt.Add((c.ChangedUtc, current));
            current = c.OldValue;
        }
        planAt.Add((DateTime.MinValue, current));
        string? PlanAt(DateTime at) => planAt.Where(p => p.From <= at).Select(p => p.Code).FirstOrDefault();

        var items = new List<HistoryItemDto>();
        foreach (var c in changes)
        {
            var by = By(c.ChangedBy);
            if (c.Field == SubscriptionChangeFields.Plan)
            {
                // Set automatically from the practitioner count before a plan was chosen: not something the practice did.
                if (c.Reason?.StartsWith(PlanAlignment.Reason, StringComparison.Ordinal) == true) continue;
                // Choosing a plan already has its own "Plan chosen" row.
                if (changes.Any(x => x.Field == SubscriptionChangeFields.Subscribed && Parse(x.NewValue).Code == c.NewValue
                                     && Math.Abs((x.ChangedUtc - c.ChangedUtc).TotalMinutes) <= 1)) continue;
                var before = c.OldValue is not null && plans.TryGetValue(c.OldValue, out var o) ? o : null;
                var after = c.NewValue is not null && plans.TryGetValue(c.NewValue, out var n) ? n : null;
                var kind = c.OldValue is null ? "Plan chosen"
                    : before is null || after is null ? "Plan change"
                    : after.Practitioners > before.Practitioners ? "Upgrade"
                    : after.Practitioners < before.Practitioners ? "Downgrade" : "Plan change";
                items.Add(new HistoryItemDto(c.ChangedUtc, kind, Name(c.OldValue), Name(c.NewValue), c.ChangedUtc, "completed",
                    after is null ? null : $"Up to {after.Practitioners} practitioners", by));
            }
            else if (c.Field == SubscriptionChangeFields.Subscribed)
            {
                var (code, interval, starts) = Parse(c.NewValue);
                if (code is null) continue;
                var later = starts is { } s && s > c.ChangedUtc.AddMinutes(5);
                items.Add(new HistoryItemDto(c.ChangedUtc, "Plan chosen", null, Name(code), starts ?? c.ChangedUtc, later ? "pending" : "completed",
                    (interval == BillingIntervals.Year ? "Paid yearly. " : "Paid monthly. ")
                    + (later ? $"Starts when the trial ends, {starts:d MMM yyyy}. The first payment is taken then" : "Started straight away"), by));
            }
            else if (c.Field == SubscriptionChangeFields.Scheduled)
            {
                var (newCode, _, newAt) = Parse(c.NewValue);
                var (oldCode, _, oldAt) = Parse(c.OldValue);
                var planNow = Name(PlanAt(c.ChangedUtc));
                if (newCode is not null)
                {
                    // Still waiting while the account still holds this change; otherwise it was replaced, cancelled or made.
                    var waiting = account.ScheduledPlanCode == newCode && account.ScheduledChangeUtc is { } sAt && newAt is { } nAt
                                  && Math.Abs((sAt - nAt).TotalMinutes) < 1;
                    var happened = changes.Any(p => p.Field == SubscriptionChangeFields.Plan && p.NewValue == newCode && p.ChangedUtc > c.ChangedUtc);
                    items.Add(new HistoryItemDto(c.ChangedUtc, "Downgrade scheduled", planNow, Name(newCode), newAt,
                        waiting ? "pending" : happened ? "completed" : "cancelled", newAt is { } e ? $"Starts at the next billing date, {e:d MMM yyyy}" : null, by));
                }
                else if (oldCode is not null)
                {
                    // Cleared because it happened: the plan change row already says so.
                    var made = changes.Any(p => p.Field == SubscriptionChangeFields.Plan && p.NewValue == oldCode
                                                && Math.Abs((p.ChangedUtc - c.ChangedUtc).TotalDays) < 2);
                    if (!made)
                        items.Add(new HistoryItemDto(c.ChangedUtc, "Scheduled downgrade cancelled", planNow, Name(oldCode), oldAt, "cancelled",
                            "The plan stays as it is", by));
                }
            }
            else if (c.Field == SubscriptionChangeFields.Price)
            {
                var plan = Name(PlanAt(c.ChangedUtc));
                items.Add(new HistoryItemDto(c.ChangedUtc, "Price change", plan, plan, c.ChangedUtc, "completed",
                    "The plan's price was updated", by));
            }
            else
            {
                var (title, details) = StatusEvent(c.OldValue, c.NewValue);
                if (title is null) continue;
                var plan = Name(PlanAt(c.ChangedUtc));
                var trial = BillingStatuses.IsTrial(c.OldValue) || c.OldValue == BillingStatuses.TrialExpired;
                // The row written when the account was made: the trial really started when the practice signed up.
                var at = c.OldValue is null && BillingStatuses.IsTrial(c.NewValue) && account.TrialStartedUtc is { } ts
                    ? ts : c.ChangedUtc;
                items.Add(new HistoryItemDto(at, title,
                    c.NewValue is BillingStatuses.Trial && c.OldValue is null or BillingStatuses.PendingActivation ? null
                        : trial && c.NewValue is BillingStatuses.Active ? "Trial" : plan,
                    BillingStatuses.IsTrial(c.NewValue) ? "Trial" : plan, at, "completed", details, by));
            }
        }

        foreach (var i in payments)
        {
            var plan = Name(PlanAt(i.PaidUtc!.Value));
            items.Add(new HistoryItemDto(i.PaidUtc.Value, "Payment received", plan, plan, i.PaidUtc, "completed",
                $"{i.Number ?? "Invoice"} paid · {Money(i.TotalIncGstCents)}", "Automatic"));
        }

        // Accounts made before the change log: the trial start is still shown.
        if (account.TrialStartedUtc is { } started && !items.Any(i => i.Event == "Trial started"))
            items.Add(new HistoryItemDto(started, "Trial started", null, "Trial", started, "completed", "Free trial", "Automatic"));

        return WithoutRepeats(items.OrderByDescending(i => i.At)).Take(MaxHistory).ToList();
    }

    private static (string? Code, string? Interval, DateTime? At) Parse(string? v)
    {
        var parts = (v ?? "").Split('|');
        return parts.Length < 3 || parts[0].Length == 0 ? (null, null, null)
            : (parts[0], parts[1], DateTime.TryParse(parts[2], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null);
    }

    /// <summary>
    /// The same event written twice a moment apart (two syncs at once) shows once. Rows more than two minutes apart, or that
    /// differ in anything shown, are all kept.
    /// </summary>
    private static List<HistoryItemDto> WithoutRepeats(IEnumerable<HistoryItemDto> newestFirst)
    {
        var kept = new List<HistoryItemDto>();
        foreach (var i in newestFirst)
        {
            if (kept.Any(k => k.Event == i.Event && k.PreviousPlan == i.PreviousPlan && k.NewPlan == i.NewPlan && k.Status == i.Status
                              && k.Details == i.Details && k.By == i.By && Math.Abs((k.At - i.At).TotalMinutes) <= 2))
                continue;
            kept.Add(i);
        }
        return kept;
    }

    internal static string Money(long cents) =>
        (cents / 100m).ToString("$#,##0.00", System.Globalization.CultureInfo.InvariantCulture);

    private static string By(string changedBy) => changedBy switch
    {
        SubscriptionChangeActors.Kavanii => "Your practice",
        SubscriptionChangeActors.Stripe or SubscriptionChangeActors.Job or SubscriptionChangeActors.System => "Automatic",
        _ => "Kavanii support",
    };

    /// <summary>A status change in plain words; null title = not worth a row.</summary>
    public static (string? Title, string? Details) StatusEvent(string? from, string? to) => to switch
    {
        BillingStatuses.PendingActivation => ("Signed up", "Waiting for the email to be confirmed"),
        BillingStatuses.Trial when from is null or BillingStatuses.PendingActivation => ("Trial started", "Free trial"),
        BillingStatuses.Trial => ("Trial resumed", null),
        BillingStatuses.TrialExtended => ("Trial extended", "Kavanii gave the practice more trial time"),
        BillingStatuses.TrialExpired => ("Trial ended", "No plan was chosen before the trial ended"),
        BillingStatuses.Active when BillingStatuses.IsTrial(from) || from == BillingStatuses.TrialExpired =>
            ("Trial conversion", "Paid plan started"),
        BillingStatuses.Active when BillingStatuses.IsOverdue(from) => ("Payment recovered", "The overdue payment was received"),
        BillingStatuses.Active when from == BillingStatuses.CancellationScheduled => ("Cancellation withdrawn", "The plan carries on"),
        BillingStatuses.Active => ("Subscription active", null),
        BillingStatuses.PastDue => ("Payment failure", "The payment didn't go through. Stripe retries it automatically"),
        BillingStatuses.GracePeriod => ("Grace period started", "Last days to pay before access is restricted"),
        BillingStatuses.Suspended => ("Access restricted", "The payment wasn't received in time. No data was deleted"),
        BillingStatuses.CancellationScheduled => ("Cancellation scheduled", "The plan ends at the end of the paid period"),
        BillingStatuses.Cancelled => ("Subscription cancelled", null),
        BillingStatuses.Reactivated => ("Reactivation", "The subscription started again"),
        _ => (null, null),
    };
}
