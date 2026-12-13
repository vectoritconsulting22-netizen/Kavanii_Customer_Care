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
    /// The publishable key (pk_...) Kavanii's billing page uses for Stripe Elements, so cards are entered in Stripe's own
    /// fields inside Kavanii. Empty = cards can't be added inside Kavanii (the page falls back to Stripe's hosted pages).
    /// </summary>
    public string? PublishableKey { get; set; }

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
    string? Description = null, DateTime? PeriodStart = null, DateTime? PeriodEnd = null);

/// <summary>One line of a Stripe invoice, ex GST. UnitAmountExGst is null when Stripe gives no unit price (prorations).</summary>
public sealed record StripeInvoiceLine(string Description, long Quantity, long? UnitAmountExGst, long AmountExGst,
    DateTime? PeriodStart, DateTime? PeriodEnd, bool Proration);

/// <summary>An invoice with its lines, the discount (ex GST) and how it was paid ("Visa ending 4242"), for a tax invoice.</summary>
public sealed record StripeInvoiceDetail(StripeInvoiceInfo Invoice, IReadOnlyList<StripeInvoiceLine> Lines, long DiscountExGst,
    string? PaidWith);

/// <summary>A saved card or bank account. Brand and Last4 only: Kavanii never sees full card details.</summary>
public sealed record StripeSavedMethod(string Id, string Type, string Brand, string Last4, int? ExpMonth, int? ExpYear);

/// <summary>A SetupIntent: the client secret lets Stripe Elements save a card for the customer.</summary>
public sealed record StripeSetupIntentInfo(string Id, string ClientSecret);

/// <summary>
/// A subscription made in Kavanii (no Stripe page). TrialEnd keeps the practice's trial: nothing is charged until then.
/// Without it the first invoice is paid now with the default card; the bank may ask the person to approve it (3D Secure).
/// </summary>
public sealed record StripeNewSubscriptionRequest(Guid PracticeId, string CustomerId, string PriceId, string? TaxRateId,
    DateTime? TrialEnd, string PaymentMethodId, string? CouponId, string? PromotionCodeId, string IdempotencyKey);

/// <summary>
/// What a subscription change or a payment came to. Payment is "none" (nothing to pay now), "paid", "requires_action"
/// (ClientSecret lets the page ask the bank) or "failed" (PaymentError is the plain reason).
/// </summary>
public sealed record StripePaymentOutcome(StripeSubscriptionInfo? Subscription, string Payment, string? ClientSecret = null,
    string? InvoiceId = null, string? PaymentError = null, long? AmountPaid = null);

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
/// <summary>A subscription schedule and when its change happens.</summary>
public sealed record StripeScheduleInfo(string Id, DateTime EffectiveUtc);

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

/// <summary>A discount coupon. Duration is repeating (for DurationInMonths) or once (the next invoice only).</summary>
public sealed record StripeCouponRequest(string Name, long? AmountOffCents, decimal? PercentOff, int DurationInMonths,
    string Duration = StripeCouponDurations.Repeating);

public static class StripeCouponDurations
{
    public const string Repeating = "repeating";
    public const string Once = "once";
}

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

    /// <summary>Sets the customer's email and, when given, postal address (Stripe prints them on its receipts). Null email: left as is.</summary>
    Task UpdateCustomerDetailsAsync(string customerId, string? email, StripeCustomerAddress? address, CancellationToken ct);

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

    /// <summary>The invoice with its lines and how it was paid. Null when Stripe has no such invoice.</summary>
    Task<StripeInvoiceDetail?> GetInvoiceDetailAsync(string invoiceId, CancellationToken ct);

    /// <summary>Null when Stripe has no such dispute.</summary>
    Task<StripeDisputeInfo?> GetDisputeAsync(string disputeId, CancellationToken ct);

    /// <summary>A coupon for a staff discount, made once per key.</summary>
    Task<string> CreateDiscountCouponAsync(StripeCouponRequest request, string idempotencyKey, CancellationToken ct);

    /// <summary>Puts the coupon on the subscription, once per key.</summary>
    Task ApplyDiscountCouponAsync(string subscriptionId, string couponId, string idempotencyKey, CancellationToken ct);

    /// <summary>Takes the discount off a subscription before an invoice uses it (a reversed referral reward).</summary>
    Task RemoveSubscriptionDiscountAsync(string subscriptionId, CancellationToken ct);

    // ---------- Cards and subscriptions made inside Kavanii (Billing & subscription, 2026-12-08) ----------

    /// <summary>A SetupIntent for saving a card off-session, once per key.</summary>
    Task<StripeSetupIntentInfo> CreateSetupIntentAsync(string customerId, Guid practiceId, string idempotencyKey, CancellationToken ct);

    /// <summary>The customer's saved cards and bank accounts.</summary>
    Task<IReadOnlyList<StripeSavedMethod>> ListPaymentMethodsAsync(string customerId, CancellationToken ct);

    /// <summary>The customer's default for invoices (invoice_settings.default_payment_method), or null.</summary>
    Task<string?> GetDefaultPaymentMethodIdAsync(string customerId, CancellationToken ct);

    /// <summary>Makes it the customer's default, and the subscription's when there is one.</summary>
    Task SetDefaultPaymentMethodAsync(string customerId, string? subscriptionId, string paymentMethodId, CancellationToken ct);

    Task DetachPaymentMethodAsync(string paymentMethodId, CancellationToken ct);

    /// <summary>Makes a subscription with the saved card; see <see cref="StripeNewSubscriptionRequest"/>.</summary>
    Task<StripePaymentOutcome> CreateSubscriptionAsync(StripeNewSubscriptionRequest request, CancellationToken ct);

    /// <summary>
    /// An upgrade now (RD 6.4): the difference for the rest of the period is invoiced and charged straight away. Without a
    /// promotion code the change waits for that payment (pending_if_incomplete): a declined card leaves the plan as it was.
    /// With a code the payment must go through at once (Stripe can't hold a code on a pending change). Once per key.
    /// </summary>
    Task<StripePaymentOutcome> UpgradeNowAsync(string subscriptionId, string priceId, string? taxRateId, string? promotionCodeId,
        string idempotencyKey, CancellationToken ct);

    /// <summary>
    /// A change at the next billing date (RD 6.5): a subscription schedule keeps today's price to the end of the period, then
    /// moves to <paramref name="priceId"/> and releases the subscription. Once per key.
    /// </summary>
    Task<StripeScheduleInfo> ScheduleChangeAtRenewalAsync(string subscriptionId, string priceId, string? taxRateId,
        string idempotencyKey, CancellationToken ct);

    /// <summary>
    /// Pays an open invoice now (retry after a failed payment, RD 9.2), with this saved card or the default. Payment is paid,
    /// requires_action (ClientSecret: the bank wants approval) or failed (PaymentError). Once per key.
    /// </summary>
    Task<StripePaymentOutcome> PayInvoiceAsync(string invoiceId, string? paymentMethodId, string idempotencyKey, CancellationToken ct);

    /// <summary>Drops a scheduled change: the schedule lets go of the subscription, which carries on as it is.</summary>
    Task ReleaseScheduleAsync(string scheduleId, CancellationToken ct);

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

/// <summary>A postal address for a Stripe customer. Country is two letters.</summary>
public sealed record StripeCustomerAddress(string? Line1, string? Line2, string? City, string? State, string? Postcode, string Country);
