using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record SavedMethodDto(string Id, string Type, string Brand, string Last4, int? ExpMonth, int? ExpYear, bool IsDefault);

/// <summary>PublishableKey is empty when cards can't be added inside Kavanii on this server.</summary>
public sealed record PaymentMethodsDto(string? PublishableKey, string? DefaultId, IReadOnlyList<SavedMethodDto> Items);

public sealed record SetupIntentDto(string ClientSecret, string? PublishableKey);

public sealed record SubscribeRequest(string? PlanCode, string? Interval, string? PaymentMethodId, string? PromotionCode = null);

/// <summary>
/// Payment is none (on a trial: nothing until it ends), paid, requires_action (ClientSecret: the bank wants the person to
/// approve it) or failed (Error says why, plainly).
/// </summary>
public sealed record PaymentResultDto(string Payment, string Status, string? PlanCode, DateTime? StartsAt, string? ClientSecret = null,
    string? InvoiceId = null, string? Error = null, long? AmountPaid = null, string? SubscriptionId = null);

/// <summary>SubscriptionId: the one waiting for the bank's approval (from PaymentResultDto), else the account's own.</summary>
public sealed record RefreshRequest(string? SubscriptionId);

/// <summary>PaymentMethodId: a saved card to pay with (else the card for renewals). MakeDefault: use it for renewals from now on.</summary>
public sealed record PayInvoiceRequest(string? PaymentMethodId, bool MakeDefault = false);

/// <summary>
/// Billing & subscription (2026-12-08, RD 6 and 7): cards are added inside Kavanii with Stripe Elements and a SetupIntent
/// (Kavanii and the Back Office only ever see the brand, last four digits and expiry), made the default for renewals, or
/// removed while another stays the default. A plan can be started from Kavanii with a saved card: on a trial the trial is
/// kept and the first payment is taken when it ends (decision 2026-12-08).
/// </summary>
public static class PracticePaymentEndpoints
{
    public const string ActionCard = "billing.practice-card";
    public const string ActionSubscribe = "billing.practice-subscribe";

    /// <summary>Stripe needs a trial end comfortably in the future; closer than this, the plan starts (and is paid) now.</summary>
    public static readonly TimeSpan MinimumTrialLeft = TimeSpan.FromHours(1);

    public static void MapPracticePaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var practices = app.MapGroup("/api/v1/practices/{practiceId:guid}").WithTags("Service API: billing");
        practices.MapGet("/payment-methods", List).RequireAuthorization(Policies.SubscriptionsRead);
        practices.MapPost("/payment-methods/setup", Setup).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/payment-methods/{paymentMethodId}/default", MakeDefault).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapDelete("/payment-methods/{paymentMethodId}", Remove).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/subscribe", Subscribe).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/subscription/refresh", Refresh).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/invoices/{invoiceId}/pay", PayInvoice).RequireAuthorization(Policies.SubscriptionsWrite);
    }

    internal static IResult Message(int status, string message, string error = "invalid_request") =>
        Results.Json(new Dictionary<string, string> { ["error"] = error, ["message"] = message }, statusCode: status);

    private static string Caller(ClaimsPrincipal user) => user.FindFirst("sub")?.Value ?? "kavanii";

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    /// <summary>The key Kavanii sent for this attempt, or a new one (a retry of the same attempt then isn't applied twice).</summary>
    private static string Key(HttpContext http, string prefix, BillingAccount a)
    {
        var sent = http.Request.Headers["Idempotency-Key"].ToString().Trim();
        var safe = sent.Length is > 0 and <= 80 && sent.All(c => char.IsLetterOrDigit(c) || c is '-' or '_') ? sent : Guid.NewGuid().ToString("N");
        return $"{prefix}-{a.Id:N}-{safe}";
    }

    private static string Label(StripeSavedMethod m) =>
        m.Type == "card" ? $"{m.Brand} ending {m.Last4}" : $"Direct debit, account ending {m.Last4}";

    private static void CopyToAccount(BillingAccount a, StripeSavedMethod m, DateTime now)
    {
        a.PaymentMethodType = m.Type;
        a.PaymentMethodLabel = Label(m);
        a.CardExpiresUtc = new PaymentMethodInfo(m.Type, Label(m), m.ExpMonth, m.ExpYear).ExpiresUtc;
        a.UpdatedUtc = now;
    }

    /// <summary>
    /// A subscription that still bills the practice. One Stripe left incomplete (a first payment that was never finished) or
    /// that has expired doesn't count, so the practice can start again.
    /// </summary>
    internal static async Task<bool> HasLiveAsync(BillingAccount a, IStripeGateway stripe, CancellationToken ct)
    {
        if (a.StripeSubscriptionId is null || a.Status == BillingStatuses.Cancelled) return false;
        if (BillingStatuses.IsPaying(a.Status)) return true;
        var s = await stripe.GetSubscriptionAsync(a.StripeSubscriptionId, ct);
        return s is not null && s.Status is not ("incomplete" or "incomplete_expired" or "canceled");
    }

    private static async Task<(string? DefaultId, IReadOnlyList<StripeSavedMethod> Items)> ReadAsync(BillingAccount a,
        IStripeGateway stripe, CancellationToken ct)
    {
        if (a.StripeCustomerId is null) return (null, []);
        var items = await stripe.ListPaymentMethodsAsync(a.StripeCustomerId, ct);
        var defaultId = await stripe.GetDefaultPaymentMethodIdAsync(a.StripeCustomerId, ct);
        if (defaultId is null && a.StripeSubscriptionId is not null)
            defaultId = (await stripe.GetSubscriptionAsync(a.StripeSubscriptionId, ct))?.DefaultPaymentMethodId;
        return (items.Any(m => m.Id == defaultId) ? defaultId : null, items);
    }

    private static async Task<IResult> List(Guid practiceId, BackOfficeDbContext db, IStripeGateway stripe,
        IOptionsMonitor<StripeOptions> options, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        try
        {
            var (defaultId, items) = await ReadAsync(a, stripe, ct);
            return Results.Ok(new PaymentMethodsDto(Publishable(options), defaultId,
                items.Select(m => new SavedMethodDto(m.Id, m.Type, m.Brand, m.Last4, m.ExpMonth, m.ExpYear, m.Id == defaultId)).ToList()));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static string? Publishable(IOptionsMonitor<StripeOptions> options) =>
        options.CurrentValue.PublishableKey is { } k && k.StartsWith("pk_", StringComparison.Ordinal) ? k : null;

    private static async Task<IResult> Setup(Guid practiceId, HttpContext http, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, IOptionsMonitor<StripeOptions> options, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        if (Publishable(options) is null)
            return Message(StatusCodes.Status409Conflict, "Cards can't be added here yet. Please contact Kavanii support.", "cards_not_ready");
        try
        {
            if (a.StripeCustomerId is null)
            {
                a.StripeCustomerId = await stripe.CreateCustomerAsync(a.PracticeId, a.PracticeName, ct);
                a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
            }
            var intent = await stripe.CreateSetupIntentAsync(a.StripeCustomerId, a.PracticeId, Key(http, "setup", a), ct);
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCard, Target(a), AuditStatus.Success,
                "The practice started adding a card.");
            return Results.Ok(new SetupIntentDto(intent.ClientSecret, Publishable(options)));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> MakeDefault(Guid practiceId, string paymentMethodId, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        if (a.StripeCustomerId is null) return Message(StatusCodes.Status404NotFound, "That card wasn't found.", "not_found");
        try
        {
            var items = await stripe.ListPaymentMethodsAsync(a.StripeCustomerId, ct);
            var card = items.FirstOrDefault(m => m.Id == paymentMethodId);
            // Another customer's card is answered exactly like a missing one.
            if (card is null) return Message(StatusCodes.Status404NotFound, "That card wasn't found.", "not_found");
            var live = await HasLiveAsync(a, stripe, ct);
            await stripe.SetDefaultPaymentMethodAsync(a.StripeCustomerId, live ? a.StripeSubscriptionId : null, card.Id, ct);
            CopyToAccount(a, card, clock.GetUtcNow().UtcDateTime);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCard, Target(a), AuditStatus.Success,
                $"The practice made {Label(card)} the card for renewals.");
            return Results.Ok(new SavedMethodDto(card.Id, card.Type, card.Brand, card.Last4, card.ExpMonth, card.ExpYear, true));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Remove(Guid practiceId, string paymentMethodId, ClaimsPrincipal user, BackOfficeDbContext db,
        IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        if (a.StripeCustomerId is null) return Message(StatusCodes.Status404NotFound, "That card wasn't found.", "not_found");
        try
        {
            var (defaultId, items) = await ReadAsync(a, stripe, ct);
            var card = items.FirstOrDefault(m => m.Id == paymentMethodId);
            if (card is null) return Message(StatusCodes.Status404NotFound, "That card wasn't found.", "not_found");
            var live = await HasLiveAsync(a, stripe, ct);
            // A plan must always have a card to renew with (RD 7.3).
            if (live && (card.Id == defaultId || items.Count == 1))
                return Message(StatusCodes.Status409Conflict, items.Count == 1
                    ? "This is the only card for your plan's renewals. Add another card first, then remove this one."
                    : "This card pays for your plan's renewals. Make another card the default first, then remove this one.", "default_card");
            await stripe.DetachPaymentMethodAsync(card.Id, ct);
            if (card.Id == defaultId || a.PaymentMethodLabel == Label(card))
            {
                a.PaymentMethodType = null;
                a.PaymentMethodLabel = null;
                a.CardExpiresUtc = null;
                a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
            }
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCard, Target(a), AuditStatus.Success,
                $"The practice removed {Label(card)}.");
            return Results.NoContent();
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Subscribe(Guid practiceId, SubscribeRequest? request, HttpContext http, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval)) return Message(StatusCodes.Status400BadRequest, "Choose monthly or annual.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Message(StatusCodes.Status400BadRequest, "That plan doesn't exist.");
        var priceId = plan.StripePriceIdFor(interval);
        if (string.IsNullOrEmpty(priceId))
            return Message(StatusCodes.Status409Conflict, "That plan isn't ready yet. Please try again later.", "plan_not_ready");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        if (a.StripeCustomerId is null) return Message(StatusCodes.Status409Conflict, "Add a card first.", "no_card");

        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            if (await HasLiveAsync(a, stripe, ct))
                return Message(StatusCodes.Status409Conflict, "You already have a plan. Change it instead.", "has_plan");
            var (defaultId, items) = await ReadAsync(a, stripe, ct);
            var cardId = string.IsNullOrWhiteSpace(request!.PaymentMethodId) ? defaultId : request.PaymentMethodId.Trim();
            var card = items.FirstOrDefault(m => m.Id == cardId);
            if (card is null) return Message(StatusCodes.Status409Conflict, "Add a card first.", "no_card");

            Pricing.Promotion? promotion = null;
            if (!string.IsNullOrWhiteSpace(request.PromotionCode))
            {
                var (promo, problem) = await Pricing.PromotionCodes.CheckAsync(db, a, request.PromotionCode, plan, interval, now, ct);
                if (promo is null) return Message(StatusCodes.Status400BadRequest, problem ?? "That code can't be used.", Pricing.PromotionCodes.InvalidCode);
                promotion = promo;
            }
            var coupon = a.LegacyCouponId is not null && a.LegacyPriceUntilUtc > now
                ? a.LegacyCouponId
                : await Pricing.PricingEndpoints.PendingDiscountCouponAsync(db, a.Id, ct)
                  ?? await Referrals.ReferralRewards.WelcomeCouponAsync(db, a, ct);
            if (coupon is not null && promotion is not null)
                return Message(StatusCodes.Status400BadRequest,
                    "Your account already has a discount waiting for your first payment, so a code can't be added as well.", Pricing.PromotionCodes.InvalidCode);

            // Keep the trial (decision 2026-12-08): the plan starts, and is first paid, when the trial ends.
            DateTime? trialEnd = BillingStatuses.IsTrial(a.Status) && a.TrialEndsUtc is { } ends && ends - now >= MinimumTrialLeft ? ends
                : a.MovedFromZohoUtc is not null && a.CurrentPeriodEndUtc is { } paidTo && paidTo - now >= MinimumTrialLeft ? paidTo
                : null;
            var taxRateId = await billing.GstTaxRateIdAsync(ct);
            var outcome = await stripe.CreateSubscriptionAsync(new StripeNewSubscriptionRequest(a.PracticeId, a.StripeCustomerId, priceId,
                taxRateId, trialEnd, card.Id, coupon, promotion?.StripePromotionCodeId, Key(http, "subscribe", a)), ct);

            var target = Target(a);
            if (outcome.Payment != "failed" && coupon is not null)
            {
                // Saved now: a payment the bank must approve returns before the save below.
                await Referrals.ReferralRewards.MarkCheckoutAsync(db, a.Id, coupon, now, ct);
                await db.SaveChangesAsync(ct);
            }
            if (outcome.Payment == "failed")
            {
                // Nothing changes for the practice; Stripe lets the unfinished subscription expire on its own.
                await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionSubscribe, target, AuditStatus.Failure,
                    $"The first payment for {plan.Name} didn't go through: {outcome.PaymentError}");
                return Results.Ok(new PaymentResultDto("failed", a.Status, a.PlanCode, null, Error: outcome.PaymentError ?? "The card was declined."));
            }

            if (outcome.Payment == "requires_action")
            {
                // Nothing changes on the account until the bank approves and Stripe says the plan is live: the page then asks
                // for a refresh with this subscription (and Stripe's event does the same).
                await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionSubscribe, target, AuditStatus.Success,
                    $"The practice chose {plan.Name} ({interval}ly) with {Label(card)}. The bank asked them to approve the first payment.");
                return Results.Ok(new PaymentResultDto("requires_action", a.Status, a.PlanCode, null, outcome.ClientSecret, outcome.InvoiceId,
                    SubscriptionId: outcome.Subscription?.Id));
            }

            var before = BillingService.PayloadFor(a);
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Plan chosen in Kavanii.");
            if (outcome.Subscription is { } s)
                await billing.ApplySubscriptionAsync(a, s with { PlanCode = s.PlanCode ?? plan.Code, Interval = s.Interval ?? interval }, ct);
            if (outcome.Payment == "paid" && a.Status != BillingStatuses.Cancelled)
                billing.SetStatus(a, BillingService.PaidStatus(a), "The first payment was taken.");
            CopyToAccount(a, card, now);
            // The practice's history shows the plan they chose, even when it's the plan the trial already had.
            db.SubscriptionChanges.Add(new SubscriptionChange
            {
                AccountId = a.Id, Field = SubscriptionChangeFields.Subscribed,
                NewValue = $"{plan.Code}|{interval}|{(trialEnd ?? now):yyyy-MM-ddTHH:mm:ssZ}",
                ChangedBy = SubscriptionChangeActors.Kavanii, Reason = "Plan chosen in Kavanii.", ChangedUtc = now,
            });
            if (promotion is not null)
                await Pricing.PromotionCodes.RecordAsync(db, promotion.Id, a.Id, Pricing.PromotionRedemptionSources.Checkout, now, ct);
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);

            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionSubscribe, target, AuditStatus.Success,
                trialEnd is not null
                    ? $"The practice chose {plan.Name} ({interval}ly) with {Label(card)}. It starts when the trial ends."
                    : $"The practice chose {plan.Name} ({interval}ly) with {Label(card)}. First payment: {outcome.Payment}.");
            return Results.Ok(new PaymentResultDto(outcome.Payment, a.Status, a.PlanCode, trialEnd ?? now, null,
                outcome.InvoiceId, null, outcome.AmountPaid, outcome.Subscription?.Id));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionSubscribe, Target(a), AuditStatus.Failure, e.Message);
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>
    /// Pays an unpaid subscription invoice now (RD 9.2 "Retry payment", "Use a different card"). Paid: the plan is back to
    /// normal straight away, without waiting for Stripe's next retry.
    /// </summary>
    private static async Task<IResult> PayInvoice(Guid practiceId, string invoiceId, PayInvoiceRequest? request, HttpContext http,
        ClaimsPrincipal user, BackOfficeDbContext db, BillingService billing, MoneyMirror mirror, IStripeGateway stripe, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        if (a.StripeCustomerId is null || !invoiceId.StartsWith("in_", StringComparison.Ordinal))
            return Message(StatusCodes.Status404NotFound, "That invoice wasn't found.", "not_found");
        try
        {
            var invoice = await stripe.GetInvoiceAsync(invoiceId, ct);
            // Another customer's invoice is answered exactly like a missing one.
            if (invoice is null || invoice.CustomerId != a.StripeCustomerId)
                return Message(StatusCodes.Status404NotFound, "That invoice wasn't found.", "not_found");
            if (invoice.Status != "open" || (invoice.AmountRemaining ?? invoice.TotalIncGst) <= 0)
                return Message(StatusCodes.Status409Conflict, "This invoice doesn't need paying.", "not_open");

            StripeSavedMethod? card = null;
            if (!string.IsNullOrWhiteSpace(request?.PaymentMethodId))
            {
                card = (await stripe.ListPaymentMethodsAsync(a.StripeCustomerId, ct)).FirstOrDefault(m => m.Id == request.PaymentMethodId.Trim());
                if (card is null) return Message(StatusCodes.Status404NotFound, "That card wasn't found.", "not_found");
                if (request.MakeDefault)
                {
                    await stripe.SetDefaultPaymentMethodAsync(a.StripeCustomerId, a.StripeSubscriptionId, card.Id, ct);
                    CopyToAccount(a, card, clock.GetUtcNow().UtcDateTime);
                }
            }

            var outcome = await stripe.PayInvoiceAsync(invoice.Id, card?.Id, Key(http, "pay", a), ct);
            var target = Target(a);
            if (outcome.Payment == "paid")
            {
                var before = BillingService.PayloadFor(a);
                db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Unpaid invoice paid in Kavanii.");
                if (a.Status is BillingStatuses.PastDue or BillingStatuses.GracePeriod or BillingStatuses.Suspended)
                    billing.SetStatus(a, BillingService.PaidStatus(a), "An unpaid invoice was paid.");
                if (await stripe.GetInvoiceAsync(invoice.Id, ct) is { } now) await mirror.UpsertInvoiceAsync(a.Id, now, null, ct);
                if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCard, target,
                outcome.Payment == "failed" ? AuditStatus.Failure : AuditStatus.Success,
                $"The practice paid invoice {invoice.Number ?? invoice.Id}{(card is null ? "" : " with " + Label(card))}: {outcome.Payment}.");
            return Results.Ok(new PaymentResultDto(outcome.Payment, a.Status, a.PlanCode, null, outcome.ClientSecret, invoice.Id,
                outcome.Payment == "failed" ? outcome.PaymentError ?? "The card was declined." : null, outcome.AmountPaid, a.StripeSubscriptionId));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>
    /// Reads the subscription from Stripe again (after the person approved a payment with their bank), so the page shows the
    /// result without waiting for Stripe's event.
    /// </summary>
    private static async Task<IResult> Refresh(Guid practiceId, RefreshRequest? request, BackOfficeDbContext db, BillingService billing,
        IStripeGateway stripe, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var id = string.IsNullOrWhiteSpace(request?.SubscriptionId) ? a.StripeSubscriptionId : request.SubscriptionId.Trim();
        if (id is null) return Results.Ok(new { status = a.Status });
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        try
        {
            var s = await stripe.GetSubscriptionAsync(id, ct);
            // Another customer's subscription is ignored, exactly like a missing one.
            if (s is null || a.StripeCustomerId is null || s.CustomerId != a.StripeCustomerId) return Results.Ok(new { status = a.Status });
            var before = BillingService.PayloadFor(a);
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Stripe, null, "Read again from Stripe after a payment.");
            await billing.ApplySubscriptionAsync(a, s, ct);
            if (a.StripeSubscriptionId == s.Id && s.DefaultPaymentMethodId is { } pm
                && (await stripe.ListPaymentMethodsAsync(a.StripeCustomerId, ct)).FirstOrDefault(m => m.Id == pm) is { } card)
                CopyToAccount(a, card, a.UpdatedUtc);
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { status = a.Status, planCode = a.PlanCode });
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }
}
