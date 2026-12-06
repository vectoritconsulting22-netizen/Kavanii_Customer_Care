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
}

public sealed record CheckoutSessionRequest(
    Guid PracticeId,
    string CustomerId,
    string PriceId,
    string? TaxRateId,
    string SuccessUrl,
    string CancelUrl,
    DateTime? TrialEnd,
    string? CouponId);

public sealed record StripeInvoiceInfo(string Id, string? Number, DateTime Date, long TotalIncGst, string Status,
    string? PdfUrl, string? HostedUrl, string CustomerId);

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

public sealed record PaymentMethodInfo(string Type, string Label);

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
    DateTime? Created = null);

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

    /// <summary>Moves the subscription's one item to a new price, charged or credited pro rata.</summary>
    Task<StripeSubscriptionInfo> ChangeSubscriptionPriceAsync(string subscriptionId, string priceId, string? taxRateId,
        CancellationToken ct);

    Task<StripeSubscriptionInfo> SetCancelAtPeriodEndAsync(string subscriptionId, bool cancelAtPeriodEnd,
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
}
