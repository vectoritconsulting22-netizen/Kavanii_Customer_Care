using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

public sealed record PlanChangeRequest(string? PlanCode, string? Interval, string? PromotionCode = null);

/// <summary>
/// Direction is up (bigger plan, or a dearer way of paying: starts now, the difference is paid now) or down (starts at the
/// next billing date, nothing to pay now). DueNow* is what's charged today for the rest of the period; Renewal* is each
/// bill after that. Practitioners: what the new plan covers (0 = no limit).
/// </summary>
public sealed record PlanChangePreviewDto(string Direction, string Effective, DateTime? EffectiveAt, long DueNowExGst, long DueNowGst,
    long DueNowIncGst, long RenewalExGst, long RenewalIncGst, DateTime? RenewalDate, int Practitioners, string? PaymentMethod);

/// <summary>
/// Payment is paid, requires_action (ClientSecret: the bank wants the person to approve; nothing has changed yet), failed
/// (Error, plainly; nothing changed) or scheduled (a downgrade, from EffectiveAt).
/// </summary>
public sealed record PlanChangeResultDto(string Payment, string Direction, string Status, string? PlanCode, DateTime? EffectiveAt,
    string? ClientSecret = null, string? Error = null, long? AmountPaid = null, string? SubscriptionId = null, string? InvoiceId = null);

/// <summary>
/// Changing a paid plan from Kavanii (RD 6.4 and 6.5, 2026-12-08): an upgrade starts now and the difference for the rest of
/// the period is paid now; the plan only changes once Stripe says the payment went through. A downgrade starts at the next
/// billing date through a Stripe subscription schedule, and can be cancelled until then. Kavanii chooses which practitioners
/// stay before it confirms a downgrade that leaves too few places.
/// </summary>
public static class PracticePlanChangeEndpoints
{
    public const string Action = "billing.practice-plan-change";

    public static void MapPracticePlanChangeEndpoints(this IEndpointRouteBuilder app)
    {
        var practices = app.MapGroup("/api/v1/practices/{practiceId:guid}").WithTags("Service API: billing");
        practices.MapPost("/plan-change/preview", Preview).RequireAuthorization(Policies.SubscriptionsRead);
        practices.MapPost("/plan-change", Change).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapDelete("/plan-change", CancelScheduled).RequireAuthorization(Policies.SubscriptionsWrite);
    }

    private static string Caller(ClaimsPrincipal user) => user.FindFirst("sub")?.Value ?? "kavanii";

    private static IResult Message(int status, string message, string error = "invalid_request") =>
        PracticePaymentEndpoints.Message(status, message, error);

    /// <summary>What a plan costs over a year, to compare plans paid monthly and yearly.</summary>
    internal static long Yearly(Plan p, string interval) =>
        interval == BillingIntervals.Year ? p.AnnualExGstCents : p.MonthlyExGstCents * 12;

    private static long PriceOf(Plan p, string interval) =>
        interval == BillingIntervals.Year ? p.AnnualExGstCents : p.MonthlyExGstCents;

    private static long Gst(long exGst) => (long)Math.Round(exGst / 10m, MidpointRounding.AwayFromZero);

    private sealed record Checked(BillingAccount Account, Plan Plan, Plan? Current, string Interval, string PriceId, string Direction);

    /// <summary>The account, the plan asked for and which way the change goes; or why it can't be done.</summary>
    private static async Task<(Checked? Ok, IResult? Problem)> CheckAsync(Guid practiceId, PlanChangeRequest? request, bool track,
        BackOfficeDbContext db, IStripeGateway stripe, CancellationToken ct)
    {
        var a = track
            ? await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct)
            : await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return (null, BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found"));
        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval)) return (null, Message(StatusCodes.Status400BadRequest, "Choose monthly or annual."));
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return (null, Message(StatusCodes.Status400BadRequest, "That plan doesn't exist."));
        var priceId = plan.StripePriceIdFor(interval);
        if (string.IsNullOrEmpty(priceId))
            return (null, Message(StatusCodes.Status409Conflict, "That plan isn't ready yet. Please try again later.", "plan_not_ready"));
        if (!stripe.IsConfigured) return (null, BillingServiceEndpoints.NotConnected());
        if (a.StripeSubscriptionId is null || !BillingStatuses.IsPaying(a.Status))
            return (null, Message(StatusCodes.Status409Conflict, "Choose a plan first.", "no_plan"));
        if (a.CancelAtPeriodEnd)
            return (null, Message(StatusCodes.Status409Conflict, "Your plan is set to cancel. Keep your plan first, then change it.", "cancelling"));
        var current = a.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == a.PlanCode, ct);
        if (a.PlanCode == plan.Code && a.Interval == interval)
            return (null, Message(StatusCodes.Status409Conflict, a.ScheduledPlanCode is null
                ? "This is the plan you have now."
                : "This is the plan you have now. To stay on it, cancel the scheduled change.", "same_plan"));
        var direction = current is null || Yearly(plan, interval) > Yearly(current, a.Interval)
                        // A bigger plan at the same yearly cost still counts as an upgrade (more practitioners now).
                        || (Yearly(plan, interval) == Yearly(current, a.Interval) && plan.Practitioners > current.Practitioners)
            ? "up" : "down";
        if (direction == "up" && a.ScheduledPlanCode is not null)
            return (null, Message(StatusCodes.Status409Conflict,
                "A change to a smaller plan is scheduled. Cancel the scheduled change first, then upgrade.", "change_scheduled"));
        return (new Checked(a, plan, current, interval, priceId, direction), null);
    }

    private static async Task<IResult> Preview(Guid practiceId, PlanChangeRequest? request, BackOfficeDbContext db, BillingService billing,
        IStripeGateway stripe, CancellationToken ct)
    {
        var (c, problem) = await CheckAsync(practiceId, request, track: false, db, stripe, ct);
        if (c is null) return problem!;
        var a = c.Account;
        var renewalEx = PriceOf(c.Plan, c.Interval);
        if (c.Direction == "down")
            return Results.Ok(new PlanChangePreviewDto("down", "period_end", a.CurrentPeriodEndUtc, 0, 0, 0, renewalEx, renewalEx + Gst(renewalEx),
                a.CurrentPeriodEndUtc, c.Plan.Practitioners, a.PaymentMethodLabel));
        try
        {
            var p = await stripe.PreviewPlanChangeAsync(a.StripeSubscriptionId!, c.PriceId, await billing.GstTaxRateIdAsync(ct), ct);
            return Results.Ok(new PlanChangePreviewDto("up", "now", DateTime.UtcNow, Math.Max(0, p.DueNowExGst), Math.Max(0, p.DueNowGst),
                Math.Max(0, p.DueNowIncGst), renewalEx, p.RenewalIncGst, p.RenewalDate ?? a.CurrentPeriodEndUtc, c.Plan.Practitioners,
                a.PaymentMethodLabel));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Change(Guid practiceId, PlanChangeRequest? request, HttpContext http, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (c, problem) = await CheckAsync(practiceId, request, track: true, db, stripe, ct);
        if (c is null) return problem!;
        var a = c.Account;
        var target = $"{a.PracticeName} ({a.PracticeId})";
        var now = clock.GetUtcNow().UtcDateTime;
        var sent = http.Request.Headers["Idempotency-Key"].ToString().Trim();
        var key = $"change-{a.Id:N}-{(sent.Length is > 0 and <= 80 && sent.All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_') ? sent : Guid.NewGuid().ToString("N"))}";
        try
        {
            var taxRateId = await billing.GstTaxRateIdAsync(ct);
            if (c.Direction == "down")
            {
                if (!string.IsNullOrWhiteSpace(request!.PromotionCode))
                    return Message(StatusCodes.Status400BadRequest, "Codes can only be used when you choose a plan or upgrade.", Pricing.PromotionCodes.InvalidCode);
                // A change already scheduled is replaced by this one.
                if (a.StripeScheduleId is { } old) await stripe.ReleaseScheduleAsync(old, ct);
                var schedule = await stripe.ScheduleChangeAtRenewalAsync(a.StripeSubscriptionId!, c.PriceId, taxRateId, key, ct);
                db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Downgrade scheduled in Kavanii.");
                a.ScheduledPlanCode = c.Plan.Code;
                a.ScheduledInterval = c.Interval;
                a.ScheduledChangeUtc = schedule.EffectiveUtc;
                a.StripeScheduleId = schedule.Id;
                a.UpdatedUtc = now;
                await db.SaveChangesAsync(ct);
                await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, target, AuditStatus.Success,
                    $"The practice scheduled a change to {c.Plan.Name} ({c.Interval}ly) from {schedule.EffectiveUtc:yyyy-MM-dd}.");
                return Results.Ok(new PlanChangeResultDto("scheduled", "down", a.Status, a.PlanCode, schedule.EffectiveUtc));
            }

            Pricing.Promotion? promotion = null;
            if (!string.IsNullOrWhiteSpace(request!.PromotionCode))
            {
                var (promo, why) = await Pricing.PromotionCodes.CheckAsync(db, a, request.PromotionCode, c.Plan, c.Interval, now, ct);
                if (promo is null) return Message(StatusCodes.Status400BadRequest, why ?? "That code can't be used.", Pricing.PromotionCodes.InvalidCode);
                promotion = promo;
            }
            var outcome = await stripe.UpgradeNowAsync(a.StripeSubscriptionId!, c.PriceId, taxRateId, promotion?.StripePromotionCodeId, key, ct);
            if (outcome.Payment == "failed")
            {
                await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, target, AuditStatus.Failure,
                    $"The upgrade to {c.Plan.Name} wasn't made: the payment didn't go through ({outcome.PaymentError}).");
                return Results.Ok(new PlanChangeResultDto("failed", "up", a.Status, a.PlanCode, null,
                    Error: outcome.PaymentError ?? "The card was declined."));
            }
            if (outcome.Payment == "requires_action")
            {
                // Nothing changes until the bank approves and Stripe applies the change (the page then asks for a refresh).
                await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, target, AuditStatus.Success,
                    $"The practice asked to upgrade to {c.Plan.Name} ({c.Interval}ly). The bank asked them to approve the payment.");
                return Results.Ok(new PlanChangeResultDto("requires_action", "up", a.Status, a.PlanCode, null, outcome.ClientSecret,
                    SubscriptionId: a.StripeSubscriptionId, InvoiceId: outcome.InvoiceId));
            }

            var before = BillingService.PayloadFor(a);
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Upgrade in Kavanii.");
            if (outcome.Subscription is { } s)
                await billing.ApplySubscriptionAsync(a, s with { PlanCode = c.Plan.Code, Interval = c.Interval }, ct);
            if (promotion is not null)
                await Pricing.PromotionCodes.RecordAsync(db, promotion.Id, a.Id, Pricing.PromotionRedemptionSources.Checkout, now, ct);
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, target, AuditStatus.Success,
                $"The practice upgraded to {c.Plan.Name} ({c.Interval}ly). Paid now: {outcome.AmountPaid ?? 0} cents.");
            return Results.Ok(new PlanChangeResultDto(outcome.Payment == "none" ? "paid" : outcome.Payment, "up", a.Status, a.PlanCode, now,
                AmountPaid: outcome.AmountPaid, SubscriptionId: a.StripeSubscriptionId, InvoiceId: outcome.InvoiceId));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, target, AuditStatus.Failure, e.Message);
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>Keeps the current plan: the scheduled change is dropped (RD 6.5 "Cancel scheduled downgrade").</summary>
    private static async Task<IResult> CancelScheduled(Guid practiceId, ClaimsPrincipal user, BackOfficeDbContext db, IStripeGateway stripe,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (a.ScheduledPlanCode is null) return Message(StatusCodes.Status404NotFound, "No plan change is scheduled.", "not_found");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();
        try
        {
            if (a.StripeScheduleId is { } id) await stripe.ReleaseScheduleAsync(id, ct);
            var was = a.ScheduledPlanCode;
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Scheduled change cancelled in Kavanii.");
            a.ScheduledPlanCode = null;
            a.ScheduledInterval = null;
            a.ScheduledChangeUtc = null;
            a.StripeScheduleId = null;
            a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", Action, $"{a.PracticeName} ({a.PracticeId})",
                AuditStatus.Success, $"The practice cancelled the scheduled change to {was}.");
            return Results.Ok(new { status = a.Status, planCode = a.PlanCode });
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }
}
