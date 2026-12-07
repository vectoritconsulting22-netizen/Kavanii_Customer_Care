using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Notices;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>Why a practice cancelled (asked when they cancel in Kavanii). Kept when they undo it, with the undo time.</summary>
public sealed class CancellationRecord
{
    public long Id { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>One of <see cref="CancelReasons"/>.</summary>
    public string Reason { get; set; } = CancelReasons.Other;

    public string? Feedback { get; set; }

    /// <summary>kavanii (the practice) or staff.</summary>
    public string Source { get; set; } = "kavanii";

    public DateTime RequestedUtc { get; set; }

    /// <summary>When access ends (the end of the paid period).</summary>
    public DateTime? EndsAtUtc { get; set; }

    /// <summary>When the cancellation was undone, if it was.</summary>
    public DateTime? WithdrawnUtc { get; set; }
}

public sealed class CancellationRecordConfiguration : IEntityTypeConfiguration<CancellationRecord>
{
    public void Configure(EntityTypeBuilder<CancellationRecord> e)
    {
        e.ToTable("CancellationRecord");
        e.HasKey(x => x.Id);
        e.Property(x => x.Reason).HasMaxLength(30).IsRequired();
        e.Property(x => x.Feedback).HasMaxLength(CancelReasons.MaxFeedback);
        e.Property(x => x.Source).HasMaxLength(10).IsRequired();
        e.HasIndex(x => new { x.AccountId, x.RequestedUtc });
    }
}

public static class CancelReasons
{
    public const string TooExpensive = "too_expensive";
    public const string MissingFeatures = "missing_features";
    public const string Switching = "switching";
    public const string Closing = "closing";
    public const string NotUsing = "not_using";
    public const string Other = "other";
    public const int MaxFeedback = 1000;

    public static readonly string[] All = [TooExpensive, MissingFeatures, Switching, Closing, NotUsing, Other];

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [TooExpensive] = "Too expensive",
        [MissingFeatures] = "Missing features",
        [Switching] = "Moving to another system",
        [Closing] = "Closing the practice",
        [NotUsing] = "Not using it",
        [Other] = "Other",
    };
}

public sealed record PreviewRequest(string? PlanCode, string? Interval);

/// <summary>Cents. DueNowIncGst below zero is a credit. Effective is "now" (pro rata on the next invoice) or "period_end".</summary>
public sealed record PreviewDto(long DueNowExGst, long DueNowGst, long DueNowIncGst, long RenewalIncGst, DateTime? RenewalDate,
    string Effective);

public sealed record CancelRequest(string? Reason, string? Feedback);

public sealed record CancelDto(string Status, DateTime? EndsAt);

public sealed record ReactivateDto(string Status, DateTime? RenewsAt);

/// <summary>
/// Contract 5.5 to 5.7: the price of a plan change before it's made, and cancelling or undoing a cancellation from Kavanii's
/// Settings, Subscription. Same service auth as checkout and the portal.
/// </summary>
public static class PracticePortalEndpoints
{
    public const string ActionCancel = "billing.practice-cancel";
    public const string ActionReactivate = "billing.practice-reactivate";
    public const string ActionPreview = "billing.practice-preview";

    public static void MapPracticePortalEndpoints(this IEndpointRouteBuilder app)
    {
        var practices = app.MapGroup("/api/v1/practices/{practiceId:guid}").WithTags("Service API: billing");
        practices.MapPost("/preview", Preview).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/cancel", Cancel).RequireAuthorization(Policies.SubscriptionsWrite);
        practices.MapPost("/reactivate", Reactivate).RequireAuthorization(Policies.SubscriptionsWrite);
    }

    private static IResult Message(int status, string message) =>
        Results.Json(new Dictionary<string, string> { ["message"] = message }, statusCode: status);

    private static bool HasLive(BillingAccount a) => a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled;

    private static string Caller(ClaimsPrincipal user) => user.FindFirst("sub")?.Value ?? "kavanii";

    /// <summary>A Stripe key for one cancel or undo of one account in one state, so a retried call isn't applied twice.</summary>
    public static string CancelKey(BillingAccount a, bool cancel) =>
        $"cancel-{a.Id:N}-{(cancel ? "on" : "off")}-{a.UpdatedUtc.Ticks}";

    private static async Task<IResult> Preview(Guid practiceId, PreviewRequest? request, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, CancellationToken ct)
    {
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval)) return Message(StatusCodes.Status400BadRequest, "Choose monthly or yearly.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Message(StatusCodes.Status400BadRequest, "That plan doesn't exist.");
        if (!HasLive(account))
            return Message(StatusCodes.Status409Conflict, "There's no subscription to change yet. Choose a plan to start one.");
        var priceId = plan.StripePriceIdFor(interval);
        if (string.IsNullOrEmpty(priceId))
            return Message(StatusCodes.Status409Conflict, "That plan isn't ready yet. Please try again later.");
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();

        try
        {
            var p = await stripe.PreviewPlanChangeAsync(account.StripeSubscriptionId!, priceId, await billing.GstTaxRateIdAsync(ct), ct);
            // Plan changes are made straight away (pro rata), the same as checkout does them.
            return Results.Ok(new PreviewDto(p.DueNowExGst, p.DueNowGst, p.DueNowIncGst, p.RenewalIncGst,
                p.RenewalDate ?? account.CurrentPeriodEndUtc, "now"));
        }
        catch (StripeGatewayException e)
        {
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Cancel(Guid practiceId, CancelRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, NoticeService notices, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var reason = (request?.Reason ?? "").Trim().ToLowerInvariant();
        if (!CancelReasons.All.Contains(reason))
            return Message(StatusCodes.Status400BadRequest, "Choose a reason for cancelling.");
        var feedback = string.IsNullOrWhiteSpace(request?.Feedback) ? null : request!.Feedback!.Trim();
        if (feedback is { Length: > CancelReasons.MaxFeedback })
            return Message(StatusCodes.Status400BadRequest, $"Keep the comments to {CancelReasons.MaxFeedback} characters.");
        if (!HasLive(a))
            return Message(StatusCodes.Status409Conflict, a.Status == BillingStatuses.Cancelled
                ? "This plan has already ended."
                : "There's no paid plan to cancel.");
        var target = $"{a.PracticeName} ({a.PracticeId})";
        if (a.CancelAtPeriodEnd) return Results.Ok(new CancelDto(a.Status, a.CurrentPeriodEndUtc));
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();

        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var info = await stripe.SetCancelAtPeriodEndAsync(a.StripeSubscriptionId!, true, ct, CancelKey(a, true));
            var before = BillingService.PayloadFor(a);
            const string why = "Cancelled by the practice in Kavanii.";
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, why);
            await billing.ApplySubscriptionAsync(a, info, ct);
            a.CancelAtPeriodEnd = true;
            billing.MatchCancellation(a, why);
            a.UpdatedUtc = now;
            db.Set<CancellationRecord>().Add(new CancellationRecord
            {
                AccountId = a.Id, Reason = reason, Feedback = feedback, Source = "kavanii", RequestedUtc = now,
                EndsAtUtc = a.CurrentPeriodEndUtc,
            });
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);

            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCancel, target, AuditStatus.Success,
                $"The practice cancelled. Access continues until {Day(a.CurrentPeriodEndUtc)}. Reason: {CancelReasons.Labels[reason]}." +
                (feedback is null ? "" : " They left a comment."));
            await QueueStatusNoticeAsync(notices, a, NoticeTriggers.CancellationScheduled,
                NoticeEngine.DayKey(a.CurrentPeriodEndUtc ?? now), ct);
            return Results.Ok(new CancelDto(a.Status, a.CurrentPeriodEndUtc));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionCancel, target, AuditStatus.Failure, e.Message);
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    private static async Task<IResult> Reactivate(Guid practiceId, ClaimsPrincipal user, BackOfficeDbContext db,
        BillingService billing, IStripeGateway stripe, NoticeService notices, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.PracticeId == practiceId, ct);
        if (a is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        if (a.Status == BillingStatuses.Cancelled)
            return Message(StatusCodes.Status409Conflict, "This plan has already ended. Choose a plan to start again.");
        if (!HasLive(a)) return Message(StatusCodes.Status409Conflict, "There's no paid plan to undo a cancellation for.");
        if (!a.CancelAtPeriodEnd) return Results.Ok(new ReactivateDto(a.Status, a.CurrentPeriodEndUtc));
        if (!stripe.IsConfigured) return BillingServiceEndpoints.NotConnected();

        var target = $"{a.PracticeName} ({a.PracticeId})";
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var info = await stripe.SetCancelAtPeriodEndAsync(a.StripeSubscriptionId!, false, ct, CancelKey(a, false));
            var before = BillingService.PayloadFor(a);
            const string why = "Cancellation undone by the practice in Kavanii.";
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, why);
            await billing.ApplySubscriptionAsync(a, info, ct);
            a.CancelAtPeriodEnd = false;
            billing.MatchCancellation(a, why);
            a.UpdatedUtc = now;
            var open = await db.Set<CancellationRecord>().Where(r => r.AccountId == a.Id && r.WithdrawnUtc == null)
                .OrderByDescending(r => r.RequestedUtc).FirstOrDefaultAsync(ct);
            if (open is not null) open.WithdrawnUtc = now;
            if (BillingService.PayloadFor(a) != before) await billing.EnqueuePushAsync(a, ct);
            await db.SaveChangesAsync(ct);

            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionReactivate, target, AuditStatus.Success,
                $"The practice undid their cancellation. The plan renews on {Day(a.CurrentPeriodEndUtc)}.");
            // The status goes back to active, which the notice scan doesn't announce, so tell them here (once a day at most).
            await QueueStatusNoticeAsync(notices, a, NoticeTriggers.Reactivated, "undo-" + NoticeEngine.DayKey(now), ct);
            return Results.Ok(new ReactivateDto(a.Status, a.CurrentPeriodEndUtc));
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteAsync(AuditActorTypes.Service, Caller(user), "Kavanii", ActionReactivate, target, AuditStatus.Failure, e.Message);
            return BillingServiceEndpoints.Error(StatusCodes.Status502BadGateway, "stripe_error", e.Message);
        }
    }

    /// <summary>Makes the notice now (sent by the background loop). Uses the same id the scan would, so it is never doubled.</summary>
    private static async Task QueueStatusNoticeAsync(NoticeService notices, BillingAccount a, string trigger, string period,
        CancellationToken ct)
    {
        var plan = a.PlanCode;
        await notices.QueueAsync(a, trigger, period,
            new NoticeValues(a.PracticeName, await notices.PlanNameAsync(plan, ct), Date: a.CurrentPeriodEndUtc is { } d ? NoticeText.Day(d) : null,
                Link: NoticeTriggers.DefaultLink), "Kavanii", ct: ct);
    }

    private static string Day(DateTime? value) => value is { } d ? NoticeText.Day(d) : "the end of the period";
}
