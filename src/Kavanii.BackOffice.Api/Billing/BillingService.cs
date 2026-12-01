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

    public static KavaniiSubscriptionUpdate PayloadFor(BillingAccount a) => new(
        a.Status, a.PlanCode, a.Interval, Math.Max(1, a.Places), a.TrialEndsUtc, a.CurrentPeriodEndUtc,
        a.CancelAtPeriodEnd);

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
    public async Task<CheckoutOutcome> CheckoutAsync(BillingAccount account, Plan plan, string interval,
        string returnUrl, CancellationToken ct)
    {
        var priceId = plan.StripePriceIdFor(interval);
        if (string.IsNullOrEmpty(priceId)) return new CheckoutOutcome.PlanNotSynced();
        var taxRateId = await GstTaxRateIdAsync(ct);

        if (account.StripeSubscriptionId is not null && account.Status != BillingStatuses.Cancelled)
        {
            var updated = await stripe.ChangeSubscriptionPriceAsync(account.StripeSubscriptionId, priceId, taxRateId, ct);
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

        DateTime? trialEnd = account.Status == BillingStatuses.Trial && account.TrialEndsUtc is { } ends &&
                             ends - Now >= MinimumCheckoutTrial
            ? ends
            : null;
        var coupon = account.LegacyCouponId is not null && account.LegacyPriceUntilUtc > Now
            ? account.LegacyCouponId
            // A one-off discount given before the practice subscribed goes on its first Checkout.
            : await global::Kavanii.BackOffice.Api.Pricing.PricingEndpoints.PendingDiscountCouponAsync(db, account.Id, ct);

        var url = await stripe.CreateCheckoutSessionAsync(new CheckoutSessionRequest(account.PracticeId,
            account.StripeCustomerId, priceId, taxRateId, returnUrl, returnUrl, trialEnd, coupon), ct);
        return new CheckoutOutcome.Url(url);
    }

    // ---------- Stripe subscription -> account ----------

    /// <summary>Copies a Stripe subscription onto the account. Unknown or incomplete statuses leave the status alone.</summary>
    public async Task ApplySubscriptionAsync(BillingAccount account, StripeSubscriptionInfo s, CancellationToken ct)
    {
        account.StripeSubscriptionId = s.Id;
        if (!string.IsNullOrEmpty(s.CustomerId)) account.StripeCustomerId ??= s.CustomerId;

        var status = BillingStatuses.FromStripe(s.Status);
        if (status is not null) SetStatus(account, status);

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

        if (s.CurrentPeriodEnd is not null) account.CurrentPeriodEndUtc = s.CurrentPeriodEnd;
        if (s.TrialEnd is not null) account.TrialEndsUtc = s.TrialEnd;
        account.CancelAtPeriodEnd = s.CancelAtPeriodEnd;
        account.UpdatedUtc = Now;
    }

    public void SetStatus(BillingAccount account, string status)
    {
        if (status == BillingStatuses.Cancelled && account.Status != BillingStatuses.Cancelled)
            account.CancelledUtc = Now;
        account.Status = status;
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
    ];

    private async Task<(string Outcome, bool Queued)> HandleAsync(StripeWebhookEvent e, CancellationToken ct)
    {
        if (!HandledEvents.Contains(e.Type)) return ($"Ignored: {e.Type} isn't an event the Back Office uses.", false);

        var account = await FindAccountAsync(e, ct);
        if (account is null)
        {
            logger.LogWarning("Stripe event {EventId} ({Type}) didn't match any billing account.", e.Id, e.Type);
            return ("Ignored: no Back Office account matches this Stripe customer.", false);
        }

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
                if (e.Type == "customer.subscription.deleted") SetStatus(account, BillingStatuses.Cancelled);
                break;

            case "invoice.paid":
                // The $0 invoice Stripe raises when a subscription starts with a trial doesn't end the trial.
                var stillInTrial = account.Status == BillingStatuses.Trial && account.TrialEndsUtc > Now;
                if (account.Status != BillingStatuses.Cancelled && !stillInTrial) SetStatus(account, BillingStatuses.Active);
                break;

            case "invoice.payment_failed":
                if (account.Status != BillingStatuses.Cancelled) SetStatus(account, BillingStatuses.PastDue);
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
            }
        }

        account.UpdatedUtc = Now;
        var changed = PayloadFor(account) != before;
        if (changed) await EnqueuePushAsync(account, ct);

        var summary = $"{account.PracticeName}: status {account.Status}" +
                      (account.PlanCode is null ? "" : $", plan {account.PlanCode} ({account.Interval})") +
                      (changed ? ". Kavanii update queued." : ". No change for Kavanii.");
        return (summary, changed);
    }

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
