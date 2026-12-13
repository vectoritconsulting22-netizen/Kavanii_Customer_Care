using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>What a staff member asks for. Only the fields for the kind are read; the server checks every amount.</summary>
public sealed record MoneyRequestInput(string? Kind, long? AmountCents = null, string? InvoiceId = null, string? Mode = null,
    string? Description = null, bool? ChargeNow = null, string? CreditType = null, long? Credits = null,
    decimal? PercentOff = null, int? Months = null, string? Reason = null);

/// <summary>The outcome of asking, approving, rejecting, cancelling or retrying. Error is set (with a status) when refused.</summary>
public sealed record MoneyOutcome(MoneyRequest? Request, string Message, int Status = StatusCodes.Status200OK)
{
    public bool Ok => Status < 400;

    public static MoneyOutcome Refused(int status, string message) => new(null, message, status);
}

/// <summary>
/// Refunds, credit notes, one-off charges, credit adjustments and discounts (decision D16). At or under the approval limit
/// a person with billing.money:edit acts straight away; over it the request waits for a different person with
/// billing.approve:edit. Nobody approves their own, whatever else they hold. Approved requests run at once; a failure is
/// recorded and can be tried again (Stripe and Kavanii calls carry the request's id, so a retry never doubles up).
/// </summary>
public sealed class MoneyOperations(
    BackOfficeDbContext db,
    IStripeGateway stripe,
    KavaniiServiceClient kavanii,
    BillingService billing,
    AuditLog audit,
    TimeProvider clock,
    ILogger<MoneyOperations> logger)
{
    public const int MaxReason = 500;
    public const int MaxDescription = 200;
    public const long MaxCredits = 1_000_000;
    public const int SendInvoiceDays = 14;

    /// <summary>An approved request that hasn't finished after this long can be tried again (the first try was cut off).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    public const string SelfApprovalMessage = "You asked for this, so a different person must approve it.";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static string Money(long cents) => MoneyMirror.Money(cents);

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    public static string StaffId(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Subject)?.Value ?? "";

    private static string StaffName(ClaimsPrincipal user) =>
        Cut(user.FindFirst(StaffClaims.Name)?.Value ?? user.FindFirst(StaffClaims.Email)?.Value ?? "Staff", 200)!;

    private static string? StaffEmail(ClaimsPrincipal user) => Cut(user.FindFirst(StaffClaims.Email)?.Value, 256);

    // ---------- Asking ----------

    /// <summary>Checks the request, then runs it straight away (at or under the limit) or leaves it for approval.</summary>
    public async Task<MoneyOutcome> CreateAsync(BillingAccount account, MoneyRequestInput input, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var settings = await MoneySettings.ReadAsync(db, ct);
        var kind = (input.Kind ?? "").Trim().ToLowerInvariant();
        if (!MoneyRequestKinds.All.Contains(kind))
            return MoneyOutcome.Refused(400, "Choose refund, credit note, one-off charge, credit adjustment or discount.");
        var reason = (input.Reason ?? "").Trim();
        if (reason.Length == 0) return MoneyOutcome.Refused(400, "Give a reason. It's kept with the request and in the audit log.");
        if (reason.Length > MaxReason) return MoneyOutcome.Refused(400, $"Keep the reason to {MaxReason} characters.");

        var request = new MoneyRequest
        {
            AccountId = account.Id,
            Kind = kind,
            Reason = reason,
            RequestedById = Cut(StaffId(user), 64)!,
            RequestedByName = StaffName(user),
            RequestedByEmail = StaffEmail(user),
            RequestedUtc = Now,
            UpdatedUtc = Now,
        };

        var error = kind switch
        {
            MoneyRequestKinds.Refund => await FillRefundAsync(request, account, input, ct),
            MoneyRequestKinds.CreditNote => await FillCreditNoteAsync(request, account, input, ct),
            MoneyRequestKinds.OneOffCharge => FillOneOff(request, input),
            MoneyRequestKinds.CreditAdjustment => FillCreditAdjustment(request, input, settings),
            _ => await FillDiscountAsync(request, account, input, user, ct),
        };
        if (error is not null) return error;

        request.NeedsApproval = settings.NeedsApproval(request.AmountCents);
        var direct = !request.NeedsApproval;
        if (direct && NotConnected(kind) is { } down) return down;

        request.Status = direct ? MoneyRequestStatuses.Approved : MoneyRequestStatuses.PendingApproval;
        db.MoneyRequests.Add(request);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Request, Target(account), AuditStatus.Success,
            $"Asked for request {request.Id}: {Describe(request)}. " +
            (direct ? "At or under the approval limit, so it goes ahead now." : $"Over the {Money(settings.ApprovalThresholdCents)} approval limit, so it needs a second person.") +
            $" Reason: {reason}");

        if (!direct)
            return new MoneyOutcome(request,
                $"Needs a second person to approve. {MoneyRequestKinds.Label(kind)} of {Money(request.AmountCents)} is over the {Money(settings.ApprovalThresholdCents)} limit.",
                StatusCodes.Status202Accepted);

        await ExecuteAsync(request, account, user, ct);
        return new MoneyOutcome(request, request.Outcome ?? "Done.",
            request.Status == MoneyRequestStatuses.Done ? StatusCodes.Status200OK : StatusCodes.Status502BadGateway);
    }

    // ---------- Referral rewards (D6) ----------

    /// <summary>The referral program, as the person asking for its rewards. Nobody can be it, so any staff member with
    /// billing.approve:edit can approve one over the limit.</summary>
    public const string ReferralProgramId = "system:referrals";

    public const string ReferralProgramName = "Referral program";

    public static readonly ClaimsPrincipal ReferralProgram = new(new ClaimsIdentity(
    [
        new Claim(StaffClaims.Subject, ReferralProgramId),
        new Claim(StaffClaims.Name, ReferralProgramName),
        new Claim(SystemClaim, "true"),
    ], "system"));

    private const string SystemClaim = "kbo:system";

    private static bool IsSystem(ClaimsPrincipal user) => user.HasClaim(SystemClaim, "true");

    /// <summary>
    /// Makes the money request for a referral reward and, at or under the approval limit, runs it straight away. The
    /// reward's MoneyRequestId is set and saved. Over the limit it waits for a person with billing.approve:edit.
    /// </summary>
    public async Task<MoneyRequest> CreateReferralRewardAsync(BillingAccount account, Referrals.ReferralReward reward, string reason,
        CancellationToken ct)
    {
        var settings = await MoneySettings.ReadAsync(db, ct);
        var request = new MoneyRequest
        {
            AccountId = account.Id,
            Kind = MoneyRequestKinds.ReferralReward,
            AmountExGstCents = reward.AmountCents,
            AmountCents = BillingMath.IncGst(reward.AmountCents),
            Description = Cut(Referrals.ReferralRewardSides.Label(reward.Side), MaxDescription),
            Reason = Cut(reason, MaxReason)!,
            RequestedById = ReferralProgramId,
            RequestedByName = ReferralProgramName,
            RequestedUtc = Now,
            UpdatedUtc = Now,
        };
        request.NeedsApproval = settings.NeedsApproval(request.AmountCents);
        request.Status = request.NeedsApproval || !stripe.IsConfigured ? MoneyRequestStatuses.PendingApproval : MoneyRequestStatuses.Approved;
        db.MoneyRequests.Add(request);
        await db.SaveChangesAsync(ct);
        reward.MoneyRequestId = request.Id;
        reward.UpdatedUtc = Now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.System, ReferralProgramId, ReferralProgramName, MoneyAuditActions.Request, Target(account),
            AuditStatus.Success, $"Asked for request {request.Id}: {Describe(request)}. " +
            (request.NeedsApproval
                ? $"Over the {Money(settings.ApprovalThresholdCents)} approval limit, so it needs a person to approve it."
                : request.Status == MoneyRequestStatuses.Approved
                    ? "At or under the approval limit, so it goes ahead now."
                    : "Stripe isn't connected, so it waits until someone approves it.") + $" Reason: {reason}");
        if (request.Status == MoneyRequestStatuses.Approved) await ExecuteAsync(request, account, ReferralProgram, ct);
        return request;
    }

    private async Task<string> ReferralRewardAsync(MoneyRequest r, BillingAccount a, CancellationToken ct)
    {
        var reward = await db.Set<Referrals.ReferralReward>().FirstOrDefaultAsync(x => x.MoneyRequestId == r.Id, ct)
                     ?? throw new MoneyCheckException("The referral this reward is for wasn't found.");
        if (reward.Status == Referrals.ReferralRewardStatuses.Reversed)
            throw new MoneyCheckException("This reward was reversed, so no discount was made.");
        var couponId = reward.StripeCouponId ?? await stripe.CreateDiscountCouponAsync(
            new StripeCouponRequest($"Referral {a.PracticeName}", reward.AmountCents, null, 0, StripeCouponDurations.Once),
            Key(r, "coupon"), ct);
        reward.StripeCouponId = couponId;
        if (reward.Status is Referrals.ReferralRewardStatuses.Pending or Referrals.ReferralRewardStatuses.Rejected)
            reward.Status = Referrals.ReferralRewardStatuses.Ready;
        reward.UpdatedUtc = Now;
        r.Reference = couponId;
        await db.SaveChangesAsync(ct);
        var applied = await Referrals.ReferralRewards.TryApplyAsync(db, stripe, reward, a, Now, ct);
        var what = $"{Money(reward.AmountCents)} off (before GST), once";
        return applied
            ? $"Referral discount made: {what}. Applied to the Stripe subscription, so it comes off the next invoice."
            : reward.Side == Referrals.ReferralRewardSides.Referred
                ? $"Welcome discount made: {what}. It goes on their first checkout."
                : $"Referral discount made: {what}. It goes on the next invoice that has no other discount.";
    }

    private Task AuditAsync(ClaimsPrincipal user, string action, string target, string status, string detail) =>
        IsSystem(user)
            ? audit.WriteAsync(AuditActorTypes.System, StaffId(user), StaffName(user), action, target, status, detail)
            : audit.WriteStaffAsync(user, action, target, status, detail);

    private MoneyOutcome? NotConnected(string kind)
    {
        if (kind == MoneyRequestKinds.CreditAdjustment)
            return kavanii.IsConfigured ? null : MoneyOutcome.Refused(503, "The Kavanii connection isn't set up on this server.");
        return stripe.IsConfigured ? null : MoneyOutcome.Refused(503, BillingMessages.NotConnected);
    }

    /// <summary>The invoice to refund or credit: from the mirror, or read from Stripe once. Zoho invoices are refused.</summary>
    private async Task<(BillingInvoice? Invoice, MoneyOutcome? Error)> InvoiceAsync(BillingAccount account, string? invoiceId,
        CancellationToken ct)
    {
        var id = (invoiceId ?? "").Trim();
        if (id.Length == 0) return (null, MoneyOutcome.Refused(400, "Choose the invoice."));
        if (id.StartsWith("zoho-", StringComparison.OrdinalIgnoreCase) ||
            await db.ImportedInvoices.AnyAsync(i => i.AccountId == account.Id && i.Number == id, ct))
            return (null, MoneyOutcome.Refused(409,
                "That invoice came from Zoho, so it isn't in Stripe. Refund or credit it outside the Back Office, for example by bank transfer."));

        var row = await db.BillingInvoices.FirstOrDefaultAsync(i => i.StripeInvoiceId == id, ct);
        if (row is null && stripe.IsConfigured && account.StripeCustomerId is not null)
        {
            var info = await stripe.GetInvoiceAsync(id, ct);
            if (info is not null && info.CustomerId == account.StripeCustomerId)
            {
                row = await new MoneyMirror(db, clock).UpsertInvoiceAsync(account.Id, info, null, ct);
                await db.SaveChangesAsync(ct);
            }
        }
        if (row is null || row.AccountId != account.Id)
            return (null, MoneyOutcome.Refused(404, "That invoice isn't one of this practice's Stripe invoices. Try Refresh from Stripe."));
        return (row, null);
    }

    /// <summary>What can still be refunded on a paid invoice, leaving out <paramref name="exceptRequest"/>.</summary>
    public async Task<long> RefundableAsync(BillingInvoice invoice, long? exceptRequest, CancellationToken ct)
    {
        var refunded = await RefundedAsync(invoice, ct);
        var credited = await db.BillingCreditNotes.Where(n => n.BillingInvoiceId == invoice.Id && n.Status != "void" &&
                                                              n.Mode == CreditNoteModes.Credit).SumAsync(n => n.AmountCents, ct);
        var waiting = await WaitingAsync(invoice, exceptRequest, [MoneyRequestKinds.Refund, MoneyRequestKinds.CreditNote], ct);
        return Math.Max(0, invoice.AmountPaidCents - refunded - credited - waiting);
    }

    private async Task<long> RefundedAsync(BillingInvoice invoice, CancellationToken ct)
    {
        var chargeId = invoice.ChargeId;
        var pi = invoice.PaymentIntentId;
        return await db.BillingRefunds
            .Where(r => (r.BillingInvoiceId == invoice.Id || (chargeId != null && r.ChargeId == chargeId) ||
                         (pi != null && r.PaymentIntentId == pi)) && r.Status != "failed" && r.Status != "canceled")
            .SumAsync(r => r.AmountCents, ct);
    }

    /// <summary>Requests on the invoice that are waiting or under way (they hold their amount until done or stopped).</summary>
    private Task<long> WaitingAsync(BillingInvoice invoice, long? exceptRequest, string[] kinds, CancellationToken ct) =>
        db.MoneyRequests.Where(r => r.StripeInvoiceId == invoice.StripeInvoiceId && kinds.Contains(r.Kind) &&
                                    (r.Status == MoneyRequestStatuses.PendingApproval || r.Status == MoneyRequestStatuses.Approved ||
                                     r.Status == MoneyRequestStatuses.Failed) &&
                                    (exceptRequest == null || r.Id != exceptRequest))
            .SumAsync(r => r.AmountCents, ct);

    /// <summary>What a credit note can still take off an open invoice.</summary>
    public async Task<long> ReducibleAsync(BillingInvoice invoice, long? exceptRequest, CancellationToken ct) =>
        Math.Max(0, invoice.AmountRemainingCents -
                    await WaitingAsync(invoice, exceptRequest, [MoneyRequestKinds.CreditNote], ct));

    private async Task<MoneyOutcome?> FillRefundAsync(MoneyRequest r, BillingAccount account, MoneyRequestInput input,
        CancellationToken ct)
    {
        var (invoice, error) = await InvoiceAsync(account, input.InvoiceId, ct);
        if (error is not null) return error;
        if (invoice!.AmountPaidCents <= 0 || (invoice.ChargeId is null && invoice.PaymentIntentId is null))
            return MoneyOutcome.Refused(409, "Nothing has been paid on that invoice, so there's nothing to refund.");
        if (input.AmountCents is not { } amount || amount < 1)
            return MoneyOutcome.Refused(400, "Enter the amount to refund, more than $0.");
        var refundable = await RefundableAsync(invoice, null, ct);
        if (amount > refundable)
            return MoneyOutcome.Refused(400, refundable == 0
                ? "This invoice has already been refunded in full (or a refund is waiting)."
                : $"You can refund up to {Money(refundable)} on this invoice.");
        r.AmountCents = amount;
        r.StripeInvoiceId = invoice.StripeInvoiceId;
        return null;
    }

    private async Task<MoneyOutcome?> FillCreditNoteAsync(MoneyRequest r, BillingAccount account, MoneyRequestInput input,
        CancellationToken ct)
    {
        var (invoice, error) = await InvoiceAsync(account, input.InvoiceId, ct);
        if (error is not null) return error;
        if (invoice!.Status is not ("open" or "paid"))
            return MoneyOutcome.Refused(409, "A credit note can only go on an open or paid invoice.");
        var mode = (input.Mode ?? (invoice.Status == "open" ? CreditNoteModes.Reduce : CreditNoteModes.Credit)).Trim().ToLowerInvariant();
        if (!CreditNoteModes.All.Contains(mode)) return MoneyOutcome.Refused(400, "Choose reduce, credit or refund.");
        if (invoice.Status == "open" && mode != CreditNoteModes.Reduce)
            return MoneyOutcome.Refused(400, "This invoice isn't paid yet, so the credit note lowers what they owe.");
        if (invoice.Status == "paid" && mode == CreditNoteModes.Reduce)
            return MoneyOutcome.Refused(400, "This invoice is paid. Choose credit for their next invoice, or refund.");
        if (input.AmountCents is not { } amount || amount < 1)
            return MoneyOutcome.Refused(400, "Enter the credit note amount, more than $0.");
        var limit = mode == CreditNoteModes.Reduce ? await ReducibleAsync(invoice, null, ct) : await RefundableAsync(invoice, null, ct);
        if (amount > limit)
            return MoneyOutcome.Refused(400, limit == 0
                ? "There's nothing left on this invoice to credit."
                : $"You can credit up to {Money(limit)} on this invoice.");
        r.AmountCents = amount;
        r.StripeInvoiceId = invoice.StripeInvoiceId;
        r.CreditNoteMode = mode;
        return null;
    }

    private static MoneyOutcome? FillOneOff(MoneyRequest r, MoneyRequestInput input)
    {
        if (input.AmountCents is not { } exGst || exGst < 1 || exGst > BillingStaffEndpoints.MaxPriceCents)
            return MoneyOutcome.Refused(400, "Enter the amount before GST, from $0.01 to $100,000.");
        var description = (input.Description ?? "").Trim();
        if (description.Length == 0) return MoneyOutcome.Refused(400, "Say what the charge is for. It's shown on the invoice.");
        if (description.Length > MaxDescription)
            return MoneyOutcome.Refused(400, $"Keep the invoice line to {MaxDescription} characters.");
        r.AmountExGstCents = exGst;
        r.AmountCents = BillingMath.IncGst(exGst);
        r.Description = description;
        r.ChargeNow = input.ChargeNow ?? true;
        return null;
    }

    private static MoneyOutcome? FillCreditAdjustment(MoneyRequest r, MoneyRequestInput input, MoneySettings settings)
    {
        var type = (input.CreditType ?? "").Trim().ToLowerInvariant();
        if (type is not ("ai" or "sms")) return MoneyOutcome.Refused(400, "Choose AI credits or SMS credits.");
        if (input.Credits is not { } credits || credits == 0 || Math.Abs(credits) > MaxCredits)
            return MoneyOutcome.Refused(400, $"Enter the credits to add, or a minus number to take away (up to {MaxCredits:N0}).");
        r.CreditType = type;
        r.Credits = credits;
        r.AmountCents = Math.Abs(credits) * settings.CreditCents(type);
        return null;
    }

    private async Task<MoneyOutcome?> FillDiscountAsync(MoneyRequest r, BillingAccount account, MoneyRequestInput input,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (input.PercentOff is not { } percent || percent <= 0 || percent > 100)
            return MoneyOutcome.Refused(400, "The percentage off must be more than 0 and at most 100.");
        if (decimal.Round(percent, 2) != percent)
            return MoneyOutcome.Refused(400, "Use at most two decimal places for the percentage.");
        if (input.Months is not (>= 1 and <= 36) || input.Months is not { } months)
            return MoneyOutcome.Refused(400, "Choose how many months, from 1 to 36.");
        if (percent > PricingEndpoints.BillingDiscountLimit && !PricingEndpoints.IsOwner(user))
            return MoneyOutcome.Refused(403,
                $"Discounts over {PricingEndpoints.BillingDiscountLimit:0}% need a Platform Owner. Ask one to give this discount.");
        r.PercentOff = percent;
        r.Months = months;
        r.AmountCents = await DiscountValueAsync(account, percent, months, ct);
        return null;
    }

    /// <summary>
    /// What a discount is worth including GST: the percentage of the plan's price for each invoice in the months (one a
    /// month, or one a year for annual plans). 0 when the practice has no plan yet.
    /// </summary>
    public async Task<long> DiscountValueAsync(BillingAccount account, decimal percent, int months, CancellationToken ct)
    {
        var plan = account.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == account.PlanCode, ct);
        if (plan is null) return 0;
        var invoices = account.Interval == BillingIntervals.Year ? (months + 11) / 12 : months;
        var exGst = BillingMath.RoundCents(plan.PriceFor(account.Interval) * percent / 100m * invoices);
        return BillingMath.IncGst(exGst);
    }

    // ---------- Deciding ----------

    public async Task<MoneyOutcome> ApproveAsync(long id, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = await db.MoneyRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return MoneyOutcome.Refused(404, "That request wasn't found.");
        if (r.RequestedById == StaffId(user)) return MoneyOutcome.Refused(403, SelfApprovalMessage);
        if (r.Status != MoneyRequestStatuses.PendingApproval)
            return MoneyOutcome.Refused(409, $"This request is already {MoneyRequestStatuses.Label(r.Status).ToLowerInvariant()}.");
        if (NotConnected(r.Kind) is { } down) return down;

        // Only one person can move it from waiting to approved, however many press Approve at once.
        var now = Now;
        var (staffId, name, email) = (Cut(StaffId(user), 64), StaffName(user), StaffEmail(user));
        var moved = await db.MoneyRequests.Where(x => x.Id == id && x.Status == MoneyRequestStatuses.PendingApproval)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, MoneyRequestStatuses.Approved)
                .SetProperty(x => x.DecidedById, staffId)
                .SetProperty(x => x.DecidedByName, name)
                .SetProperty(x => x.DecidedByEmail, email)
                .SetProperty(x => x.DecidedUtc, now)
                .SetProperty(x => x.UpdatedUtc, now), ct);
        if (moved == 0) return MoneyOutcome.Refused(409, "Someone else has already dealt with this request.");

        var request = await db.MoneyRequests.FirstAsync(x => x.Id == id, ct);
        var account = await db.BillingAccounts.FirstAsync(a => a.Id == request.AccountId, ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Approve, Target(account), AuditStatus.Success,
            $"Approved request {id} from {request.RequestedByName}: {Describe(request)}.");
        await ExecuteAsync(request, account, user, ct);
        return new MoneyOutcome(request, request.Status == MoneyRequestStatuses.Done ? "Approved. " + request.Outcome : request.Outcome ?? "",
            request.Status == MoneyRequestStatuses.Done ? 200 : 502);
    }

    public async Task<MoneyOutcome> RejectAsync(long id, string? reasonIn, ClaimsPrincipal user, CancellationToken ct)
    {
        var reason = (reasonIn ?? "").Trim();
        if (reason.Length == 0) return MoneyOutcome.Refused(400, "Say why you're rejecting it. The person who asked will see this.");
        if (reason.Length > MaxReason) return MoneyOutcome.Refused(400, $"Keep the reason to {MaxReason} characters.");
        var r = await db.MoneyRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return MoneyOutcome.Refused(404, "That request wasn't found.");
        if (r.RequestedById == StaffId(user)) return MoneyOutcome.Refused(403, "You asked for this. Cancel it instead.");
        if (r.Status != MoneyRequestStatuses.PendingApproval)
            return MoneyOutcome.Refused(409, $"This request is already {MoneyRequestStatuses.Label(r.Status).ToLowerInvariant()}.");

        var now = Now;
        var (staffId, name, email) = (Cut(StaffId(user), 64), StaffName(user), StaffEmail(user));
        var outcome = "Rejected: " + Cut(reason, 480);
        var moved = await db.MoneyRequests.Where(x => x.Id == id && x.Status == MoneyRequestStatuses.PendingApproval)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, MoneyRequestStatuses.Rejected)
                .SetProperty(x => x.DecidedById, staffId)
                .SetProperty(x => x.DecidedByName, name)
                .SetProperty(x => x.DecidedByEmail, email)
                .SetProperty(x => x.DecidedUtc, now)
                .SetProperty(x => x.RejectReason, reason)
                .SetProperty(x => x.Outcome, outcome)
                .SetProperty(x => x.UpdatedUtc, now), ct);
        if (moved == 0) return MoneyOutcome.Refused(409, "Someone else has already dealt with this request.");
        await db.Entry(r).ReloadAsync(ct);
        var account = await db.BillingAccounts.AsNoTracking().FirstAsync(a => a.Id == r.AccountId, ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Reject, Target(account), AuditStatus.Success,
            $"Rejected request {id} from {r.RequestedByName}: {Describe(r)}. Why: {reason}");
        if (r.Kind == MoneyRequestKinds.ReferralReward)
            await db.Set<Referrals.ReferralReward>()
                .Where(x => x.MoneyRequestId == id && x.Status == Referrals.ReferralRewardStatuses.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, Referrals.ReferralRewardStatuses.Rejected)
                    .SetProperty(x => x.UpdatedUtc, now), ct);
        return new MoneyOutcome(r, "Rejected. Nothing was changed.");
    }

    public async Task<MoneyOutcome> CancelAsync(long id, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = await db.MoneyRequests.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return MoneyOutcome.Refused(404, "That request wasn't found.");
        if (r.RequestedById != StaffId(user)) return MoneyOutcome.Refused(403, "Only the person who asked can cancel a request.");
        if (r.Status is not (MoneyRequestStatuses.PendingApproval or MoneyRequestStatuses.Failed))
            return MoneyOutcome.Refused(409, $"This request is already {MoneyRequestStatuses.Label(r.Status).ToLowerInvariant()}.");
        var was = r.Status;
        var outcome = was == MoneyRequestStatuses.Failed ? "Cancelled after it didn't go through." : "Cancelled before anyone approved it.";
        var now = Now;
        var moved = await db.MoneyRequests.Where(x => x.Id == id && x.Status == was)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, MoneyRequestStatuses.Cancelled)
                .SetProperty(x => x.Outcome, outcome)
                .SetProperty(x => x.UpdatedUtc, now), ct);
        if (moved == 0) return MoneyOutcome.Refused(409, "Someone else has already dealt with this request.");
        await db.Entry(r).ReloadAsync(ct);
        var account = await db.BillingAccounts.AsNoTracking().FirstAsync(a => a.Id == r.AccountId, ct);
        await audit.WriteStaffAsync(user, MoneyAuditActions.Cancel, Target(account), AuditStatus.Success,
            $"Cancelled request {id}: {Describe(r)}.");
        return new MoneyOutcome(r, "Cancelled. Nothing was changed.");
    }

    /// <summary>Tries a failed request again (or one cut off part way). The same Stripe and Kavanii keys are used.</summary>
    public async Task<MoneyOutcome> RetryAsync(long id, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = await db.MoneyRequests.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return MoneyOutcome.Refused(404, "That request wasn't found.");
        var staleBefore = Now - StaleAfter;
        var stale = r.Status == MoneyRequestStatuses.Approved && (r.LastAttemptUtc ?? r.DecidedUtc ?? r.RequestedUtc) < staleBefore;
        if (r.Status != MoneyRequestStatuses.Failed && !stale)
            return MoneyOutcome.Refused(409, r.Status == MoneyRequestStatuses.Approved
                ? "This request is still being sent. Try again in a few minutes if it doesn't finish."
                : $"Only a request that didn't go through can be tried again. This one is {MoneyRequestStatuses.Label(r.Status).ToLowerInvariant()}.");
        // A request that needed approval can only be retried by someone who could approve it, and not by the person who asked.
        if (r.NeedsApproval)
        {
            if (!Perms.Can(user, Perms.MoneyApprove)) return MoneyOutcome.Refused(403, "Only someone who can approve money requests can try this again.");
            if (r.RequestedById == StaffId(user)) return MoneyOutcome.Refused(403, SelfApprovalMessage);
        }
        else if (!Perms.Can(user, Perms.MoneyEdit, Perms.MoneyApprove))
            return MoneyOutcome.Refused(403, "You can't try money requests again.");
        if (NotConnected(r.Kind) is { } down) return down;

        var now = Now;
        var moved = await db.MoneyRequests
            .Where(x => x.Id == id && (x.Status == MoneyRequestStatuses.Failed ||
                                       (x.Status == MoneyRequestStatuses.Approved && x.UpdatedUtc == r.UpdatedUtc)))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, MoneyRequestStatuses.Approved).SetProperty(x => x.UpdatedUtc, now), ct);
        if (moved == 0) return MoneyOutcome.Refused(409, "Someone else is already trying this request again.");

        var request = await db.MoneyRequests.FirstAsync(x => x.Id == id, ct);
        var account = await db.BillingAccounts.FirstAsync(a => a.Id == request.AccountId, ct);
        await ExecuteAsync(request, account, user, ct);
        return new MoneyOutcome(request, request.Outcome ?? "", request.Status == MoneyRequestStatuses.Done ? 200 : 502);
    }

    // ---------- Doing ----------

    /// <summary>Runs an approved request against Stripe or Kavanii. Records the outcome, saves and audits.</summary>
    private async Task ExecuteAsync(MoneyRequest r, BillingAccount account, ClaimsPrincipal user, CancellationToken ct)
    {
        r.Attempts++;
        r.LastAttemptUtc = Now;
        r.UpdatedUtc = Now;
        await db.SaveChangesAsync(ct);

        string outcome;
        var ok = true;
        try
        {
            outcome = r.Kind switch
            {
                MoneyRequestKinds.Refund => await RefundAsync(r, account, ct),
                MoneyRequestKinds.CreditNote => await CreditNoteAsync(r, account, ct),
                MoneyRequestKinds.OneOffCharge => await OneOffAsync(r, account, ct),
                MoneyRequestKinds.CreditAdjustment => await AdjustCreditsAsync(r, account, ct),
                MoneyRequestKinds.Discount => await DiscountAsync(r, account, user, ct),
                MoneyRequestKinds.ReferralReward => await ReferralRewardAsync(r, account, ct),
                _ => throw new MoneyCheckException("This kind of request can't be run."),
            };
        }
        catch (MoneyCheckException e)
        {
            outcome = e.Message;
            ok = false;
        }
        catch (StripeGatewayException e)
        {
            outcome = "Stripe didn't take it: " + e.Message;
            ok = false;
        }
        catch (KavaniiServiceException e) when (e.ErrorCode == "insufficient_balance")
        {
            var balance = e.Balance is { } b ? $"{b:N0}" : "fewer";
            outcome = $"Kavanii says they only have {balance} {CreditLabel(r.CreditType)} credits, so {Math.Abs(r.Credits ?? 0):N0} can't be taken away.";
            ok = false;
        }
        catch (KavaniiServiceException e)
        {
            outcome = e.Message;
            ok = false;
        }

        r.Status = ok ? MoneyRequestStatuses.Done : MoneyRequestStatuses.Failed;
        r.Outcome = Cut(outcome, 500);
        r.DoneUtc = ok ? Now : null;
        r.UpdatedUtc = Now;
        await db.SaveChangesAsync(ct);
        if (!ok) logger.LogWarning("Money request {Id} ({Kind}) didn't go through: {Outcome}", r.Id, r.Kind, outcome);
        await AuditAsync(user, MoneyAuditActions.Execute, Target(account), ok ? AuditStatus.Success : AuditStatus.Failure,
            $"Request {r.Id} ({Describe(r)}): {outcome}");
    }

    private Dictionary<string, string> Metadata(MoneyRequest r, BillingAccount a) => new()
    {
        [StripeGateway.PracticeIdKey] = a.PracticeId.ToString(),
        [StripeGateway.MoneyRequestKey] = r.Id.ToString(),
    };

    private static string Key(MoneyRequest r, string step) => $"money-{r.Id}-{step}";

    private async Task<BillingInvoice> InvoiceForAsync(MoneyRequest r, CancellationToken ct) =>
        await db.BillingInvoices.FirstOrDefaultAsync(i => i.StripeInvoiceId == r.StripeInvoiceId && i.AccountId == r.AccountId, ct)
        ?? throw new MoneyCheckException("The invoice is no longer in the Back Office's copy. Use Refresh from Stripe, then try again.");

    private async Task<string> RefundAsync(MoneyRequest r, BillingAccount a, CancellationToken ct)
    {
        var invoice = await InvoiceForAsync(r, ct);
        // Check again: something may have been refunded since it was asked for.
        var refundable = await RefundableAsync(invoice, r.Id, ct);
        if (r.Reference is null && r.AmountCents > refundable)
            throw new MoneyCheckException($"Only {Money(refundable)} can still be refunded on this invoice, so this refund wasn't sent.");

        var refund = await stripe.CreateRefundAsync(new StripeRefundRequest(invoice.PaymentIntentId, invoice.ChargeId,
            r.AmountCents, r.Reason, Metadata(r, a), Key(r, "refund")), ct);
        await new MoneyMirror(db, clock).UpsertRefundAsync(a.Id, refund with { ChargeId = refund.ChargeId ?? invoice.ChargeId },
            invoice.Id, r.Id, ct);
        r.Reference = refund.Id;
        return refund.Status == "failed"
            ? throw new MoneyCheckException("Stripe says the refund failed.")
            : $"Refund sent: {Money(r.AmountCents)} back to how they paid for invoice {invoice.Number ?? invoice.StripeInvoiceId}.";
    }

    private async Task<string> CreditNoteAsync(MoneyRequest r, BillingAccount a, CancellationToken ct)
    {
        var invoice = await InvoiceForAsync(r, ct);
        var mode = r.CreditNoteMode ?? CreditNoteModes.Reduce;
        var limit = mode == CreditNoteModes.Reduce ? await ReducibleAsync(invoice, r.Id, ct) : await RefundableAsync(invoice, r.Id, ct);
        if (r.Reference is null && r.AmountCents > limit)
            throw new MoneyCheckException($"Only {Money(limit)} can still be credited on this invoice, so the credit note wasn't made.");

        var note = await stripe.CreateCreditNoteAsync(new StripeCreditNoteRequest(invoice.StripeInvoiceId, r.AmountCents, mode,
            r.Reason, Metadata(r, a), Key(r, "credit-note")), ct);
        var mirror = new MoneyMirror(db, clock);
        await mirror.UpsertCreditNoteAsync(a.Id, note with { Mode = mode }, r.Id, ct);
        if (mode == CreditNoteModes.Refund && note.RefundId is not null)
            await mirror.UpsertRefundAsync(a.Id, new StripeRefundInfo(note.RefundId, invoice.ChargeId, invoice.PaymentIntentId,
                r.AmountCents, "succeeded", "requested_by_customer", Now, r.Id.ToString()), invoice.Id, r.Id, ct);
        if (mode == CreditNoteModes.Reduce)
        {
            // Stripe lowers what's owed straight away; the invoice webhook will confirm it.
            invoice.AmountRemainingCents = Math.Max(0, invoice.AmountRemainingCents - r.AmountCents);
            invoice.UpdatedUtc = Now;
        }
        r.Reference = note.Id;
        var number = note.Number ?? note.Id;
        return mode switch
        {
            CreditNoteModes.Reduce => $"Credit note {number} made: {Money(r.AmountCents)} off what they owe on invoice {invoice.Number ?? invoice.StripeInvoiceId}.",
            CreditNoteModes.Refund => $"Credit note {number} made: {Money(r.AmountCents)} back to how they paid.",
            _ => $"Credit note {number} made: {Money(r.AmountCents)} credit, taken off their next invoice.",
        };
    }

    private async Task<string> OneOffAsync(MoneyRequest r, BillingAccount a, CancellationToken ct)
    {
        if (a.StripeCustomerId is null)
        {
            // One Stripe customer per practice, made by the Back Office (decision D9).
            a.StripeCustomerId = await stripe.CreateCustomerAsync(a.PracticeId, a.PracticeName, ct);
            a.UpdatedUtc = Now;
            await db.SaveChangesAsync(ct);
        }
        var chargeNow = r.ChargeNow ?? true;
        var result = await stripe.CreateOneOffChargeAsync(new StripeOneOffChargeRequest(a.StripeCustomerId,
            r.AmountExGstCents ?? 0, r.Description ?? "Kavanii charge", await billing.GstTaxRateIdAsync(ct), chargeNow,
            SendInvoiceDays, Metadata(r, a), Key(r, "charge")), ct);
        var invoice = result.Invoice with { Kind = InvoiceKinds.OneOff };
        await new MoneyMirror(db, clock).UpsertInvoiceAsync(a.Id, invoice, null, ct);
        r.Reference = invoice.Id;
        var number = invoice.Number ?? invoice.Id;
        if (result.PaymentError is not null)
            return $"Invoice {number} for {Money(invoice.TotalIncGst)} made, but the payment was refused: {result.PaymentError} " +
                   "It shows as unpaid, and Stripe will try again.";
        return chargeNow
            ? $"Charged {Money(invoice.TotalIncGst)} (inc GST) on invoice {number}."
            : $"Invoice {number} for {Money(invoice.TotalIncGst)} (inc GST) emailed to pay within {SendInvoiceDays} days.";
    }

    private async Task<string> AdjustCreditsAsync(MoneyRequest r, BillingAccount a, CancellationToken ct)
    {
        var reference = "bo-adj-" + r.Id;
        var result = await kavanii.AdjustCreditsAsync(a.PracticeId, new KavaniiCreditAdjustRequest(r.CreditType!, r.Credits!.Value,
            r.Reason, reference, r.RequestedByEmail ?? r.RequestedById,
            r.NeedsApproval ? r.DecidedByEmail ?? r.DecidedById : null), ct);
        r.Reference = reference;
        var credits = Math.Abs(r.Credits.Value);
        var type = CreditLabel(r.CreditType);
        if (result.Duplicate) return $"Already done earlier. Their {type} credit balance is {result.Balance:N0}.";
        return r.Credits > 0
            ? $"Added {credits:N0} {type} credits. Their balance is now {result.Balance:N0}."
            : $"Took away {credits:N0} {type} credits. Their balance is now {result.Balance:N0}.";
    }

    private async Task<string> DiscountAsync(MoneyRequest r, BillingAccount a, ClaimsPrincipal user, CancellationToken ct)
    {
        var percent = r.PercentOff!.Value;
        var months = r.Months!.Value;
        var couponId = await stripe.CreateDiscountCouponAsync(
            new StripeCouponRequest($"Discount {a.PracticeName}", null, percent, months), Key(r, "coupon"), ct);
        var appliedNow = a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled;
        if (appliedNow) await stripe.ApplyDiscountCouponAsync(a.StripeSubscriptionId!, couponId, Key(r, "apply"), ct);

        if (!await db.Set<CustomerDiscount>().AnyAsync(d => d.StripeCouponId == couponId, ct))
        {
            db.Set<CustomerDiscount>().Add(new CustomerDiscount
            {
                BillingAccountId = a.Id,
                PercentOff = percent,
                Months = months,
                Reason = r.Reason,
                StripeCouponId = couponId,
                AppliedToSubscription = appliedNow,
                CreatedBy = r.RequestedByName,
                CreatedUtc = Now,
            });
        }
        a.UpdatedUtc = Now;
        r.Reference = couponId;
        await db.SaveChangesAsync(ct);

        var describe = $"{percent:0.##}% off for {months} month{(months == 1 ? "" : "s")} (before GST)";
        var where = appliedNow ? "Applied to the Stripe subscription." : "Will apply when they subscribe.";
        await audit.WriteStaffAsync(user, PricingAuditActions.Discount, Target(a), AuditStatus.Success,
            $"Discount: {describe}. {where} Reason: {r.Reason}" + (r.NeedsApproval ? $" Asked for by {r.RequestedByName}." : ""));
        return $"Discount given: {describe}. {where}";
    }

    // ---------- Words ----------

    public static string CreditLabel(string? type) => type == "sms" ? "SMS" : "AI";

    /// <summary>One line saying what the request does, for lists and the audit log.</summary>
    public static string Describe(MoneyRequest r) => r.Kind switch
    {
        MoneyRequestKinds.Refund => $"refund {Money(r.AmountCents)} on invoice {r.StripeInvoiceId}",
        MoneyRequestKinds.CreditNote => $"credit note {Money(r.AmountCents)} on invoice {r.StripeInvoiceId} ({r.CreditNoteMode switch
        {
            CreditNoteModes.Refund => "refund it",
            CreditNoteModes.Credit => "credit for next invoice",
            _ => "lower what they owe",
        }})",
        MoneyRequestKinds.OneOffCharge => $"one-off charge {Money(r.AmountExGstCents ?? 0)} + GST = {Money(r.AmountCents)}, " +
                                         $"\"{r.Description}\", {(r.ChargeNow == false ? "emailed as an invoice" : "charged now")}",
        MoneyRequestKinds.CreditAdjustment => (r.Credits > 0 ? "add " : "take away ") +
                                              $"{Math.Abs(r.Credits ?? 0):N0} {CreditLabel(r.CreditType)} credits (worth {Money(r.AmountCents)})",
        MoneyRequestKinds.Discount => $"discount {r.PercentOff:0.##}% for {r.Months} months (worth about {Money(r.AmountCents)})",
        MoneyRequestKinds.ReferralReward => $"{(r.Description ?? "referral reward").ToLowerInvariant()}: {Money(r.AmountExGstCents ?? 0)} off once, before GST (worth {Money(r.AmountCents)} inc GST)",
        _ => r.Kind,
    };

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>A money request that can't go ahead, with a plain reason.</summary>
public sealed class MoneyCheckException(string message) : Exception(message);

public static class MoneyAuditActions
{
    public const string Request = "billing.money-request";
    public const string Approve = "billing.money-approve";
    public const string Reject = "billing.money-reject";
    public const string Cancel = "billing.money-cancel";
    public const string Execute = "billing.money-execute";
    public const string Settings = "billing.money-settings";
    public const string Refresh = "billing.stripe-refresh";
    public const string Reminder = "billing.reminder";
    public const string NewCard = "billing.new-card";
    public const string Export = "billing.export";
}
