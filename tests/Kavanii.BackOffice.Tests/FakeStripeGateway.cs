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

    public List<(string CustomerId, string? Email, StripeCustomerAddress? Address)> CustomerUpdates { get; } = [];

    public Task UpdateCustomerDetailsAsync(string customerId, string? email, StripeCustomerAddress? address, CancellationToken ct)
    {
        Calls.Enqueue("UpdateCustomerDetails");
        CustomerUpdates.Add((customerId, email, address));
        return Task.CompletedTask;
    }

    public Task<string> CreateCustomerAsync(Guid practiceId, string practiceName, CancellationToken ct)
    {
        Calls.Enqueue("CreateCustomer");
        var id = Id("cus");
        Customers[id] = practiceId;
        return Task.FromResult(id);
    }

    /// <summary>Promotion codes applied to existing subscriptions on a plan change: (subscription, promotion code id).</summary>
    public ConcurrentQueue<(string SubscriptionId, string PromotionCodeId)> PromotionCodesApplied { get; } = new();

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
        string? taxRateId, CancellationToken ct, string? promotionCodeId = null)
    {
        Calls.Enqueue("ChangeSubscriptionPrice");
        if (promotionCodeId is not null) PromotionCodesApplied.Enqueue((subscriptionId, promotionCodeId));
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
        CancellationToken ct, string? idempotencyKey = null)
    {
        Calls.Enqueue(cancelAtPeriodEnd ? "CancelAtPeriodEnd" : "Resume");
        if (idempotencyKey is not null) IdempotencyKeys.Enqueue("kbo-" + idempotencyKey);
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
    // ---------- Money operations (Phase 2) ----------

    /// <summary>Every idempotency key a money call used, with the "kbo-" prefix the real gateway adds.</summary>
    public ConcurrentQueue<string> IdempotencyKeys { get; } = new();

    /// <summary>What the plan change preview returns (Phase 4). Null: a $10.00 + GST charge now, $110.00 at renewal.</summary>
    public StripeChangePreview? Preview { get; set; }

    public ConcurrentQueue<(string SubscriptionId, string PriceId, string? TaxRateId)> Previews { get; } = new();

    public Task<StripeChangePreview> PreviewPlanChangeAsync(string subscriptionId, string priceId, string? taxRateId, CancellationToken ct)
    {
        Calls.Enqueue("PreviewPlanChange");
        if (FailNext.TryDequeue(out var fail)) throw new StripeGatewayException("Stripe refused the request: " + fail);
        Previews.Enqueue((subscriptionId, priceId, taxRateId));
        return Task.FromResult(Preview ?? new StripeChangePreview(1000, 100, 1100, 11000, new DateTime(2027, 1, 14, 0, 0, 0, DateTimeKind.Utc)));
    }

    /// <summary>Messages for the next money calls to fail with (a StripeGatewayException), in order.</summary>
    public ConcurrentQueue<string> FailNext { get; } = new();

    /// <summary>Messages for the next one-off charges to be refused with (the invoice stays open).</summary>
    public ConcurrentQueue<string> RefuseNextCharge { get; } = new();

    public ConcurrentQueue<StripeRefundRequest> RefundRequests { get; } = new();

    public ConcurrentQueue<StripeCreditNoteRequest> CreditNoteRequests { get; } = new();

    public ConcurrentQueue<StripeOneOffChargeRequest> OneOffCharges { get; } = new();

    /// <summary>Invoices GetInvoiceAsync knows, by id (one-off charges are added here too).</summary>
    public ConcurrentDictionary<string, StripeInvoiceInfo> InvoicesById { get; } = new();

    public ConcurrentDictionary<string, StripeDisputeInfo> Disputes { get; } = new();

    private readonly ConcurrentDictionary<string, object> _byKey = new();

    private void Key(string key)
    {
        IdempotencyKeys.Enqueue("kbo-" + key);
        if (FailNext.TryDequeue(out var message)) throw new StripeGatewayException("Stripe refused the request: " + message);
    }

    public Task<StripeRefundInfo> CreateRefundAsync(StripeRefundRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateRefund");
        Key(request.IdempotencyKey);
        var refund = (StripeRefundInfo)_byKey.GetOrAdd("refund:" + request.IdempotencyKey, _ =>
        {
            RefundRequests.Enqueue(request);
            request.Metadata.TryGetValue("money_request_id", out var requestId);
            return new StripeRefundInfo(Id("re"), request.ChargeId ?? "ch_from_" + request.PaymentIntentId,
                request.PaymentIntentId, request.AmountCents, "succeeded", "requested_by_customer", DateTime.UtcNow, requestId);
        });
        return Task.FromResult(refund);
    }

    public Task<StripeCreditNoteInfo> CreateCreditNoteAsync(StripeCreditNoteRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateCreditNote");
        Key(request.IdempotencyKey);
        var note = (StripeCreditNoteInfo)_byKey.GetOrAdd("cn:" + request.IdempotencyKey, _ =>
        {
            CreditNoteRequests.Enqueue(request);
            request.Metadata.TryGetValue("money_request_id", out var requestId);
            var id = Id("cn");
            return new StripeCreditNoteInfo(id, "CN-" + id[^4..], request.InvoiceId, null, request.AmountCents, "issued",
                request.Mode, request.Memo, request.Mode == "refund" ? Id("re") : null, DateTime.UtcNow, requestId);
        });
        return Task.FromResult(note);
    }

    public Task<StripeOneOffChargeResult> CreateOneOffChargeAsync(StripeOneOffChargeRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateOneOffCharge");
        Key(request.IdempotencyKey);
        var result = (StripeOneOffChargeResult)_byKey.GetOrAdd("oneoff:" + request.IdempotencyKey, _ =>
        {
            OneOffCharges.Enqueue(request);
            var gst = request.TaxRateId is null ? 0 : BillingMath.Gst(request.AmountExGstCents);
            var total = request.AmountExGstCents + gst;
            var refused = request.ChargeNow && RefuseNextCharge.TryDequeue(out var why) ? why : null;
            var paid = request.ChargeNow && refused is null;
            var id = Id("in");
            var now = DateTime.UtcNow;
            var invoice = new StripeInvoiceInfo(id, "ONE-" + id[^4..], now, total, paid ? "paid" : "open", null,
                $"https://invoice.stripe.test/{id}", request.CustomerId, request.AmountExGstCents, gst, paid ? total : 0,
                paid ? 0 : total, request.ChargeNow ? null : now.AddDays(request.DaysUntilDue), paid ? now : null,
                request.ChargeNow ? 1 : 0, null, paid ? Id("ch") : null, paid ? Id("pi") : null, null, "one-off", "manual",
                request.Description);
            InvoicesById[id] = invoice;
            return new StripeOneOffChargeResult(invoice, refused);
        });
        return Task.FromResult(result);
    }

    public Task<StripeInvoiceInfo?> GetInvoiceAsync(string invoiceId, CancellationToken ct)
    {
        Calls.Enqueue("GetInvoice");
        if (InvoicesById.TryGetValue(invoiceId, out var invoice)) return Task.FromResult<StripeInvoiceInfo?>(invoice);
        return Task.FromResult(Invoices.FirstOrDefault(i => i.Id == invoiceId));
    }

    // ---------- Cards and in-app subscriptions ----------

    /// <summary>Saved cards by customer id.</summary>
    public ConcurrentDictionary<string, List<StripeSavedMethod>> SavedMethods { get; } = new();

    /// <summary>Default card by customer id.</summary>
    public ConcurrentDictionary<string, string> DefaultMethods { get; } = new();

    /// <summary>What CreateSubscriptionAsync answers about the first payment: none (trial), paid, requires_action or failed.</summary>
    public string NextPayment { get; set; } = "paid";

    public List<StripeNewSubscriptionRequest> NewSubscriptions { get; } = [];

    public Task<StripeSetupIntentInfo> CreateSetupIntentAsync(string customerId, Guid practiceId, string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue("CreateSetupIntent:" + customerId);
        return Task.FromResult(new StripeSetupIntentInfo("seti_" + customerId, "seti_secret_" + customerId));
    }

    public Task<IReadOnlyList<StripeSavedMethod>> ListPaymentMethodsAsync(string customerId, CancellationToken ct)
    {
        Calls.Enqueue("ListPaymentMethods:" + customerId);
        return Task.FromResult<IReadOnlyList<StripeSavedMethod>>(SavedMethods.TryGetValue(customerId, out var l) ? l.ToList() : []);
    }

    public Task<string?> GetDefaultPaymentMethodIdAsync(string customerId, CancellationToken ct) =>
        Task.FromResult(DefaultMethods.TryGetValue(customerId, out var d) ? d : null);

    public Task SetDefaultPaymentMethodAsync(string customerId, string? subscriptionId, string paymentMethodId, CancellationToken ct)
    {
        Calls.Enqueue($"SetDefault:{customerId}:{subscriptionId}:{paymentMethodId}");
        DefaultMethods[customerId] = paymentMethodId;
        return Task.CompletedTask;
    }

    public Task DetachPaymentMethodAsync(string paymentMethodId, CancellationToken ct)
    {
        Calls.Enqueue("Detach:" + paymentMethodId);
        foreach (var list in SavedMethods.Values) list.RemoveAll(m => m.Id == paymentMethodId);
        return Task.CompletedTask;
    }

    public Task<StripePaymentOutcome> CreateSubscriptionAsync(StripeNewSubscriptionRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateSubscription:" + request.PriceId);
        NewSubscriptions.Add(request);
        var trial = request.TrialEnd is not null;
        var payment = trial ? "none" : NextPayment;
        var status = trial ? "trialing" : payment == "paid" ? "active" : "incomplete";
        var info = new StripeSubscriptionInfo("sub_new_" + request.CustomerId, request.CustomerId, status, request.PriceId, null,
            null, DateTime.UtcNow.AddMonths(1), request.TrialEnd, false, request.PaymentMethodId, request.PracticeId);
        if (payment != "failed") Subscriptions[info.Id] = info;
        return Task.FromResult(new StripePaymentOutcome(info, payment,
            payment == "requires_action" ? "pi_secret_new" : null, trial ? null : "in_first",
            payment == "failed" ? "Your card was declined." : null, payment == "paid" ? 9350 : null));
    }

    /// <summary>What UpgradeNowAsync answers about the payment: paid, requires_action or failed.</summary>
    public string NextUpgradePayment { get; set; } = "paid";

    public List<(string SubscriptionId, string PriceId, string? PromotionCodeId)> Upgrades { get; } = [];

    public List<(string SubscriptionId, string PriceId)> ScheduledChanges { get; } = [];

    public List<string> ReleasedSchedules { get; } = [];

    public Task<StripePaymentOutcome> UpgradeNowAsync(string subscriptionId, string priceId, string? taxRateId, string? promotionCodeId,
        string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue($"UpgradeNow:{subscriptionId}:{priceId}");
        Upgrades.Add((subscriptionId, priceId, promotionCodeId));
        var current = Subscriptions.TryGetValue(subscriptionId, out var s)
            ? s
            : new StripeSubscriptionInfo(subscriptionId, "cus_x", "active", null, null, null, DateTime.UtcNow.AddDays(20), null, false, null, null);
        var payment = NextUpgradePayment;
        // Nothing changes until the payment goes through (pending_if_incomplete).
        var after = payment == "paid" ? current with { PriceId = priceId, PlanCode = null, Interval = null, Status = "active" } : current;
        if (payment == "paid") Subscriptions[subscriptionId] = after;
        return Task.FromResult(new StripePaymentOutcome(after, payment, payment == "requires_action" ? "pi_secret_up" : null, "in_upgrade",
            payment == "failed" ? "Your card was declined." : null, payment == "paid" ? 4675 : null));
    }

    public Task<StripeScheduleInfo> ScheduleChangeAtRenewalAsync(string subscriptionId, string priceId, string? taxRateId,
        string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue($"Schedule:{subscriptionId}:{priceId}");
        ScheduledChanges.Add((subscriptionId, priceId));
        var end = Subscriptions.TryGetValue(subscriptionId, out var s) && s.CurrentPeriodEnd is { } e ? e : DateTime.UtcNow.Date.AddDays(20);
        return Task.FromResult(new StripeScheduleInfo("sub_sched_" + subscriptionId, end));
    }

    /// <summary>What PayInvoiceAsync answers: paid, requires_action or failed.</summary>
    public string NextInvoicePayment { get; set; } = "paid";

    public List<(string InvoiceId, string? PaymentMethodId)> InvoicePayments { get; } = [];

    public Task<StripePaymentOutcome> PayInvoiceAsync(string invoiceId, string? paymentMethodId, string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue($"PayInvoice:{invoiceId}:{paymentMethodId}");
        InvoicePayments.Add((invoiceId, paymentMethodId));
        var payment = NextInvoicePayment;
        if (payment == "paid" && InvoicesById.TryGetValue(invoiceId, out var inv))
            InvoicesById[invoiceId] = inv with { Status = "paid", AmountPaid = inv.TotalIncGst, AmountRemaining = 0, PaidAt = DateTime.UtcNow };
        return Task.FromResult(new StripePaymentOutcome(null, payment, payment == "requires_action" ? "pi_secret_inv" : null, invoiceId,
            payment == "failed" ? "Your card was declined." : null, payment == "paid" ? 21890 : null));
    }

    public Task ReleaseScheduleAsync(string scheduleId, CancellationToken ct)
    {
        Calls.Enqueue("Release:" + scheduleId);
        ReleasedSchedules.Add(scheduleId);
        return Task.CompletedTask;
    }

    /// <summary>Lines GetInvoiceDetailAsync gives, by invoice id; one line from the invoice when none are set.</summary>
    public ConcurrentDictionary<string, StripeInvoiceDetail> InvoiceDetails { get; } = new();

    public async Task<StripeInvoiceDetail?> GetInvoiceDetailAsync(string invoiceId, CancellationToken ct)
    {
        Calls.Enqueue("GetInvoiceDetail:" + invoiceId);
        if (InvoiceDetails.TryGetValue(invoiceId, out var detail)) return detail;
        var invoice = await GetInvoiceAsync(invoiceId, ct);
        return invoice is null ? null : new StripeInvoiceDetail(invoice,
            [new StripeInvoiceLine(invoice.Description ?? "Subscription", 1, invoice.ExGst, invoice.ExGst ?? invoice.TotalIncGst,
                invoice.PeriodStart, invoice.PeriodEnd, false)], 0, null);
    }

    public Task<StripeDisputeInfo?> GetDisputeAsync(string disputeId, CancellationToken ct)
    {
        Calls.Enqueue("GetDispute");
        return Task.FromResult(Disputes.TryGetValue(disputeId, out var d) ? d : null);
    }

    public Task<string> CreateDiscountCouponAsync(StripeCouponRequest request, string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue("CreateCoupon");
        Key(idempotencyKey);
        var id = (string)_byKey.GetOrAdd("coupon:" + idempotencyKey, _ =>
        {
            Coupons.Enqueue(request);
            return Id("coupon");
        });
        return Task.FromResult(id);
    }

    public ConcurrentQueue<string> RemovedDiscounts { get; } = new();

    public Task RemoveSubscriptionDiscountAsync(string subscriptionId, CancellationToken ct)
    {
        Calls.Enqueue("RemoveDiscount");
        RemovedDiscounts.Enqueue(subscriptionId);
        return Task.CompletedTask;
    }

    public Task ApplyDiscountCouponAsync(string subscriptionId, string couponId, string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue("ApplyCoupon");
        Key(idempotencyKey);
        _byKey.GetOrAdd("apply:" + idempotencyKey, _ =>
        {
            AppliedCoupons.Enqueue((subscriptionId, couponId));
            return couponId;
        });
        return Task.CompletedTask;
    }

    // ---------- Pricing and features (Phase 3) ----------

    public ConcurrentQueue<(string Id, StripeKeyedPriceRequest Request)> KeyedPrices { get; } = new();

    public ConcurrentQueue<(string SubscriptionId, string PriceId, string IdempotencyKey)> RenewalPriceChanges { get; } = new();

    public Task<string> CreateKeyedPriceAsync(StripeKeyedPriceRequest request, CancellationToken ct)
    {
        Calls.Enqueue("CreateKeyedPrice");
        Key(request.IdempotencyKey);
        var id = (string)_byKey.GetOrAdd("price:" + request.IdempotencyKey, _ =>
        {
            var made = Id("price");
            KeyedPrices.Enqueue((made, request));
            return made;
        });
        return Task.FromResult(id);
    }

    public Task<StripeSubscriptionInfo> ChangePriceAtRenewalAsync(string subscriptionId, string priceId, string? taxRateId,
        string idempotencyKey, CancellationToken ct)
    {
        Calls.Enqueue("ChangePriceAtRenewal");
        Key(idempotencyKey);
        var updated = (StripeSubscriptionInfo)_byKey.GetOrAdd("renewal:" + idempotencyKey, _ =>
        {
            RenewalPriceChanges.Enqueue((subscriptionId, priceId, idempotencyKey));
            var current = Subscriptions.TryGetValue(subscriptionId, out var s)
                ? s
                : new StripeSubscriptionInfo(subscriptionId, "cus_unknown", "active", null, null, null,
                    DateTime.UtcNow.AddDays(30), null, false, null, null);
            var next = current with { PriceId = priceId };
            Subscriptions[subscriptionId] = next;
            return next;
        });
        return Task.FromResult(updated);
    }
}
