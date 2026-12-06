using System.Collections.Concurrent;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Stands in for Stripe: no network. Records every call, returns canned objects, and treats a webhook body as a
/// <see cref="StripeWebhookEvent"/> in JSON (the signature is skipped, except "bad" is refused).
/// </summary>
public sealed class FakeStripeGateway : IStripeGateway
{
    public bool Configured { get; set; } = true;

    public bool IsConfigured => Configured;

    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Customer id to the practice_id metadata it was created with.</summary>
    public ConcurrentDictionary<string, Guid> Customers { get; } = new();

    public ConcurrentQueue<CheckoutSessionRequest> Sessions { get; } = new();

    public ConcurrentDictionary<string, StripeSubscriptionInfo> Subscriptions { get; } = new();

    public ConcurrentQueue<(string SubscriptionId, string PriceId, string? TaxRateId)> PriceChanges { get; } = new();

    public ConcurrentQueue<StripeInvoiceInfo> Invoices { get; } = new();

    public ConcurrentDictionary<string, PaymentMethodInfo> PaymentMethods { get; } = new();

    public ConcurrentQueue<StripeCouponRequest> Coupons { get; } = new();

    public ConcurrentQueue<(string SubscriptionId, string CouponId)> AppliedCoupons { get; } = new();

    public ConcurrentQueue<(string ProductId, string PlanCode, string Interval, long Amount, string PriceId)> Prices { get; } = new();

    public ConcurrentQueue<string> ArchivedPrices { get; } = new();

    private int _next;

    private string Id(string prefix) => $"{prefix}_fake{Interlocked.Increment(ref _next):D4}";

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string EventBody(StripeWebhookEvent e) => JsonSerializer.Serialize(e, Json);

    public StripeWebhookEvent ParseWebhook(string body, string? signatureHeader)
    {
        Calls.Enqueue("ParseWebhook");
        if (signatureHeader == "bad") throw new StripeWebhookRejectedException("Signature didn't match.");
        try
        {
            return JsonSerializer.Deserialize<StripeWebhookEvent>(body, Json)
                   ?? throw new StripeWebhookRejectedException("Empty event.");
        }
        catch (JsonException)
        {
            throw new StripeWebhookRejectedException("Not an event.");
        }
    }

    /// <summary>Stripe customers by email, for the Zoho move.</summary>
    public Dictionary<string, string> CustomersByEmail { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<string?> FindCustomerIdByEmailAsync(string email, CancellationToken ct)
    {
        Calls.Enqueue("FindCustomerByEmail");
        return Task.FromResult(CustomersByEmail.TryGetValue(email.Trim(), out var id) ? id : null);
    }

    public Task<string> CreateCustomerAsync(Guid practiceId, string practiceName, CancellationToken ct)
    {
        Calls.Enqueue("CreateCustomer");
        var id = Id("cus");
        Customers[id] = practiceId;
        return Task.FromResult(id);
    }

    public Task<string> CreateCheckoutSessionAsync(CheckoutSessionRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateCheckoutSession");
        Sessions.Enqueue(request);
        return Task.FromResult($"https://checkout.stripe.test/c/pay/{Id("cs")}");
    }

    public Task<StripeSubscriptionInfo?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        Calls.Enqueue("GetSubscription");
        return Task.FromResult(Subscriptions.TryGetValue(subscriptionId, out var s) ? s : null);
    }

    public Task<StripeSubscriptionInfo> ChangeSubscriptionPriceAsync(string subscriptionId, string priceId,
        string? taxRateId, CancellationToken ct)
    {
        Calls.Enqueue("ChangeSubscriptionPrice");
        PriceChanges.Enqueue((subscriptionId, priceId, taxRateId));
        var current = Subscriptions.TryGetValue(subscriptionId, out var s)
            ? s
            : new StripeSubscriptionInfo(subscriptionId, "cus_unknown", "active", null, null, null,
                DateTime.UtcNow.AddDays(30), null, false, null, null);
        var interval = priceId.EndsWith("_year") ? "year" : "month";
        var updated = current with { PriceId = priceId, PlanCode = null, Interval = interval, CancelAtPeriodEnd = false };
        Subscriptions[subscriptionId] = updated;
        return Task.FromResult(updated);
    }

    public Task<StripeSubscriptionInfo> SetCancelAtPeriodEndAsync(string subscriptionId, bool cancelAtPeriodEnd,
        CancellationToken ct)
    {
        Calls.Enqueue(cancelAtPeriodEnd ? "CancelAtPeriodEnd" : "Resume");
        var current = Subscriptions.TryGetValue(subscriptionId, out var s)
            ? s
            : new StripeSubscriptionInfo(subscriptionId, "cus_unknown", "active", null, null, null,
                DateTime.UtcNow.AddDays(30), null, false, null, null);
        var updated = current with { CancelAtPeriodEnd = cancelAtPeriodEnd };
        Subscriptions[subscriptionId] = updated;
        return Task.FromResult(updated);
    }

    public Task<string> CreatePortalSessionAsync(string customerId, string returnUrl, string? configurationId,
        CancellationToken ct)
    {
        Calls.Enqueue("CreatePortalSession");
        return Task.FromResult($"https://billing.stripe.test/p/session/{customerId}");
    }

    public Task<IReadOnlyList<StripeInvoiceInfo>> ListInvoicesAsync(string customerId, int limit, CancellationToken ct)
    {
        Calls.Enqueue("ListInvoices:" + customerId);
        // Deliberately returns every customer's invoices, unordered: the endpoint must still filter and sort.
        return Task.FromResult<IReadOnlyList<StripeInvoiceInfo>>(Invoices.ToList());
    }

    public Task<PaymentMethodInfo?> GetPaymentMethodAsync(string paymentMethodId, CancellationToken ct)
    {
        Calls.Enqueue("GetPaymentMethod");
        return Task.FromResult(PaymentMethods.TryGetValue(paymentMethodId, out var pm) ? pm : null);
    }

    public Task<string> CreateCouponAsync(StripeCouponRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateCoupon");
        Coupons.Enqueue(request);
        return Task.FromResult(Id("coupon"));
    }

    public Task ApplyCouponAsync(string subscriptionId, string couponId, CancellationToken ct)
    {
        Calls.Enqueue("ApplyCoupon");
        AppliedCoupons.Enqueue((subscriptionId, couponId));
        return Task.CompletedTask;
    }

    public Task<string> UpsertProductAsync(string? productId, string planCode, string name, CancellationToken ct)
    {
        Calls.Enqueue(productId is null ? "CreateProduct" : "UpdateProduct");
        return Task.FromResult(productId ?? $"prod_{planCode}");
    }

    public Task<string> CreatePriceAsync(string productId, string planCode, string interval, long amountExGstCents,
        CancellationToken ct)
    {
        Calls.Enqueue("CreatePrice");
        var id = Id("price");
        Prices.Enqueue((productId, planCode, interval, amountExGstCents, id));
        return Task.FromResult(id);
    }

    public Task ArchivePriceAsync(string priceId, CancellationToken ct)
    {
        Calls.Enqueue("ArchivePrice");
        ArchivedPrices.Enqueue(priceId);
        return Task.CompletedTask;
    }

    public Task<string> CreateGstTaxRateAsync(CancellationToken ct)
    {
        Calls.Enqueue("CreateGstTaxRate");
        return Task.FromResult("txr_fake_gst");
    }

    // ---------- Pricing: promotions and add-ons ----------

    public ConcurrentQueue<(string Id, StripePromotionCouponRequest Request)> PromotionCoupons { get; } = new();

    public ConcurrentQueue<(string Id, StripePromotionCodeRequest Request)> PromotionCodes { get; } = new();

    public ConcurrentQueue<string> DeactivatedPromotionCodes { get; } = new();

    public ConcurrentQueue<(string ProductId, string Code, long Amount, bool Recurring, string PriceId)> AddOnPrices { get; } = new();

    public Task<string> CreatePromotionCouponAsync(StripePromotionCouponRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreatePromotionCoupon");
        var id = Id("coupon");
        PromotionCoupons.Enqueue((id, request));
        return Task.FromResult(id);
    }

    public Task<string> CreatePromotionCodeAsync(StripePromotionCodeRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreatePromotionCode");
        var id = Id("promo");
        PromotionCodes.Enqueue((id, request));
        return Task.FromResult(id);
    }

    public Task DeactivatePromotionCodeAsync(string promotionCodeId, CancellationToken ct)
    {
        Calls.Enqueue("DeactivatePromotionCode");
        DeactivatedPromotionCodes.Enqueue(promotionCodeId);
        return Task.CompletedTask;
    }

    public Task<string> UpsertAddOnProductAsync(string? productId, string addOnCode, string name, CancellationToken ct)
    {
        Calls.Enqueue(productId is null ? "CreateAddOnProduct" : "UpdateAddOnProduct");
        return Task.FromResult(productId ?? $"prod_addon_{addOnCode}");
    }

    public Task<string> CreateAddOnPriceAsync(string productId, string addOnCode, long amountExGstCents, bool recurring,
        CancellationToken ct)
    {
        Calls.Enqueue("CreateAddOnPrice");
        var id = Id("price");
        AddOnPrices.Enqueue((productId, addOnCode, amountExGstCents, recurring, id));
        return Task.FromResult(id);
    }
}
