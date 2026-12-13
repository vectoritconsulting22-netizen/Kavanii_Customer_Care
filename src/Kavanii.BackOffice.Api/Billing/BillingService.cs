using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Billing;

public abstract record CheckoutOutcome
{
    public sealed record Url(string CheckoutUrl) : CheckoutOutcome;

    public sealed record Changed : CheckoutOutcome;

    public sealed record PlanNotSynced : CheckoutOutcome;

    /// <summary>A promotion code was given, but a discount is already waiting for this practice's first Checkout.</summary>
    public sealed record DiscountClash : CheckoutOutcome;
}

public sealed record WebhookOutcome(bool Duplicate, string Outcome, bool PushQueued);

/// <summary>
/// Billing rules shared by the service API (Kavanii), the staff screens and the Stripe webhook. Callers check
/// <see cref="IStripeGateway.IsConfigured"/> before anything that calls Stripe.
/// </summary>
public sealed class BillingService(
    BackOfficeDbContext db,
    IStripeGateway stripe,
    IOptionsMonitor<StripeOptions> stripeOptions,
    IConfiguration configuration,
    TimeProvider clock,
    ILogger<BillingService> logger)
{
    public const string ReturnUrlsKey = "Kavanii:ReturnUrls";

    /// <summary>Stripe Checkout needs a trial end at least 48 hours away; nearer than that, charge straight away.</summary>
    public static readonly TimeSpan MinimumCheckoutTrial = TimeSpan.FromHours(49);

    public static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public IStripeGateway Stripe => stripe;

    public TimeProvider Clock => clock;

    // ---------- Return URLs and settings ----------

    public IReadOnlyList<string> ReturnUrls =>
        (configuration[ReturnUrlsKey] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>
    /// The URL must start with one of <c>Kavanii:ReturnUrls</c>. A prefix without a trailing slash only matches at a
    /// path boundary, so https://app.kavanii.com.au doesn't let https://app.kavanii.com.au.example.com through.
    /// </summary>
    public bool IsAllowedReturnUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp))
            return false;

        foreach (var prefix in ReturnUrls)
        {
            if (!url.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (url.Length == prefix.Length || prefix.EndsWith('/')) return true;
            if (url[prefix.Length] is '/' or '?' or '#') return true;
        }
        return false;
    }

    public async Task<string?> GstTaxRateIdAsync(CancellationToken ct)
    {
        var configured = stripeOptions.CurrentValue.GstTaxRateId;
        if (!string.IsNullOrWhiteSpace(configured)) return configured.Trim();
        return (await db.BillingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == BillingSetting.GstTaxRateId, ct))
            ?.Value;
    }

    // ---------- Push to Kavanii ----------

    /// <summary>
    /// The contract 5.1 / 7.2 body. graceEndsAt only in grace_period; the Stripe customer id is mastered here (D9) so
    /// Kavanii's credit purchases use the same customer. paymentSetUp: a Stripe subscription exists (for a trial, the first
    /// payment is due when the trial ends), so Kavanii keeps the practice open past the trial's end. places 0 = a plan with no
    /// practitioner limit (Kavanii's MaxLicenseCount 0); it used to be sent as 1, which Kavanii read as a one-practitioner limit.
    /// </summary>
    public static KavaniiSubscriptionUpdate PayloadFor(BillingAccount a) => new(
        a.Status, a.PlanCode, a.Interval, Math.Max(0, a.Places), a.TrialEndsUtc, a.CurrentPeriodEndUtc,
        a.CancelAtPeriodEnd, a.Status == BillingStatuses.GracePeriod ? a.GraceEndsUtc : null, a.StripeCustomerId,
        a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled);

    /// <summary>
    /// Queues the account's current status for Kavanii (not saved; the caller saves). An undelivered row for the same
    /// practice is replaced, so Kavanii always gets the latest state once rather than every step.
    /// </summary>
    public async Task EnqueuePushAsync(BillingAccount account, CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(PayloadFor(account), PayloadJson);
        var pending = db.KavaniiOutbox.Local.FirstOrDefault(o => o.PracticeId == account.PracticeId && o.SentUtc == null)
                      ?? await db.KavaniiOutbox.FirstOrDefaultAsync(
                          o => o.PracticeId == account.PracticeId && o.SentUtc == null, ct);
        if (pending is not null)
        {
            pending.PayloadJson = payload;
            pending.NextAttemptUtc = Now;
            return;
        }

        db.KavaniiOutbox.Add(new KavaniiOutbox
        {
            PracticeId = account.PracticeId,
            PayloadJson = payload,
            NextAttemptUtc = Now,
            CreatedUtc = Now,
        });
    }

    // ---------- Checkout ----------

    /// <summary>
    /// With no live Stripe subscription: makes the customer if needed and returns a Checkout page. With one: moves it
    /// to the new price pro rata. Saves the account.
    /// </summary>
    /// <summary>
    /// A new subscription through Stripe Checkout, or a change to the existing one. <paramref name="promotion"/> is a code
    /// already checked by <see cref="Pricing.PromotionCodes.CheckAsync"/>: Stripe applies it, and its use is recorded once
    /// Checkout completes (or straight away for a plan change).
    /// </summary>
    public async Task<CheckoutOutcome> CheckoutAsync(BillingAccount account, Plan plan, string interval,
        string returnUrl, CancellationToken ct, Pricing.Promotion? promotion = null)
    {
        var priceId = plan.StripePriceIdFor(interval);
        if (string.IsNullOrEmpty(priceId)) return new CheckoutOutcome.PlanNotSynced();
        var taxRateId = await GstTaxRateIdAsync(ct);

        if (account.StripeSubscriptionId is not null && account.Status != BillingStatuses.Cancelled)
        {
            db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Kavanii, null, "Plan changed from Kavanii's Subscription page.");
            var updated = await stripe.ChangeSubscriptionPriceAsync(account.StripeSubscriptionId, priceId, taxRateId, ct,
                promotion?.StripePromotionCodeId);
            if (promotion is not null)
                await Pricing.PromotionCodes.RecordAsync(db, promotion.Id, account.Id, Pricing.PromotionRedemptionSources.PlanChange, Now, ct);
            var before = PayloadFor(account);
            await ApplySubscriptionAsync(account, updated with { PlanCode = updated.PlanCode ?? plan.Code,
                Interval = updated.Interval ?? interval }, ct);
            if (PayloadFor(account) != before) await EnqueuePushAsync(account, ct);
            await db.SaveChangesAsync(ct);
            return new CheckoutOutcome.Changed();
        }

        if (account.StripeCustomerId is null)
        {
            account.StripeCustomerId = await stripe.CreateCustomerAsync(account.PracticeId, account.PracticeName, ct);
            account.UpdatedUtc = Now;
            await db.SaveChangesAsync(ct);
        }

        DateTime? trialEnd = BillingStatuses.IsTrial(account.Status) && account.TrialEndsUtc is { } ends &&
                             ends - Now >= MinimumCheckoutTrial
            ? ends
            // Moved from Zoho: Zoho has already been paid to the end of this period, so Stripe's first charge waits for it.
            : account.MovedFromZohoUtc is not null && account.CurrentPeriodEndUtc is { } paidTo && paidTo - Now >= MinimumCheckoutTrial
                ? paidTo
                : null;
        var coupon = account.LegacyCouponId is not null && account.LegacyPriceUntilUtc > Now
            ? account.LegacyCouponId
            // A one-off discount given before the practice subscribed goes on its first Checkout.
            : await global::Kavanii.BackOffice.Api.Pricing.PricingEndpoints.PendingDiscountCouponAsync(db, account.Id, ct)
              // A practice that joined with a referral code gets its welcome discount on the first checkout.
              ?? await Referrals.ReferralRewards.WelcomeCouponAsync(db, account, ct);
        // Stripe Checkout takes one discount: a code can't be added to one that's already waiting.
        if (coupon is not null && promotion is not null) return new CheckoutOutcome.DiscountClash();

        var url = await stripe.CreateCheckoutSessionAsync(new CheckoutSessionRequest(account.PracticeId,
            account.StripeCustomerId, priceId, taxRateId, returnUrl, returnUrl, trialEnd, coupon,
            promotion?.StripePromotionCodeId, promotion?.Id), ct);
        await Referrals.ReferralRewards.MarkCheckoutAsync(db, account.Id, coupon, Now, ct);
        await db.SaveChangesAsync(ct);
        return new CheckoutOutcome.Url(url);
    }

    // ---------- Stripe subscription -> account ----------

    /// <summary>Copies a Stripe subscription onto the account. Unknown or incomplete statuses leave the status alone.</summary>
    public async Task ApplySubscriptionAsync(BillingAccount account, StripeSubscriptionInfo s, CancellationToken ct)
    {
        // A first payment that hasn't gone through yet (the bank is asking the person to approve it), or never did: nothing
        // changes until Stripe says the subscription is live (decision 2026-12-08: entitlements only once Stripe confirms).
        if (s.Status is "incomplete" or "incomplete_expired") return;
        account.StripeSubscriptionId = s.Id;
        if (!string.IsNullOrEmpty(s.CustomerId)) account.StripeCustomerId ??= s.CustomerId;
        if (!string.IsNullOrEmpty(s.PriceId)) account.StripePriceId = s.PriceId;

        var status = BillingStatuses.FromStripe(s.Status, account.Status, s.CancelAtPeriodEnd);
        if (status is not null)
            SetStatus(account, status, $"Stripe says the subscription is {s.Status}{(s.CancelAtPeriodEnd ? ", ending at the period end" : "")}.",
                status == BillingStatuses.GracePeriod ? await GraceDaysAsync(ct) : null);

        var plans = await db.Plans.AsNoTracking().ToListAsync(ct);
        var plan = plans.FirstOrDefault(p => p.Code == s.PlanCode)
                   ?? plans.FirstOrDefault(p => s.PriceId is not null &&
                                                (p.StripeMonthlyPriceId == s.PriceId || p.StripeAnnualPriceId == s.PriceId));
        if (plan is not null)
        {
            account.PlanCode = plan.Code;
            account.Places = plan.Practitioners;
        }

        var interval = BillingIntervals.IsValid(s.Interval) ? s.Interval
            : plan is not null && s.PriceId == plan.StripeAnnualPriceId ? BillingIntervals.Year
            : plan is not null && s.PriceId == plan.StripeMonthlyPriceId ? BillingIntervals.Month
            : null;
        if (interval is not null) account.Interval = interval;

        // The scheduled change has happened (Stripe's schedule moved the price at renewal).
        if (account.ScheduledPlanCode is not null && account.PlanCode == account.ScheduledPlanCode
            && (account.ScheduledInterval is null || account.ScheduledInterval == account.Interval))
        {
            account.ScheduledPlanCode = null;
            account.ScheduledInterval = null;
            account.ScheduledChangeUtc = null;
            account.StripeScheduleId = null;
        }

        if (s.CurrentPeriodEnd is not null) account.CurrentPeriodEndUtc = s.CurrentPeriodEnd;
        if (s.TrialEnd is not null) account.TrialEndsUtc = s.TrialEnd;
        account.CancelAtPeriodEnd = s.CancelAtPeriodEnd;
        account.UpdatedUtc = Now;
    }

    /// <summary>
    /// Changes the status (not saved). Records when it changed and why (for the history), stamps the cancelled date, starts
    /// the grace period's end date on entering grace_period and clears it on leaving.
    /// </summary>
    public void SetStatus(BillingAccount account, string status, string? reason = null, int? graceDays = null)
    {
        if (account.Status == status) return;
        if (status == BillingStatuses.Cancelled) account.CancelledUtc = Now;
        if (status == BillingStatuses.GracePeriod)
            account.GraceEndsUtc ??= Now.AddDays(Math.Max(0, graceDays ?? Pricing.PricingPolicies.Defaults.GraceDays));
        else if (status != BillingStatuses.Suspended)
            account.GraceEndsUtc = null;
        account.Status = status;
        account.StatusChangedUtc = Now;
        if (reason is not null) account.ChangeReason = reason;
    }

    /// <summary>The policy's grace days (contract 7.3).</summary>
    public async Task<int> GraceDaysAsync(CancellationToken ct) => (await Pricing.PricingPolicies.ReadAsync(db, ct)).GraceDays;

    /// <summary>
    /// Keeps the status in step with "cancel at period end" after a staff change: a paying account set to cancel becomes
    /// cancellation_scheduled; withdrawing the cancellation makes it active again.
    /// </summary>
    public void MatchCancellation(BillingAccount account, string reason)
    {
        if (account.CancelAtPeriodEnd && account.Status is BillingStatuses.Active or BillingStatuses.Reactivated)
            SetStatus(account, BillingStatuses.CancellationScheduled, reason);
        else if (!account.CancelAtPeriodEnd && account.Status == BillingStatuses.CancellationScheduled)
            SetStatus(account, BillingStatuses.Active, reason);
    }

    // ---------- Webhook ----------

    public async Task<WebhookOutcome> ProcessWebhookAsync(StripeWebhookEvent e, CancellationToken ct)
    {
        var row = await db.StripeEvents.FirstOrDefaultAsync(x => x.EventId == e.Id, ct);
        if (row?.ProcessedUtc is not null) return new WebhookOutcome(true, row.Outcome ?? "Already handled.", false);

        if (row is null)
        {
            row = new StripeEvent { EventId = e.Id, Type = Cut(e.Type, 100), ReceivedUtc = Now };
            db.StripeEvents.Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Another delivery of the same event got there first.
                db.Entry(row).State = EntityState.Detached;
                return new WebhookOutcome(true, "Already being handled.", false);
            }
        }

        db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Stripe, null, Cut($"Stripe {e.Type} ({e.Id}).", 500));
        var (outcome, queued) = await HandleAsync(e, ct);
        row.ProcessedUtc = Now;
        row.Outcome = Cut(outcome, 500);
        await db.SaveChangesAsync(ct);
        return new WebhookOutcome(false, outcome, queued);
    }

    public static readonly string[] HandledEvents =
    [
        "checkout.session.completed",
        "customer.subscription.created",
        "customer.subscription.updated",
        "customer.subscription.deleted",
        "invoice.paid",
        "invoice.payment_failed",
        // Money operations (Phase 2): kept in the mirror tables only; they don't change the subscription status.
        "invoice.finalized",
        "invoice.voided",
        "invoice.marked_uncollectible",
        "charge.refunded",
        "credit_note.created",
        "charge.dispute.created",
        "charge.dispute.updated",
        "charge.dispute.closed",
    ];

    /// <summary>Events that only update the invoice, refund, credit note and dispute copies.</summary>
    public static readonly string[] MirrorOnlyEvents =
    [
        "invoice.finalized", "invoice.voided", "invoice.marked_uncollectible", "charge.refunded", "credit_note.created",
        "charge.dispute.created", "charge.dispute.updated", "charge.dispute.closed",
    ];

    private async Task<(string Outcome, bool Queued)> HandleAsync(StripeWebhookEvent e, CancellationToken ct)
    {
        if (!HandledEvents.Contains(e.Type)) return ($"Ignored: {e.Type} isn't an event the Back Office uses.", false);

        var mirror = new MoneyMirror(db, clock);
        if (e.Type.StartsWith("charge.dispute.", StringComparison.Ordinal))
        {
            if (e.Dispute is null) return ("Ignored: the event had no dispute in it.", false);
            var dispute = await mirror.UpsertDisputeAsync(e.Dispute, e.Created, ct);
            if (dispute is null) return ("Ignored: an older event for this dispute than the last one applied.", false);
            var owner = dispute.AccountId is { } accountId
                ? (await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, ct))?.PracticeName
                : null;
            return ($"Dispute {e.Dispute.Id}: {DisputeStatuses.Label(dispute.Status).ToLowerInvariant()}, " +
                    $"{MoneyMirror.Money(dispute.AmountCents)}" + (owner is null ? " (no practice matched yet)." : $", {owner}."), false);
        }

        var account = await FindAccountAsync(e, ct);
        if (account is null)
        {
            logger.LogWarning("Stripe event {EventId} ({Type}) didn't match any billing account.", e.Id, e.Type);
            return ("Ignored: no Back Office account matches this Stripe customer.", false);
        }

        // The mirror rows keep their own event order, separate from the account's.
        var mirrored = "";
        if (e.Invoice is { } invoiceInfo && (invoiceInfo.CustomerId == account.StripeCustomerId || account.StripeCustomerId is null))
        {
            var row = await mirror.UpsertInvoiceAsync(account.Id, invoiceInfo, e.Created, ct);
            mirrored = row is null
                ? " Invoice copy not changed (older event)."
                : $" Invoice {row.Number ?? row.StripeInvoiceId} ({InvoiceKinds.Label(row.Kind).ToLowerInvariant()}) is {row.Status}.";
        }
        if (e.Charge is { } charge) mirrored += " " + await mirror.ApplyChargeAsync(account.Id, charge, ct) + ".";
        if (e.CreditNote is { } note)
        {
            var row = await mirror.UpsertCreditNoteAsync(account.Id, note, null, ct);
            mirrored += $" Credit note {row.Number ?? row.StripeCreditNoteId} for {MoneyMirror.Money(row.AmountCents)}.";
        }

        if (MirrorOnlyEvents.Contains(e.Type))
        {
            account.StripeCustomerId ??= e.CustomerId;
            return ($"{account.PracticeName}:{(mirrored.Length > 0 ? mirrored : " nothing to record.")}", false);
        }

        // A credits or one-off invoice being paid (or failing) doesn't change the subscription.
        if (e.Invoice is { } other && MoneyMirror.KindOf(other) != InvoiceKinds.Subscription)
            return ($"{account.PracticeName}:{mirrored} The subscription status is unchanged.", false);

        // Stripe doesn't promise order. An event older than the newest one applied would roll the account back, so it's skipped.
        if (e.Created is { } created && account.LastStripeEventUtc is { } last && created < last)
            return ($"Ignored: this event ({created:yyyy-MM-dd HH:mm:ss}) is older than the last one applied ({last:yyyy-MM-dd HH:mm:ss}).", false);
        if (e.Created is { } newest) account.LastStripeEventUtc = newest;

        var before = PayloadFor(account);
        if (e.CustomerId is not null) account.StripeCustomerId ??= e.CustomerId;

        var subscription = e.Subscription;
        if (subscription is null && e.Type == "checkout.session.completed" && e.SubscriptionId is not null)
            subscription = await stripe.GetSubscriptionAsync(e.SubscriptionId, ct);

        switch (e.Type)
        {
            case "checkout.session.completed":
            case "customer.subscription.created":
            case "customer.subscription.updated":
            case "customer.subscription.deleted":
                if (subscription is not null) await ApplySubscriptionAsync(account, subscription, ct);
                else if (e.SubscriptionId is not null) account.StripeSubscriptionId = e.SubscriptionId;
                if (e.Type == "customer.subscription.deleted")
                    SetStatus(account, BillingStatuses.Cancelled, "Stripe ended the subscription.");
                // The customer's promotion code went through with this Checkout: count it (once per practice).
                if (e.Type == "checkout.session.completed" && e.PromotionId is { } promotionId)
                    await Pricing.PromotionCodes.RecordAsync(db, promotionId, account.Id, Pricing.PromotionRedemptionSources.Checkout, Now, ct);
                break;

            case "invoice.paid":
                // The $0 invoice Stripe raises when a subscription starts with a trial doesn't end the trial.
                var stillInTrial = BillingStatuses.IsTrial(account.Status) && account.TrialEndsUtc > Now;
                if (account.Status != BillingStatuses.Cancelled && !stillInTrial)
                    SetStatus(account, PaidStatus(account), "An invoice was paid.");
                break;

            case "invoice.payment_failed":
                // Already in grace or suspended: a further failed retry doesn't move it back to past_due.
                if (account.Status is not (BillingStatuses.Cancelled or BillingStatuses.GracePeriod or BillingStatuses.Suspended))
                    SetStatus(account, BillingStatuses.PastDue, "A payment failed. Stripe will try again.");
                break;
        }

        var paymentMethodId = e.PaymentMethodId ?? subscription?.DefaultPaymentMethodId;
        if (paymentMethodId is not null)
        {
            var method = await stripe.GetPaymentMethodAsync(paymentMethodId, ct);
            if (method is not null)
            {
                account.PaymentMethodType = method.Type;
                account.PaymentMethodLabel = Cut(method.Label, 100);
                account.CardExpiresUtc = method.Type == "card" ? method.ExpiresUtc : null;
            }
        }

        account.UpdatedUtc = Now;
        var changed = PayloadFor(account) != before;
        if (changed) await EnqueuePushAsync(account, ct);

        var summary = $"{account.PracticeName}: status {account.Status}" +
                      (account.PlanCode is null ? "" : $", plan {account.PlanCode} ({account.Interval})") +
                      (changed ? ". Kavanii update queued." : ". No change for Kavanii.") + mirrored;
        return (summary, changed);
    }

    /// <summary>What a paid invoice makes the account: paying again after suspension, otherwise paying (or still cancelling).</summary>
    public static string PaidStatus(BillingAccount a) => a.Status switch
    {
        BillingStatuses.Suspended or BillingStatuses.Reactivated => BillingStatuses.Reactivated,
        BillingStatuses.CancellationScheduled when a.CancelAtPeriodEnd => BillingStatuses.CancellationScheduled,
        _ when a.CancelAtPeriodEnd => BillingStatuses.CancellationScheduled,
        _ => BillingStatuses.Active,
    };

    private async Task<BillingAccount?> FindAccountAsync(StripeWebhookEvent e, CancellationToken ct)
    {
        if (e.CustomerId is not null)
        {
            var byCustomer = await db.BillingAccounts.FirstOrDefaultAsync(a => a.StripeCustomerId == e.CustomerId, ct);
            if (byCustomer is not null) return byCustomer;
        }

        var practiceId = e.PracticeId ?? e.Subscription?.PracticeId;
        if (practiceId is not null)
        {
            var byPractice = await db.BillingAccounts.FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
            // Only adopt a customer id when the account has none, so metadata can't move another practice's billing.
            if (byPractice is not null && (byPractice.StripeCustomerId is null || byPractice.StripeCustomerId == e.CustomerId))
                return byPractice;
        }

        var subscriptionId = e.SubscriptionId ?? e.Subscription?.Id;
        if (subscriptionId is not null)
            return await db.BillingAccounts.FirstOrDefaultAsync(a => a.StripeSubscriptionId == subscriptionId, ct);
        return null;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
