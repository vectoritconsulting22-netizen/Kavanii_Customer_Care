using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>
/// A plan card. Plans differ only by practitioners; Features are the plain names of what the plan includes (Phase 3).
/// </summary>
public sealed record PlanDto(string Code, string Name, int Practitioners, long MonthlyExGst, long AnnualExGst,
    IReadOnlyList<string>? Features = null, IReadOnlyList<string>? Restrictions = null);

/// <summary>Who the practice's invoices are made out to.</summary>
public sealed record BillingProfileDto(string Organisation, string? Abn, string? Address, string? Email);

public sealed record PaymentMethodDto(string? Type, string? Label);

public sealed record SubscriptionDto(
    string Status,
    string? PlanCode,
    string? PlanName,
    string Interval,
    int Places,
    DateTime? TrialEndsAt,
    DateTime? CurrentPeriodEnd,
    bool CancelAtPeriodEnd,
    NextPayment? NextPayment,
    PaymentMethodDto PaymentMethod,
    DateTime? LegacyPriceUntil,
    IReadOnlyList<PlanDto> Plans,
    // Moved from Zoho and not on Stripe yet: Kavanii asks the owner to add a card or direct debit before CurrentPeriodEnd.
    bool MovedFromZoho = false,
    // The plan chosen on the website at sign-up (contract 11): Kavanii pre-selects it. Not binding.
    string? InterestedPlanCode = null,
    // A Stripe subscription exists (contract 7.2, v10): during a trial the plan is chosen and starts when the trial ends.
    bool PaymentSetUp = false,
    // Billing & subscription page (2026-12-08). AccountNumber is ORG-000184; SubscriptionId is Stripe's (sub_...).
    string? AccountNumber = null,
    string? SubscriptionId = null,
    DateTime? StartedAt = null,
    DateTime? TrialStartedAt = null,
    string Currency = "AUD",
    DateTime? CardExpiresAt = null,
    DateTime? GraceEndsAt = null,
    BillingProfileDto? BillingProfile = null,
    // Paid extras (features of kind add_on): shown as "coming soon", can't be bought yet.
    IReadOnlyList<string>? AddOns = null,
    // A smaller plan starting at the next billing date (RD 6.5); null when none is scheduled.
    ScheduledChangeDto? ScheduledChange = null,
    // An unpaid subscription invoice (RD 9.1): what's owed, since when and Stripe's next retry.
    AmountOwedDto? Outstanding = null);

public sealed record AmountOwedDto(string InvoiceId, string? Number, long AmountIncGst, DateTime InvoiceDate, int Attempts,
    DateTime? NextAttemptAt);

/// <summary>A plan change waiting for the next billing date. Practitioners: how many the new plan covers (0 = no limit).</summary>
public sealed record ScheduledChangeDto(string PlanCode, string? PlanName, string Interval, DateTime EffectiveAt, int Practitioners,
    long PriceExGst);

/// <summary>PromotionCode: optional, a code the customer typed (checked as in 5.9, applied in Stripe).</summary>
public sealed record CheckoutRequest(string? PlanCode, string? Interval, string? ReturnUrl, string? PromotionCode = null);

public sealed record PortalRequest(string? ReturnUrl);

/// <summary>
/// Source is "stripe", or "zoho" for history imported from Zoho Billing (no PDF; never charged again). The amounts after
/// Source are null when not known (Zoho imports). Overdue: open, money owing and past its due day.
/// </summary>
public sealed record InvoiceDto(string Id, string? Number, DateTime Date, long TotalIncGst, string Status, string? PdfUrl,
    string Source = "stripe", long? SubtotalExGst = null, long? Gst = null, long? Paid = null, long? Outstanding = null,
    DateTime? DueDate = null, DateTime? PeriodStart = null, DateTime? PeriodEnd = null, string? Description = null,
    bool Overdue = false, string? HostedUrl = null);

public sealed record InvoiceList(IReadOnlyList<InvoiceDto> Items);

/// <summary>Contract 5.2 (Kavanii's Settings, Subscription) and 5.3 (Stripe webhook).</summary>
public static class BillingServiceEndpoints
{
    public const string ReadScope = "subscriptions.read";
    public const string WriteScope = "subscriptions.write";
    public const int MaxInvoices = 24;
    public const int WebhookBodyLimit = 256 * 1024;

    public static void MapBillingServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var practices = app.MapGroup("/api/v1/practices/{practiceId:guid}").WithTags("Service API: billing");

        practices.MapGet("/subscription", GetSubscription).RequireAuthorization(Policies.SubscriptionsRead);
        practices.MapPost("/checkout", Checkout).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/portal", Portal).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/promotion", CheckPromotion).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapGet("/invoices", Invoices).RequireAuthorization(Policies.SubscriptionsRead);

        app.MapPost("/webhooks/stripe", Webhook)
            .WithTags("Stripe webhook")
            .AllowAnonymous()
            .DisableAntiforgery() // held to the per-IP service limit (RateLimits), not the sign-in one
            .WithMetadata(new RequestSizeLimitMetadata(WebhookBodyLimit));
    }

    // ---------- Shapes ----------

    internal static PlanDto ToDto(Plan p, IReadOnlyList<string>? features = null, IReadOnlyList<string>? restrictions = null) =>
        new(p.Code, p.Name, p.Practitioners, p.MonthlyExGstCents, p.AnnualExGstCents, features ?? [], restrictions ?? []);

    /// <summary>
    /// The plans practices can choose, each with what it includes and what it leaves out (data-driven, decision 2026-12-08):
    /// a restriction is an active included-type feature that some other plan has and this one doesn't.
    /// </summary>
    internal static async Task<IReadOnlyList<PlanDto>> ActivePlans(BackOfficeDbContext db, CancellationToken ct)
    {
        var plans = await db.Plans.AsNoTracking().Where(p => p.Active).OrderBy(p => p.SortOrder).ToListAsync(ct);
        var features = await Pricing.FeatureCatalogue.NamesByPlanAsync(db, ct);
        var offered = await db.Set<Pricing.PlanFeature>().AsNoTracking()
            .Where(f => f.Active && f.Kind == Pricing.FeatureKinds.Core).OrderBy(f => f.SortOrder).ThenBy(f => f.Name)
            .Select(f => f.Name).ToListAsync(ct);
        var inAnyPlan = plans.SelectMany(p => features.GetValueOrDefault(p.Code) ?? []).ToHashSet();
        return plans.Select(p =>
        {
            var mine = features.GetValueOrDefault(p.Code) ?? [];
            var missing = offered.Where(f => inAnyPlan.Contains(f) && !mine.Contains(f)).Select(f => "Not included: " + f).ToList();
            return ToDto(p, mine, missing);
        }).ToList();
    }

    /// <summary>Paid add-ons that exist in the catalogue (none can be bought yet).</summary>
    internal static async Task<IReadOnlyList<string>> AddOnNames(BackOfficeDbContext db, CancellationToken ct) =>
        await db.Set<Pricing.PlanFeature>().AsNoTracking()
            .Where(f => f.Active && f.Kind == Pricing.FeatureKinds.AddOn).OrderBy(f => f.SortOrder).ThenBy(f => f.Name)
            .Select(f => f.Name).ToListAsync(ct);

    internal static IResult Error(int status, string error, string? message = null) =>
        Results.Json(message is null
            ? new Dictionary<string, string> { ["error"] = error }
            : new Dictionary<string, string> { ["error"] = error, ["message"] = message }, statusCode: status);

    internal static IResult NotConnected() =>
        Error(StatusCodes.Status503ServiceUnavailable, "billing_not_connected", BillingMessages.NotConnected);

    // ---------- Handlers ----------

    private static async Task<IResult> GetSubscription(Guid practiceId, BackOfficeDbContext db, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return Error(StatusCodes.Status404NotFound, "not_found");

        var plan = account.PlanCode is null ? null
            : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == account.PlanCode, ct);
        return Results.Ok(new SubscriptionDto(
            account.Status, account.PlanCode, plan?.Name, account.Interval, account.Places, account.TrialEndsUtc,
            account.CurrentPeriodEndUtc, account.CancelAtPeriodEnd, BillingMath.Next(account, plan),
            new PaymentMethodDto(account.PaymentMethodType, account.PaymentMethodLabel), account.LegacyPriceUntilUtc,
            await ActivePlans(db, ct), account.MovedFromZohoUtc is not null && account.StripeSubscriptionId is null,
            account.InterestedPlanCode, BillingService.PayloadFor(account).PaymentSetUp,
            OrgNumbers.Format(account.OrgNumber) is { Length: > 0 } number ? number : null,
            account.StripeSubscriptionId, account.FirstPaidUtc, account.TrialStartedUtc ?? account.RegisteredUtc, "AUD",
            account.CardExpiresUtc, account.Status == BillingStatuses.GracePeriod ? account.GraceEndsUtc : null,
            PracticeBillingEndpoints.Profile(account),
            await AddOnNames(db, ct), await ScheduledAsync(db, account, ct), await OutstandingAsync(db, account, ct)));
    }

    /// <summary>The oldest unpaid subscription invoice, and the total owed.</summary>
    internal static async Task<AmountOwedDto?> OutstandingAsync(BackOfficeDbContext db, BillingAccount a, CancellationToken ct)
    {
        var open = await db.BillingInvoices.AsNoTracking()
            .Where(i => i.AccountId == a.Id && i.Status == "open" && i.AmountRemainingCents > 0 && i.Kind == InvoiceKinds.Subscription)
            .OrderBy(i => i.InvoiceDate).ToListAsync(ct);
        if (open.Count == 0) return null;
        var first = open[0];
        return new AmountOwedDto(first.StripeInvoiceId, first.Number, open.Sum(i => i.AmountRemainingCents),
            DateTime.SpecifyKind(first.InvoiceDate, DateTimeKind.Utc), first.AttemptCount,
            first.NextPaymentAttemptUtc is { } n ? DateTime.SpecifyKind(n, DateTimeKind.Utc) : null);
    }

    internal static async Task<ScheduledChangeDto?> ScheduledAsync(BackOfficeDbContext db, BillingAccount a, CancellationToken ct)
    {
        if (a.ScheduledPlanCode is null || a.ScheduledChangeUtc is not { } at) return null;
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == a.ScheduledPlanCode, ct);
        var interval = a.ScheduledInterval ?? a.Interval;
        return new ScheduledChangeDto(a.ScheduledPlanCode, plan?.Name, interval, DateTime.SpecifyKind(at, DateTimeKind.Utc),
            plan?.Practitioners ?? 0, plan is null ? 0 : interval == BillingIntervals.Year ? plan.AnnualExGstCents : plan.MonthlyExGstCents);
    }

    private static async Task<IResult> Checkout(Guid practiceId, CheckoutRequest? request, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return Error(StatusCodes.Status404NotFound, "not_found");

        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval))
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "interval must be month or year.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Error(StatusCodes.Status400BadRequest, "invalid_request", "Unknown or inactive planCode.");
        // Only a Stripe Checkout page comes back to Kavanii; changing a plan that's already set up happens here and now.
        var changesExisting = account.StripeSubscriptionId is not null && account.Status != BillingStatuses.Cancelled;
        if (!changesExisting && !billing.IsAllowedReturnUrl(request?.ReturnUrl))
            return Error(StatusCodes.Status400BadRequest, "invalid_return_url",
                "Payments can't be set up from this Kavanii site yet. Please contact Kavanii support.");
        if (!stripe.IsConfigured) return NotConnected();

        global::Kavanii.BackOffice.Api.Pricing.Promotion? promotion = null;
        if (!string.IsNullOrWhiteSpace(request!.PromotionCode))
        {
            var (promo, problem) = await global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.CheckAsync(db, account,
                request.PromotionCode, plan, interval, DateTime.UtcNow, ct);
            if (promo is null)
                return Error(StatusCodes.Status400BadRequest, global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.InvalidCode, problem);
            promotion = promo;
        }

        try
        {
            return await billing.CheckoutAsync(account, plan, interval, request.ReturnUrl!, ct, promotion) switch
            {
                CheckoutOutcome.Url u => Results.Ok(new { url = u.CheckoutUrl }),
                CheckoutOutcome.Changed => Results.Ok(new { url = (string?)null, changed = true }),
                CheckoutOutcome.DiscountClash => Error(StatusCodes.Status400BadRequest,
                    global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.InvalidCode,
                    "Your account already has a discount waiting for your first payment, so a code can't be added as well."),
                _ => Error(StatusCodes.Status409Conflict, "plan_not_ready",
                    "That plan hasn't been set up in Stripe yet. Kavanii staff need to sync the plans."),
            };
        }
        catch (StripeGatewayException e)
        {
            return Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>Contract 5.9: is this code usable by this practice on this plan, and what does it give? Nothing is applied.</summary>
    private static async Task<IResult> CheckPromotion(Guid practiceId, global::Kavanii.BackOffice.Api.Pricing.PromotionCheckRequest? request,
        BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return Error(StatusCodes.Status404NotFound, "not_found");
        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval))
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "interval must be month or year.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Error(StatusCodes.Status400BadRequest, "invalid_request", "Unknown or inactive planCode.");
        var (promo, problem) = await global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.CheckAsync(db, account,
            request?.Code, plan, interval, clock.GetUtcNow().UtcDateTime, ct);
        if (promo is null)
            return Error(StatusCodes.Status400BadRequest, global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.InvalidCode, problem);
        return Results.Ok(new global::Kavanii.BackOffice.Api.Pricing.PromotionCheckResult(promo.Code,
            global::Kavanii.BackOffice.Api.Pricing.PromotionCodes.Describe(promo)));
    }

    private static async Task<IResult> Portal(Guid practiceId, PortalRequest? request, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, IOptionsMonitor<StripeOptions> options, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return Error(StatusCodes.Status404NotFound, "not_found");
        if (!billing.IsAllowedReturnUrl(request?.ReturnUrl))
            return Error(StatusCodes.Status400BadRequest, "invalid_return_url",
                "Payments can't be managed from this Kavanii site yet. Please contact Kavanii support.");
        if (account.StripeCustomerId is null) return Error(StatusCodes.Status409Conflict, "no_customer");
        if (!stripe.IsConfigured) return NotConnected();

        try
        {
            var url = await stripe.CreatePortalSessionAsync(account.StripeCustomerId, request!.ReturnUrl!,
                options.CurrentValue.PortalConfigurationId, ct);
            return Results.Ok(new { url });
        }
        catch (StripeGatewayException e)
        {
            return Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Invoices(Guid practiceId, BackOfficeDbContext db, IStripeGateway stripe,
        CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return Error(StatusCodes.Status404NotFound, "not_found");
        var imported = await ImportedFor(db, account.Id, ct);
        if (account.StripeCustomerId is null) return Results.Ok(new InvoiceList(imported));
        if (!stripe.IsConfigured) return imported.Count > 0 ? Results.Ok(new InvoiceList(imported)) : NotConnected();

        try
        {
            var all = (await InvoicesFor(stripe, account.StripeCustomerId, ct)).Concat(imported)
                .OrderByDescending(i => i.Date).Take(MaxInvoices * 2).ToList();
            return Results.Ok(new InvoiceList(all));
        }
        catch (StripeGatewayException e)
        {
            return Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>Invoices imported from Zoho Billing for the account, newest first, up to 24.</summary>
    internal static async Task<IReadOnlyList<InvoiceDto>> ImportedFor(BackOfficeDbContext db, Guid accountId, CancellationToken ct) =>
        (await db.ImportedInvoices.AsNoTracking().Where(i => i.AccountId == accountId && i.Kind == ImportedDocumentKinds.Invoice)
            .OrderByDescending(i => i.Date).Take(MaxInvoices).ToListAsync(ct))
        .Select(i => new InvoiceDto("zoho-" + i.Id, i.Number, i.Date, i.TotalIncGstCents, i.Status, null, i.Source,
            Outstanding: i.BalanceCents, Paid: Math.Max(0, i.TotalIncGstCents - i.BalanceCents)))
        .ToList();

    /// <summary>Only that customer's issued invoices (no drafts), newest first, up to 24.</summary>
    internal static async Task<IReadOnlyList<InvoiceDto>> InvoicesFor(IStripeGateway stripe, string customerId,
        CancellationToken ct) =>
        (await stripe.ListInvoicesAsync(customerId, MaxInvoices, ct))
        .Where(i => i.CustomerId == customerId && i.Status is "paid" or "open" or "void" or "uncollectible")
        .OrderByDescending(i => i.Date)
        .Take(MaxInvoices)
        .Select(i => ToDto(i, DateTime.UtcNow))
        .ToList();

    internal static InvoiceDto ToDto(StripeInvoiceInfo i, DateTime now)
    {
        var outstanding = i.Status == "open" ? i.AmountRemaining ?? i.TotalIncGst : 0;
        // Card and direct debit invoices are due when issued; one that is still open a day later has missed its payment.
        var due = i.DueDate ?? i.Date;
        var overdue = i.Status == "open" && outstanding > 0 && due.AddDays(i.DueDate is null ? 1 : 0) < now;
        return new InvoiceDto(i.Id, i.Number, i.Date, i.TotalIncGst, i.Status, i.PdfUrl ?? i.HostedUrl, "stripe",
            i.ExGst, i.Gst, i.AmountPaid ?? (i.Status == "paid" ? i.TotalIncGst : 0), outstanding, due, i.PeriodStart,
            i.PeriodEnd, i.Description, overdue, i.HostedUrl);
    }

    // ---------- Webhook ----------

    private static async Task<IResult> Webhook(HttpContext http, IStripeGateway stripe, BillingService billing,
        AuditLog audit, Infrastructure.RepeatedFailureGate failures, ILoggerFactory logs, CancellationToken ct)
    {
        if (!stripe.IsConfigured)
            return Results.Problem(title: BillingMessages.NotConnected, statusCode: StatusCodes.Status503ServiceUnavailable);

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = WebhookBodyLimit;
        if (http.Request.ContentLength > WebhookBodyLimit) return TooLarge();

        // Read at most the limit plus one byte, whatever the server's own limit is.
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await http.Request.Body.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > WebhookBodyLimit) return TooLarge();
        }
        var body = System.Text.Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);

        StripeWebhookEvent stripeEvent;
        try
        {
            stripeEvent = stripe.ParseWebhook(body, http.Request.Headers["Stripe-Signature"]);
        }
        catch (StripeWebhookRejectedException e)
        {
            // Only the first refusal per IP a minute is audited, so a flood of bad signatures can't fill the log.
            var ip = http.Connection.RemoteIpAddress?.ToString();
            if (failures.ShouldAudit("stripe-webhook", ip))
                await audit.WriteAsync(AuditActorTypes.System, "stripe", "Stripe", BillingAuditActions.Webhook,
                    "POST /webhooks/stripe", AuditStatus.Failure, "Refused: " + e.Message);
            else failures.Warn("stripe-webhook", ip, "Stripe webhook with a bad signature");
            return Results.Problem(title: "That isn't a signed Stripe event.", statusCode: StatusCodes.Status400BadRequest);
        }

        try
        {
            var outcome = await billing.ProcessWebhookAsync(stripeEvent, ct);
            await audit.WriteAsync(AuditActorTypes.System, "stripe", "Stripe", BillingAuditActions.Webhook,
                $"{stripeEvent.Type} {stripeEvent.Id}", outcome.Duplicate ? "duplicate" : AuditStatus.Success,
                outcome.Outcome);
            return Results.Ok(new { received = true, duplicate = outcome.Duplicate });
        }
        catch (StripeGatewayException e)
        {
            // Not marked processed, so Stripe's retry handles it again.
            logs.CreateLogger("Billing.Webhook").LogWarning("Stripe event {EventId} failed: {Error}", stripeEvent.Id, e.Message);
            return Results.Problem(title: "The event couldn't be handled yet. Stripe will send it again.",
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static IResult TooLarge() =>
        Results.Problem(title: "That event is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);
}

/// <summary>Sets the request body limit for one endpoint (Kestrel honours it before the body is read).</summary>
internal sealed class RequestSizeLimitMetadata(long maxRequestBodySize) : IRequestSizeLimitMetadata
{
    public long? MaxRequestBodySize { get; } = maxRequestBodySize;
}
