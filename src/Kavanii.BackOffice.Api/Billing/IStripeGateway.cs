namespace Kavanii.BackOffice.Api.Billing;

public sealed class StripeOptions
{
    public const string Section = "Stripe";

    public string? SecretKey { get; set; }

    public string? WebhookSecret { get; set; }

    /// <summary>Optional. When empty, "Sync plans to Stripe" creates the GST rate and keeps its id in BillingSetting.</summary>
    public string? GstTaxRateId { get; set; }

    /// <summary>Optional Customer Portal configuration (bpc_...). Empty = Stripe's default portal.</summary>
    public string? PortalConfigurationId { get; set; }

    /// <summary>
    /// Optional Customer Portal login link (https://billing.stripe.com/p/login/...). When set, "Ask for new card details"
    /// emails this lasting link instead of a one-time portal session link.
    /// </summary>
    public string? PortalLoginUrl { get; set; }
}

public sealed record CheckoutSessionRequest(
    Guid PracticeId,
    string CustomerId,
    string PriceId,
    string? TaxRateId,
    string SuccessUrl,
    string CancelUrl,
    DateTime? TrialEnd,
    string? CouponId,
    string? PromotionCodeId = null,
    Guid? PromotionId = null);

/// <summary>
/// A Stripe invoice. The first eight are what the invoice lists need; the rest fill the Back Office mirror
/// (<see cref="BillingInvoice"/>) and are null when the caller didn't read them. Kind comes from the invoice's "kind"
/// metadata when it has one.
/// </summary>
public sealed record StripeInvoiceInfo(string Id, string? Number, DateTime Date, long TotalIncGst, string Status,
    string? PdfUrl, string? HostedUrl, string CustomerId,
    long? ExGst = null, long? Gst = null, long? AmountPaid = null, long? AmountRemaining = null, DateTime? DueDate = null,
    DateTime? PaidAt = null, int? AttemptCount = null, DateTime? NextPaymentAttempt = null, string? ChargeId = null,
    string? PaymentIntentId = null, string? SubscriptionId = null, string? Kind = null, string? BillingReason = null,
    string? Description = null);

/// <summary>A refund as Stripe reports it. MoneyRequestId is from the refund's metadata when the Back Office made it.</summary>
public sealed record StripeRefundInfo(string Id, string? ChargeId, string? PaymentIntentId, long Amount, string Status,
    string? Reason, DateTime Created, string? MoneyRequestId = null);

/// <summary>A charge from charge.refunded. Refunds is empty when Stripe didn't include the list.</summary>
public sealed record StripeChargeInfo(string Id, string? CustomerId, string? PaymentIntentId, string? InvoiceId,
    long Amount, long AmountRefunded, IReadOnlyList<StripeRefundInfo>? Refunds);

/// <summary>Mode is reduce (on an open invoice), credit or refund (on a paid one).</summary>
public sealed record StripeCreditNoteInfo(string Id, string? Number, string? InvoiceId, string? CustomerId, long Amount,
    string Status, string Mode, string? Memo, string? RefundId, DateTime Created, string? MoneyRequestId = null);

public sealed record StripeDisputeInfo(string Id, string? ChargeId, string? PaymentIntentId, long Amount, string Reason,
    string Status, DateTime? EvidenceDueBy, DateTime Created);

/// <summary>A refund on a payment intent or a charge (one of the two). IdempotencyKey gets the "kbo-" prefix.</summary>
public sealed record StripeRefundRequest(string? PaymentIntentId, string? ChargeId, long AmountCents, string Reason,
    IReadOnlyDictionary<string, string> Metadata, string IdempotencyKey);

/// <summary>A credit note for AmountCents (including GST) on an invoice. Mode: reduce, credit or refund.</summary>
public sealed record StripeCreditNoteRequest(string InvoiceId, long AmountCents, string Mode, string Memo,
    IReadOnlyDictionary<string, string> Metadata, string IdempotencyKey);

/// <summary>
/// A one-off invoice with one line (AmountExGstCents plus GST from TaxRateId). ChargeNow charges the saved card or bank
/// account straight away; otherwise Stripe emails the invoice to pay within DaysUntilDue.
/// </summary>
public sealed record StripeOneOffChargeRequest(string CustomerId, long AmountExGstCents, string Description,
    string? TaxRateId, bool ChargeNow, int DaysUntilDue, IReadOnlyDictionary<string, string> Metadata,
    string IdempotencyKey);

/// <summary>The invoice made; PaymentError when the charge was tried and refused (the invoice stays open).</summary>
public sealed record StripeOneOffChargeResult(StripeInvoiceInfo Invoice, string? PaymentError);

/// <summary>
/// A recurring price made once per key (Phase 3: scheduled price moves). Interval is month or
/// year. GST is added on top.
/// </summary>
public sealed record StripeKeyedPriceRequest(string ProductId, long AmountExGstCents, string Interval, string Nickname,
    IReadOnlyDictionary<string, string> Metadata, string IdempotencyKey);

/// <summary>The parts of a Stripe subscription the Back Office uses.</summary>
public sealed record StripeSubscriptionInfo(
    string Id,
    string CustomerId,
    string Status,
    string? PriceId,
    string? PlanCode,
    string? Interval,
    DateTime? CurrentPeriodEnd,
    DateTime? TrialEnd,
    bool CancelAtPeriodEnd,
    string? DefaultPaymentMethodId,
    Guid? PracticeId);

/// <summary>A card or bank account. ExpMonth and ExpYear are the card's expiry (null for direct debit).</summary>
public sealed record PaymentMethodInfo(string Type, string Label, int? ExpMonth = null, int? ExpYear = null)
{
    /// <summary>The start of the month after the card's expiry month (UTC), or null.</summary>
    public DateTime? ExpiresUtc => ExpMonth is >= 1 and <= 12 && ExpYear is >= 2000 and <= 2200
        ? new DateTime(ExpYear.Value, ExpMonth.Value, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1)
        : null;
}

/// <summary>What a plan change would cost now and at renewal (Stripe's upcoming-invoice preview). Cents, AUD.</summary>
public sealed record StripeChangePreview(long DueNowExGst, long DueNowGst, long DueNowIncGst, long RenewalIncGst,
    DateTime? RenewalDate);

/// <summary>
/// A verified Stripe webhook event, reduced to what the Back Office acts on. Subscription is filled for
/// customer.subscription.* (and checkout.session.completed once the gateway has looked it up). Created is when Stripe
/// made the event (UTC), used to skip events that arrive after a newer one.
/// </summary>
public sealed record StripeWebhookEvent(
    string Id,
    string Type,
    string? CustomerId,
    string? SubscriptionId,
    Guid? PracticeId,
    StripeSubscriptionInfo? Subscription,
    string? PaymentMethodId = null,
    DateTime? Created = null,
    StripeInvoiceInfo? Invoice = null,
    StripeChargeInfo? Charge = null,
    StripeCreditNoteInfo? CreditNote = null,
    StripeDisputeInfo? Dispute = null,
    Guid? PromotionId = null);

public sealed record StripeProductResult(string ProductId);

public sealed record StripeCouponRequest(string Name, long? AmountOffCents, decimal? PercentOff, int DurationInMonths);

/// <summary>A promotion's coupon. Duration is once, repeating (with months) or forever. ProductIds limits it to those products.</summary>
public sealed record StripePromotionCouponRequest(string Name, decimal? PercentOff, long? AmountOffCents, string Duration,
    int? DurationInMonths, IReadOnlyList<string>? ProductIds, IReadOnlyDictionary<string, string> Metadata);

/// <summary>The code practices type. FirstTimeOnly = only for customers who've never paid.</summary>
public sealed record StripePromotionCodeRequest(string CouponId, string Code, bool FirstTimeOnly, int? MaxRedemptions,
    DateTime? ExpiresAt, IReadOnlyDictionary<string, string> Metadata);

/// <summary>Bad or missing Stripe-Signature, or a body that isn't a Stripe event.</summary>
public sealed class StripeWebhookRejectedException(string message) : Exception(message);

/// <summary>Stripe refused a call or couldn't be reached. The message is plain and safe to show staff.</summary>
public sealed class StripeGatewayException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Every call the Back Office makes to Stripe. The real one (<see cref="StripeGateway"/>) uses Stripe.net; tests use a
/// fake that records calls and makes no network requests.
/// </summary>
public interface IStripeGateway
{
    /// <summary>False when <c>Stripe:SecretKey</c> is empty. Billing actions then answer 503.</summary>
    bool IsConfigured { get; }

    StripeWebhookEvent ParseWebhook(string body, string? signatureHeader);

    Task<string> CreateCustomerAsync(Guid practiceId, string practiceName, CancellationToken ct);

    /// <summary>The one Stripe customer with this email (for practices moved from Zoho), or null when there's none or several.</summary>
    Task<string?> FindCustomerIdByEmailAsync(string email, CancellationToken ct);

    /// <summary>Returns the Checkout page URL.</summary>
    Task<string> CreateCheckoutSessionAsync(CheckoutSessionRequest request, CancellationToken ct);

    Task<StripeSubscriptionInfo?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct);

    /// <summary>Moves the subscription's one item to a new price, charged or credited pro rata, with a promotion code when given.</summary>
    Task<StripeSubscriptionInfo> ChangeSubscriptionPriceAsync(string subscriptionId, string priceId, string? taxRateId,
        CancellationToken ct, string? promotionCodeId = null);

    /// <summary>Sets or clears "cancel at the end of the period". With a key, once per key ("kbo-" is added).</summary>
    Task<StripeSubscriptionInfo> SetCancelAtPeriodEndAsync(string subscriptionId, bool cancelAtPeriodEnd,
        CancellationToken ct, string? idempotencyKey = null);

    /// <summary>
    /// What moving the subscription's plan item to <paramref name="priceId"/> would cost (Stripe's upcoming-invoice preview,
    /// prorated from now). Reads only; nothing changes.
    /// </summary>
    Task<StripeChangePreview> PreviewPlanChangeAsync(string subscriptionId, string priceId, string? taxRateId,
        CancellationToken ct);

    Task<string> CreatePortalSessionAsync(string customerId, string returnUrl, string? configurationId,
        CancellationToken ct);

    /// <summary>Only that customer's invoices, newest first.</summary>
    Task<IReadOnlyList<StripeInvoiceInfo>> ListInvoicesAsync(string customerId, int limit, CancellationToken ct);

    Task<PaymentMethodInfo?> GetPaymentMethodAsync(string paymentMethodId, CancellationToken ct);

    Task<string> CreateCouponAsync(StripeCouponRequest request, CancellationToken ct);

    /// <summary>Puts the coupon on an existing subscription. Without one, the coupon goes on the next Checkout.</summary>
    Task ApplyCouponAsync(string subscriptionId, string couponId, CancellationToken ct);

    /// <summary>Creates the Product when <paramref name="productId"/> is null, otherwise updates its name.</summary>
    Task<string> UpsertProductAsync(string? productId, string planCode, string name, CancellationToken ct);

    Task<string> CreatePriceAsync(string productId, string planCode, string interval, long amountExGstCents,
        CancellationToken ct);

    Task ArchivePriceAsync(string priceId, CancellationToken ct);

    /// <summary>GST, 10%, exclusive, Australia.</summary>
    Task<string> CreateGstTaxRateAsync(CancellationToken ct);

    // ---------- Pricing: promotions and add-ons ----------

    Task<string> CreatePromotionCouponAsync(StripePromotionCouponRequest request, CancellationToken ct);

    Task<string> CreatePromotionCodeAsync(StripePromotionCodeRequest request, CancellationToken ct);

    /// <summary>Stops new customers using the code. Customers already on its coupon keep it.</summary>
    Task DeactivatePromotionCodeAsync(string promotionCodeId, CancellationToken ct);

    /// <summary>Creates the add-on's Product when <paramref name="productId"/> is null, otherwise updates its name.</summary>
    Task<string> UpsertAddOnProductAsync(string? productId, string addOnCode, string name, CancellationToken ct);

    /// <summary>A monthly Price when <paramref name="recurring"/>, otherwise a one-off Price. GST added on top.</summary>
    Task<string> CreateAddOnPriceAsync(string productId, string addOnCode, long amountExGstCents, bool recurring,
        CancellationToken ct);

    // ---------- Money operations (Phase 2). Every write takes an idempotency key ("kbo-" is added). ----------

    Task<StripeRefundInfo> CreateRefundAsync(StripeRefundRequest request, CancellationToken ct);

    Task<StripeCreditNoteInfo> CreateCreditNoteAsync(StripeCreditNoteRequest request, CancellationToken ct);

    /// <summary>Makes, finalises and charges (or sends) a one-off invoice.</summary>
    Task<StripeOneOffChargeResult> CreateOneOffChargeAsync(StripeOneOffChargeRequest request, CancellationToken ct);

    /// <summary>Null when Stripe has no such invoice.</summary>
    Task<StripeInvoiceInfo?> GetInvoiceAsync(string invoiceId, CancellationToken ct);

    /// <summary>Null when Stripe has no such dispute.</summary>
    Task<StripeDisputeInfo?> GetDisputeAsync(string disputeId, CancellationToken ct);

    /// <summary>A coupon for a staff discount, made once per key.</summary>
    Task<string> CreateDiscountCouponAsync(StripeCouponRequest request, string idempotencyKey, CancellationToken ct);

    /// <summary>Puts the coupon on the subscription, once per key.</summary>
    Task ApplyDiscountCouponAsync(string subscriptionId, string couponId, string idempotencyKey, CancellationToken ct);

    // ---------- Pricing and features (Phase 3). Every write takes an idempotency key ("kbo-" is added). ----------

    /// <summary>A recurring price, made once per key.</summary>
    Task<string> CreateKeyedPriceAsync(StripeKeyedPriceRequest request, CancellationToken ct);

    /// <summary>
    /// Moves the subscription's plan item to a new price with no proration: the current period is untouched and the next
    /// renewal is charged at the new price. Once per key.
    /// </summary>
    Task<StripeSubscriptionInfo> ChangePriceAtRenewalAsync(string subscriptionId, string priceId, string? taxRateId,
        string idempotencyKey, CancellationToken ct);
}
