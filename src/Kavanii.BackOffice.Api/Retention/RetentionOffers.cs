using System.Globalization;
using System.Net;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Retention;

public sealed record RetentionOfferRequest(string? Kind, decimal? PercentOff, int? Months, int? GraceDays, int? Credits,
    string? Reason);

public sealed record RetentionDecisionRequest(string? Note);

public sealed record RetentionOutcomeRequest(string? Outcome, string? Note);

/// <summary>A refusal with a status code and plain words, for the endpoint to send back.</summary>
public sealed class RetentionOfferException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class RetentionAuditActions
{
    public const string Offer = "retention.offer";
    public const string Approve = "retention.approve";
    public const string Reject = "retention.reject";
    public const string Withdraw = "retention.withdraw";
    public const string Outcome = "retention.outcome";
    public const string Run = "retention.run";
}

/// <summary>
/// Retention offers: a discount for some months, more time to pay, or free AI credits. An offer worth more than the
/// second-approver limit (D16, Billing money settings, default $200 inc GST), or a discount over the billing team's 20% limit, waits for a
/// Platform Owner (billing.prices:edit, the same people who approve promotions). Someone without billing.accounts:edit
/// needs a Billing person to approve even a small one. Nobody approves an offer they asked for, whatever their role.
/// </summary>
public sealed class RetentionOfferService(BackOfficeDbContext db, IStripeGateway stripe, BillingService billing,
    TrialCreditService trialCredits, KavaniiServiceClient kavanii, AuditLog audit, IConfiguration configuration,
    TimeProvider clock)
{
    public const int MaxGraceDays = 14;
    public const int MaxMonths = 12;
    public const string ReferencePrefix = "bo-retention-";

    private MoneySettings? _money;

    /// <summary>
    /// The same settings as money operations (Billing, Money settings): the D16 approval limit, which includes GST, and
    /// what an AI credit is worth (its price including GST). One place to change them.
    /// </summary>
    public async Task<MoneySettings> MoneyAsync(CancellationToken ct) => _money ??= await MoneySettings.ReadAsync(db, ct);

    /// <summary>D16: an offer worth more than the limit (compared including GST) needs a second approver.</summary>
    private static bool OverLimit(long valueExGstCents, MoneySettings money) =>
        BillingMath.RoundCents(valueExGstCents * 1.1m) > money.ApprovalThresholdCents;

    /// <summary>What credits are worth before GST, from the AI credit price (which includes GST).</summary>
    public static long CreditsValueExGst(int credits, MoneySettings money) => BillingMath.RoundCents(credits * money.AiCreditCents / 1.1m);

    public async Task<(RetentionOffer Offer, string Message)> CreateAsync(Guid accountId, RetentionOfferRequest? request,
        ClaimsPrincipal user, CancellationToken ct)
    {
        var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == accountId, ct)
                      ?? throw new RetentionOfferException(404, "That customer wasn't found.");
        var kind = (request?.Kind ?? "").Trim().ToLowerInvariant();
        if (!RetentionOfferKinds.All.Contains(kind))
            throw new RetentionOfferException(400, "Choose a discount, more time to pay or free AI credits.");
        var reason = (request?.Reason ?? "").Trim();
        if (reason.Length == 0) throw new RetentionOfferException(400, "Say why you're making this offer.");
        if (reason.Length > 500) throw new RetentionOfferException(400, "Keep the reason under 500 characters.");

        var now = clock.GetUtcNow().UtcDateTime;
        var offer = new RetentionOffer
        {
            AccountId = account.Id, Kind = kind, Reason = reason, CreatedUtc = now, UpdatedUtc = now,
            RequestedById = StaffId(user), RequestedByName = StaffName(user),
        };
        var mrr = await MrrAsync(account, now, ct);
        var money = await MoneyAsync(ct);
        var canBilling = Perms.Can(user, Perms.BillingEdit);

        switch (kind)
        {
            case RetentionOfferKinds.PercentOff:
                if (request!.PercentOff is not { } percent || percent <= 0 || percent > 100)
                    throw new RetentionOfferException(400, "The discount must be more than 0% and at most 100%.");
                if (decimal.Round(percent, 2) != percent)
                    throw new RetentionOfferException(400, "Use at most two decimal places for the discount.");
                if (request.Months is not (>= 1 and <= MaxMonths) || request.Months is not { } months)
                    throw new RetentionOfferException(400, $"Choose how many months, from 1 to {MaxMonths}.");
                if (account.Status == BillingStatuses.Cancelled)
                    throw new RetentionOfferException(409, "This customer has already cancelled. Offer a discount when they come back.");
                offer.PercentOff = percent;
                offer.Months = months;
                offer.ValueCents = BillingMath.RoundCents(mrr * percent / 100m * months);
                if (OverLimit(offer.ValueCents, money))
                    NeedsOwner(offer, $"Worth {Money(offer.ValueCents)} before GST, over the {Money(money.ApprovalThresholdCents)} (inc GST) limit for one person.");
                else if (percent > PricingEndpoints.BillingDiscountLimit)
                    NeedsOwner(offer, $"Over {PricingEndpoints.BillingDiscountLimit:0}% off, which needs a Platform Owner.");
                else if (!canBilling) NeedsBilling(offer);
                break;

            case RetentionOfferKinds.ExtendedGrace:
                if (request!.GraceDays is not (>= 1 and <= MaxGraceDays) || request.GraceDays is not { } days)
                    throw new RetentionOfferException(400, $"Choose from 1 to {MaxGraceDays} extra days.");
                if (account.Status != BillingStatuses.GracePeriod)
                    throw new RetentionOfferException(409, "More time to pay is only for a customer in their last days to pay.");
                offer.GraceDays = days;
                if (!canBilling) NeedsBilling(offer);
                break;

            case RetentionOfferKinds.FreeCredits:
                if (request!.Credits is not (>= TrialCreditService.MinCredits and <= TrialCreditService.MaxCredits) ||
                    request.Credits is not { } credits)
                    throw new RetentionOfferException(400,
                        $"Choose from {TrialCreditService.MinCredits:N0} to {TrialCreditService.MaxCredits:N0} credits.");
                offer.Credits = credits;
                offer.ValueCents = CreditsValueExGst(credits, money);
                offer.Reference = ReferencePrefix + offer.Id.ToString("N");
                if (OverLimit(offer.ValueCents, money))
                    NeedsOwner(offer, $"Worth {Money(offer.ValueCents)} before GST, over the {Money(money.ApprovalThresholdCents)} (inc GST) limit for one person.");
                else if (!canBilling) NeedsBilling(offer);
                break;
        }

        db.Set<RetentionOffer>().Add(offer);
        await db.SaveChangesAsync(ct);
        var target = Target(account);
        if (offer.ApproverPermission is not null)
        {
            await audit.WriteStaffAsync(user, RetentionAuditActions.Offer, target, AuditStatus.Success,
                $"{Describe(offer)} waiting for approval: {offer.ApprovalReason} Reason: {Cut(reason, 200)}");
            return (offer, $"{Describe(offer)} is waiting for approval. {offer.ApprovalReason}");
        }

        offer.Status = RetentionOfferStatuses.Applied; // provisional; ApplyAsync sets the real outcome
        var message = await ApplyAsync(offer, account, user, ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Offer, target,
            offer.Status == RetentionOfferStatuses.Applied ? AuditStatus.Success : AuditStatus.Failure,
            $"{Describe(offer)}: {message} Reason: {Cut(reason, 200)}");
        return (offer, message);
    }

    public async Task<(RetentionOffer Offer, string Message)> ApproveAsync(Guid offerId, RetentionDecisionRequest? request,
        ClaimsPrincipal user, CancellationToken ct)
    {
        var (offer, account) = await PendingAsync(offerId, ct);
        CheckApprover(offer, user);
        var now = clock.GetUtcNow().UtcDateTime;
        offer.DecidedById = StaffId(user);
        offer.DecidedByName = StaffName(user);
        offer.DecidedUtc = now;
        offer.DecisionNote = Cut(request?.Note?.Trim(), 500);
        offer.Status = RetentionOfferStatuses.Applied;
        var message = await ApplyAsync(offer, account, user, ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Approve, Target(account),
            offer.Status == RetentionOfferStatuses.Applied ? AuditStatus.Success : AuditStatus.Failure,
            $"Approved {Describe(offer)} asked for by {offer.RequestedByName}: {message}");
        return (offer, message);
    }

    public async Task<RetentionOffer> RejectAsync(Guid offerId, RetentionDecisionRequest? request, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var (offer, account) = await PendingAsync(offerId, ct);
        CheckApprover(offer, user);
        var note = (request?.Note ?? "").Trim();
        if (note.Length == 0) throw new RetentionOfferException(400, "Say why you're turning this offer down.");
        offer.Status = RetentionOfferStatuses.Rejected;
        offer.DecidedById = StaffId(user);
        offer.DecidedByName = StaffName(user);
        offer.DecidedUtc = clock.GetUtcNow().UtcDateTime;
        offer.DecisionNote = Cut(note, 500);
        offer.UpdatedUtc = offer.DecidedUtc.Value;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Reject, Target(account), AuditStatus.Success,
            $"Turned down {Describe(offer)} asked for by {offer.RequestedByName}. Why: {Cut(note, 200)}");
        return offer;
    }

    public async Task<RetentionOffer> WithdrawAsync(Guid offerId, ClaimsPrincipal user, CancellationToken ct)
    {
        var (offer, account) = await PendingAsync(offerId, ct);
        offer.Status = RetentionOfferStatuses.Withdrawn;
        offer.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Withdraw, Target(account), AuditStatus.Success,
            $"Withdrew {Describe(offer)} before it was approved.");
        return offer;
    }

    public async Task<RetentionOffer> SetOutcomeAsync(Guid offerId, RetentionOutcomeRequest? request, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var offer = await db.Set<RetentionOffer>().FirstOrDefaultAsync(o => o.Id == offerId, ct)
                    ?? throw new RetentionOfferException(404, "That offer wasn't found.");
        var outcome = (request?.Outcome ?? "").Trim().ToLowerInvariant();
        if (!RetentionOutcomes.All.Contains(outcome))
            throw new RetentionOfferException(400, "Choose open, accepted, declined, stayed or left.");
        var note = request?.Note?.Trim();
        if (note is { Length: > 500 }) throw new RetentionOfferException(400, "Keep the note under 500 characters.");
        offer.Outcome = outcome;
        offer.OutcomeNote = string.IsNullOrEmpty(note) ? null : note;
        offer.OutcomeUtc = clock.GetUtcNow().UtcDateTime;
        offer.UpdatedUtc = offer.OutcomeUtc.Value;
        await db.SaveChangesAsync(ct);
        var account = await db.BillingAccounts.AsNoTracking().FirstAsync(a => a.Id == offer.AccountId, ct);
        await audit.WriteStaffAsync(user, RetentionAuditActions.Outcome, Target(account), AuditStatus.Success,
            $"{Describe(offer)}: outcome {outcome}.");
        return offer;
    }

    /// <summary>Does what the offer says. Sets Status (applied or failed) and Result, saves, and returns plain words.</summary>
    private async Task<string> ApplyAsync(RetentionOffer offer, BillingAccount account, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        string message;
        var ok = true;
        try
        {
            switch (offer.Kind)
            {
                case RetentionOfferKinds.PercentOff:
                    if (!stripe.IsConfigured) throw new RetentionOfferException(503, BillingMessages.NotConnected);
                    var couponId = await stripe.CreateCouponAsync(
                        new StripeCouponRequest($"Retention {account.PracticeName}", null, offer.PercentOff, offer.Months!.Value), ct);
                    var appliedNow = account.StripeSubscriptionId is not null && account.Status != BillingStatuses.Cancelled;
                    if (appliedNow) await stripe.ApplyCouponAsync(account.StripeSubscriptionId!, couponId, ct);
                    offer.StripeCouponId = couponId;
                    db.Set<CustomerDiscount>().Add(new CustomerDiscount
                    {
                        BillingAccountId = account.Id, PercentOff = offer.PercentOff!.Value, Months = offer.Months!.Value,
                        Reason = Cut("Retention offer: " + offer.Reason, 500)!, StripeCouponId = couponId,
                        AppliedToSubscription = appliedNow,
                        CreatedBy = Cut(offer.DecidedByName is null ? offer.RequestedByName
                            : $"{offer.RequestedByName} (approved by {offer.DecidedByName})", 200)!,
                        CreatedUtc = now,
                    });
                    message = appliedNow
                        ? $"{offer.PercentOff:0.##}% off for {Months(offer.Months!.Value)} is on their Stripe subscription."
                        : $"{offer.PercentOff:0.##}% off for {Months(offer.Months!.Value)} will apply when they subscribe.";
                    break;

                case RetentionOfferKinds.ExtendedGrace:
                    if (account.Status != BillingStatuses.GracePeriod)
                        throw new RetentionOfferException(409, "They're no longer in their last days to pay, so nothing was changed.");
                    var from = account.GraceEndsUtc is { } g && g > now ? g : now;
                    account.GraceEndsUtc = from.AddDays(offer.GraceDays!.Value);
                    account.UpdatedUtc = now;
                    db.ChangeActor = SubscriptionChangeActor.Staff(user, "Retention offer: more time to pay.");
                    await billing.EnqueuePushAsync(account, ct);
                    message = $"They now have until {account.GraceEndsUtc:d MMM yyyy} to pay. Kavanii will be told.";
                    break;

                case RetentionOfferKinds.FreeCredits:
                    var credits = offer.Credits!.Value;
                    if (BillingStatuses.IsTrial(account.Status))
                    {
                        // The trial path keeps its own record and audit row; the offer's id makes retries add them once.
                        var grant = await trialCredits.GrantAsync(account, credits, "Retention offer: " + offer.Reason,
                            offer.Id, user, ct);
                        if (!grant.Ok) throw new RetentionOfferException(502, grant.Message);
                        message = grant.Message;
                    }
                    else
                    {
                        var result = await kavanii.AdjustCreditsAsync(account.PracticeId, new KavaniiCreditAdjustRequest(
                            "ai", credits, Cut("Retention offer: " + offer.Reason, 500)!, offer.Reference!,
                            offer.RequestedByName, offer.DecidedByName), ct);
                        message = result.Duplicate
                            ? $"Kavanii had already added these credits. Balance: {result.Balance:N0}."
                            : $"Added {credits:N0} AI credits. Balance: {result.Balance:N0}.";
                    }
                    break;

                default:
                    throw new RetentionOfferException(400, "That kind of offer isn't known.");
            }
        }
        catch (RetentionOfferException e)
        {
            ok = false;
            message = e.Message;
        }
        catch (StripeGatewayException e)
        {
            ok = false;
            message = e.Message;
        }
        catch (KavaniiServiceException e)
        {
            ok = false;
            message = e.Status == HttpStatusCode.NotFound
                ? "Kavanii doesn't have this way of adding credits yet. Nothing was added."
                : $"The credits weren't added: {e.Message}";
        }

        offer.Status = ok ? RetentionOfferStatuses.Applied : RetentionOfferStatuses.Failed;
        offer.AppliedUtc = ok ? now : null;
        offer.Result = Cut(message, 500);
        offer.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return message;
    }

    private async Task<(RetentionOffer, BillingAccount)> PendingAsync(Guid offerId, CancellationToken ct)
    {
        var offer = await db.Set<RetentionOffer>().FirstOrDefaultAsync(o => o.Id == offerId, ct)
                    ?? throw new RetentionOfferException(404, "That offer wasn't found.");
        if (offer.Status != RetentionOfferStatuses.PendingApproval)
            throw new RetentionOfferException(409, "This offer isn't waiting for approval any more.");
        var account = await db.BillingAccounts.FirstAsync(a => a.Id == offer.AccountId, ct);
        return (offer, account);
    }

    /// <summary>D16: the approver holds the permission the offer needs and isn't the person who asked (no exceptions).</summary>
    private static void CheckApprover(RetentionOffer offer, ClaimsPrincipal user)
    {
        if (string.Equals(offer.RequestedById, StaffId(user), StringComparison.OrdinalIgnoreCase))
            throw new RetentionOfferException(409, "You asked for this offer, so someone else must approve it.");
        if (offer.ApproverPermission is null || !Perms.Can(user, offer.ApproverPermission))
            throw new RetentionOfferException(403, offer.ApproverPermission == Perms.PricesEdit
                ? "Only a Platform Owner can approve this offer."
                : "Only someone in Billing can approve this offer.");
    }

    private static void NeedsOwner(RetentionOffer offer, string why)
    {
        offer.ApproverPermission = Perms.PricesEdit;
        offer.ApprovalReason = Cut(why + " A Platform Owner must approve it.", 300);
    }

    private static void NeedsBilling(RetentionOffer offer)
    {
        offer.ApproverPermission = Perms.BillingEdit;
        offer.ApprovalReason = "Someone in Billing must approve it.";
    }

    private async Task<long> MrrAsync(BillingAccount account, DateTime now, CancellationToken ct)
    {
        var plan = account.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == account.PlanCode, ct);
        if (plan is null) return 0;
        // A customer who is cancelling still pays until the period ends, so value the offer at their price.
        return BillingMath.RoundCents(BillingMath.MrrCents(account, plan, now));
    }

    public static string Describe(RetentionOffer o) => o.Kind switch
    {
        RetentionOfferKinds.PercentOff => $"Discount of {o.PercentOff:0.##}% for {Months(o.Months ?? 0)} (worth {Money(o.ValueCents)})",
        RetentionOfferKinds.ExtendedGrace => $"{o.GraceDays} more {(o.GraceDays == 1 ? "day" : "days")} to pay",
        RetentionOfferKinds.FreeCredits => $"{o.Credits:N0} free AI credits (worth {Money(o.ValueCents)})",
        _ => o.Kind,
    };

    private static string Months(int n) => n == 1 ? "1 month" : $"{n} months";

    public static string Money(long cents) => (cents / 100m).ToString("$#,##0.00", CultureInfo.InvariantCulture);

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    internal static string StaffId(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Subject)?.Value ?? "";

    internal static string StaffName(ClaimsPrincipal user) =>
        Cut(user.FindFirst(StaffClaims.Name)?.Value ?? user.FindFirst(StaffClaims.Email)?.Value ?? "Staff", 200)!;

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}
