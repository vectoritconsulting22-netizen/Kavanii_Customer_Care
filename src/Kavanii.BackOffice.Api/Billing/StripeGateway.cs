using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>Stripe.net implementation of <see cref="IStripeGateway"/>. Reads the secret key on every call.</summary>
public sealed class StripeGateway(IOptionsMonitor<StripeOptions> options, ILogger<StripeGateway> logger) : IStripeGateway
{
    public const string PracticeIdKey = "practice_id";

    /// <summary>On a Checkout session that uses a promotion code: the Back Office promotion, so its use is counted on completion.</summary>
    public const string PromotionIdKey = "promotion_id";
    public const string PlanCodeKey = "plan_code";
    public static readonly string[] PaymentMethodTypes = ["card", "au_becs_debit"];

    private StripeOptions Options => options.CurrentValue;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Options.SecretKey);

    private StripeClient Client()
    {
        if (!IsConfigured) throw new StripeGatewayException(BillingMessages.NotConnected);
        return new StripeClient(Options.SecretKey);
    }

    public StripeWebhookEvent ParseWebhook(string body, string? signatureHeader)
    {
        var secret = Options.WebhookSecret;
        if (string.IsNullOrWhiteSpace(secret))
            throw new StripeWebhookRejectedException("Stripe:WebhookSecret isn't set, so no event can be checked.");
        if (string.IsNullOrWhiteSpace(signatureHeader))
            throw new StripeWebhookRejectedException("The Stripe-Signature header is missing.");

        Event stripeEvent;
        try
        {
            // Events from a newer API version still carry the fields used here, so don't refuse them.
            stripeEvent = EventUtility.ConstructEvent(body, signatureHeader, secret, throwOnApiVersionMismatch: false);
        }
        catch (StripeException e)
        {
            throw new StripeWebhookRejectedException("The Stripe signature didn't match. " + e.Message);
        }
        catch (Exception)
        {
            // Anything else (bad JSON, missing fields) means the body isn't an event Stripe sent.
            throw new StripeWebhookRejectedException("The body isn't a Stripe event.");
        }

        return Normalise(stripeEvent);
    }

    /// <summary>Pure mapping from a Stripe.net event to what the Back Office acts on (no network).</summary>
    public static StripeWebhookEvent Normalise(Event e)
    {
        DateTime? created = e.Created == default ? null : DateTime.SpecifyKind(e.Created, DateTimeKind.Utc);
        switch (e.Data?.Object)
        {
            case Subscription s:
                var info = Map(s);
                return new StripeWebhookEvent(e.Id, e.Type, s.CustomerId, s.Id, info.PracticeId, info,
                    s.DefaultPaymentMethodId, created);
            case Session session:
                return new StripeWebhookEvent(e.Id, e.Type, session.CustomerId, session.SubscriptionId,
                    PracticeFrom(session.Metadata) ?? PracticeFrom(session.ClientReferenceId), null, Created: created,
                    PromotionId: session.Metadata is not null && session.Metadata.TryGetValue(PromotionIdKey, out var promotionId) &&
                                 Guid.TryParse(promotionId, out var promotion) ? promotion : null);
            case Invoice invoice:
                return new StripeWebhookEvent(e.Id, e.Type, invoice.CustomerId, invoice.SubscriptionId,
                    PracticeFrom(invoice.SubscriptionDetails?.Metadata) ?? PracticeFrom(invoice.Metadata), null,
                    Created: created, Invoice: MapInvoice(invoice));
            case Charge charge:
                return new StripeWebhookEvent(e.Id, e.Type, charge.CustomerId, null, PracticeFrom(charge.Metadata), null,
                    Created: created, Charge: MapCharge(charge));
            case CreditNote note:
                return new StripeWebhookEvent(e.Id, e.Type, note.CustomerId, null, PracticeFrom(note.Metadata), null,
                    Created: created, CreditNote: MapCreditNote(note));
            case Dispute dispute:
                return new StripeWebhookEvent(e.Id, e.Type, null, null, PracticeFrom(dispute.Metadata), null,
                    Created: created, Dispute: MapDispute(dispute));
            default:
                return new StripeWebhookEvent(e.Id, e.Type, null, null, null, null, Created: created);
        }
    }

    /// <summary>
    /// The subscription's plan item: the one whose price names a plan, else the first that isn't an add-on (an extra
    /// location), else the first.
    /// </summary>
    public static SubscriptionItem? PlanItem(Subscription s)
    {
        var items = s.Items?.Data ?? [];
        return items.FirstOrDefault(i => i.Price?.Metadata?.ContainsKey(PlanCodeKey) == true)
               ?? items.FirstOrDefault(i => i.Price?.Metadata?.ContainsKey(AddOnCodeKey) != true)
               ?? items.FirstOrDefault();
    }

    public static StripeSubscriptionInfo Map(Subscription s)
    {
        var item = PlanItem(s);
        var price = item?.Price;
        string? planCode = null;
        price?.Metadata?.TryGetValue(PlanCodeKey, out planCode);
        return new StripeSubscriptionInfo(
            s.Id,
            s.CustomerId,
            s.Status,
            price?.Id,
            planCode,
            price?.Recurring?.Interval,
            s.CurrentPeriodEnd == default ? null : DateTime.SpecifyKind(s.CurrentPeriodEnd, DateTimeKind.Utc),
            s.TrialEnd is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : null,
            s.CancelAtPeriodEnd,
            s.DefaultPaymentMethodId,
            PracticeFrom(s.Metadata));
    }

    private static Guid? PracticeFrom(IDictionary<string, string>? metadata) =>
        metadata is not null && metadata.TryGetValue(PracticeIdKey, out var value) ? PracticeFrom(value) : null;

    private static Guid? PracticeFrom(string? value) => Guid.TryParse(value, out var id) ? id : null;

    public async Task<string> CreateCustomerAsync(Guid practiceId, string practiceName, CancellationToken ct)
    {
        var customer = await Call(() => new CustomerService(Client()).CreateAsync(CustomerOptions(practiceId, practiceName),
            Idempotent($"customer-{practiceId}"), ct));
        return customer.Id;
    }

    public async Task UpdateCustomerDetailsAsync(string customerId, string? email, StripeCustomerAddress? address, CancellationToken ct)
    {
        if (email is null && address is null) return;
        await Call(() => new CustomerService(Client()).UpdateAsync(customerId, new CustomerUpdateOptions
        {
            Email = email,
            Address = address is null ? null : new AddressOptions
            {
                Line1 = address.Line1, Line2 = address.Line2, City = address.City, State = address.State,
                PostalCode = address.Postcode, Country = address.Country,
            },
        }, null, ct));
    }

    public async Task<string?> FindCustomerIdByEmailAsync(string email, CancellationToken ct)
    {
        var found = await Call(() => new CustomerService(Client()).ListAsync(new CustomerListOptions { Email = email.Trim(), Limit = 2 }, null, ct));
        return found.Data.Count == 1 ? found.Data[0].Id : null;
    }

    public static CustomerCreateOptions CustomerOptions(Guid practiceId, string practiceName) => new()
    {
        Name = practiceName,
        Metadata = new Dictionary<string, string> { [PracticeIdKey] = practiceId.ToString() },
    };

    public async Task<string> CreateCheckoutSessionAsync(CheckoutSessionRequest r, CancellationToken ct)
    {
        var session = await Call(() => new SessionService(Client()).CreateAsync(CheckoutOptions(r), null, ct));
        return session.Url;
    }

    /// <summary>Subscription mode, card or BECS direct debit, GST on the line, practice_id on everything.</summary>
    public static SessionCreateOptions CheckoutOptions(CheckoutSessionRequest r)
    {
        var metadata = new Dictionary<string, string> { [PracticeIdKey] = r.PracticeId.ToString() };
        var sessionMetadata = new Dictionary<string, string>(metadata);
        if (r.PromotionId is { } promotionId && r.PromotionCodeId is not null) sessionMetadata[PromotionIdKey] = promotionId.ToString();
        return new SessionCreateOptions
        {
            Mode = "subscription",
            Customer = r.CustomerId,
            ClientReferenceId = r.PracticeId.ToString(),
            PaymentMethodTypes = [.. PaymentMethodTypes],
            LineItems =
            [
                new SessionLineItemOptions
                {
                    Price = r.PriceId,
                    Quantity = 1,
                    TaxRates = r.TaxRateId is null ? null : [r.TaxRateId],
                },
            ],
            SubscriptionData = new SessionSubscriptionDataOptions
            {
                Metadata = new Dictionary<string, string>(metadata),
                TrialEnd = r.TrialEnd,
            },
            // One discount at most: a coupon already given to the practice, or the promotion code it typed.
            Discounts = r.CouponId is not null ? [new SessionDiscountOptions { Coupon = r.CouponId }]
                : r.PromotionCodeId is not null ? [new SessionDiscountOptions { PromotionCode = r.PromotionCodeId }]
                : null,
            Metadata = sessionMetadata,
            SuccessUrl = r.SuccessUrl,
            CancelUrl = r.CancelUrl,
            Locale = "en",
        };
    }

    public async Task<StripeSubscriptionInfo?> GetSubscriptionAsync(string subscriptionId, CancellationToken ct)
    {
        try
        {
            var s = await new SubscriptionService(Client()).GetAsync(subscriptionId, null, null, ct);
            return Map(s);
        }
        catch (StripeException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    public async Task<StripeSubscriptionInfo> ChangeSubscriptionPriceAsync(string subscriptionId, string priceId,
        string? taxRateId, CancellationToken ct, string? promotionCodeId = null)
    {
        var service = new SubscriptionService(Client());
        var current = await Call(() => service.GetAsync(subscriptionId, null, null, ct));
        var item = PlanItem(current)
                   ?? throw new StripeGatewayException("That Stripe subscription has no item to change.");
        var updated = await Call(() => service.UpdateAsync(subscriptionId, new SubscriptionUpdateOptions
        {
            Items =
            [
                new SubscriptionItemOptions
                {
                    Id = item.Id,
                    Price = priceId,
                    Quantity = 1,
                    TaxRates = taxRateId is null ? null : [taxRateId],
                },
            ],
            ProrationBehavior = "create_prorations",
            CancelAtPeriodEnd = false,
            PromotionCode = promotionCodeId,
        }, null, ct));
        return Map(updated);
    }

    public async Task<StripeSubscriptionInfo> SetCancelAtPeriodEndAsync(string subscriptionId, bool cancelAtPeriodEnd,
        CancellationToken ct, string? idempotencyKey = null)
    {
        var updated = await Call(() => new SubscriptionService(Client()).UpdateAsync(subscriptionId,
            new SubscriptionUpdateOptions { CancelAtPeriodEnd = cancelAtPeriodEnd },
            idempotencyKey is null ? null : Idempotent(idempotencyKey), ct));
        return Map(updated);
    }

    public async Task<StripeChangePreview> PreviewPlanChangeAsync(string subscriptionId, string priceId, string? taxRateId,
        CancellationToken ct)
    {
        var current = await Call(() => new SubscriptionService(Client()).GetAsync(subscriptionId, null, null, ct));
        var item = PlanItem(current) ?? throw new StripeGatewayException("That Stripe subscription has no item to change.");
        var upcoming = await Call(() => new InvoiceService(Client()).UpcomingAsync(new UpcomingInvoiceOptions
        {
            Customer = current.CustomerId,
            Subscription = subscriptionId,
            SubscriptionItems =
            [
                new InvoiceSubscriptionItemOptions
                {
                    Id = item.Id,
                    Price = priceId,
                    Quantity = 1,
                    TaxRates = taxRateId is null ? null : [taxRateId],
                },
            ],
            SubscriptionProrationBehavior = "create_prorations",
            SubscriptionProrationDate = DateTime.UtcNow,
        }, null, ct));
        return Preview(upcoming, current);
    }

    /// <summary>
    /// Pure mapping (no network): the proration lines are what the change costs (or credits) now; the rest of the
    /// upcoming invoice is the next renewal.
    /// </summary>
    public static StripeChangePreview Preview(Invoice upcoming, Subscription current)
    {
        var lines = upcoming.Lines?.Data ?? [];
        var proration = lines.Where(l => l.Proration).ToList();
        var exGst = proration.Sum(l => l.Amount);
        var gst = proration.Sum(l => l.TaxAmounts?.Sum(t => t.Amount) ?? 0);
        var renewal = lines.Where(l => !l.Proration).Sum(l => l.Amount + (l.TaxAmounts?.Sum(t => t.Amount) ?? 0));
        DateTime? renews = upcoming.NextPaymentAttempt is { } next ? Utc(next)
            : current.CurrentPeriodEnd == default ? null : Utc(current.CurrentPeriodEnd);
        return new StripeChangePreview(exGst, gst, exGst + gst, renewal, renews);
    }

    public async Task<string> CreatePortalSessionAsync(string customerId, string returnUrl, string? configurationId,
        CancellationToken ct)
    {
        var session = await Call(() => new Stripe.BillingPortal.SessionService(Client()).CreateAsync(
            new Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                ReturnUrl = returnUrl,
                Configuration = string.IsNullOrWhiteSpace(configurationId) ? null : configurationId,
            }, null, ct));
        return session.Url;
    }

    public async Task<IReadOnlyList<StripeInvoiceInfo>> ListInvoicesAsync(string customerId, int limit,
        CancellationToken ct)
    {
        var list = await Call(() => new InvoiceService(Client()).ListAsync(new InvoiceListOptions
        {
            Customer = customerId,
            Limit = limit,
        }, null, ct));
        return list.Data
            .Where(i => i.CustomerId == customerId)
            .Select(MapInvoice)
            .ToList();
    }

    public async Task<PaymentMethodInfo?> GetPaymentMethodAsync(string paymentMethodId, CancellationToken ct)
    {
        try
        {
            var pm = await new PaymentMethodService(Client()).GetAsync(paymentMethodId, null, null, ct);
            return Describe(pm);
        }
        catch (StripeException e)
        {
            logger.LogWarning("Couldn't read a Stripe payment method: {Message}", e.StripeError?.Message ?? e.Message);
            return null;
        }
    }

    public static PaymentMethodInfo? Describe(PaymentMethod pm) => pm.Type switch
    {
        "card" when pm.Card is not null =>
            new PaymentMethodInfo("card", $"{Brand(pm.Card.Brand)} ending {pm.Card.Last4}", pm.Card.ExpMonth > 0 ? (int)pm.Card.ExpMonth : null, pm.Card.ExpYear > 0 ? (int)pm.Card.ExpYear : null),
        "au_becs_debit" when pm.AuBecsDebit is not null =>
            new PaymentMethodInfo("au_becs_debit", $"Direct debit, account ending {pm.AuBecsDebit.Last4}"),
        _ => null,
    };

    private static string Brand(string? brand) => brand switch
    {
        "visa" => "Visa",
        "mastercard" => "Mastercard",
        "amex" => "American Express",
        null or "" => "Card",
        _ => char.ToUpperInvariant(brand[0]) + brand[1..],
    };

    public async Task<string> CreateCouponAsync(StripeCouponRequest r, CancellationToken ct)
    {
        var coupon = await Call(() => new CouponService(Client()).CreateAsync(new CouponCreateOptions
        {
            Name = r.Name.Length > 40 ? r.Name[..40] : r.Name,
            AmountOff = r.AmountOffCents,
            Currency = r.AmountOffCents is null ? null : "aud",
            PercentOff = r.PercentOff,
            Duration = "repeating",
            DurationInMonths = r.DurationInMonths,
        }, null, ct));
        return coupon.Id;
    }

    public Task ApplyCouponAsync(string subscriptionId, string couponId, CancellationToken ct) =>
        Call(() => new SubscriptionService(Client()).UpdateAsync(subscriptionId,
            new SubscriptionUpdateOptions { Coupon = couponId }, null, ct));

    public async Task<string> UpsertProductAsync(string? productId, string planCode, string name, CancellationToken ct)
    {
        var service = new ProductService(Client());
        if (productId is not null)
        {
            var updated = await Call(() => service.UpdateAsync(productId,
                new ProductUpdateOptions { Name = $"Kavanii, {name}", Active = true }, null, ct));
            return updated.Id;
        }

        var created = await Call(() => service.CreateAsync(new ProductCreateOptions
        {
            Name = $"Kavanii, {name}",
            Metadata = new Dictionary<string, string> { [PlanCodeKey] = planCode },
        }, Idempotent($"product-{planCode}"), ct));
        return created.Id;
    }

    public async Task<string> CreatePriceAsync(string productId, string planCode, string interval, long amountExGstCents,
        CancellationToken ct)
    {
        var price = await Call(() => new PriceService(Client()).CreateAsync(new PriceCreateOptions
        {
            Product = productId,
            Currency = "aud",
            UnitAmount = amountExGstCents,
            TaxBehavior = "exclusive",
            Recurring = new PriceRecurringOptions { Interval = interval },
            Nickname = $"{planCode} {(interval == BillingIntervals.Year ? "annual" : "monthly")}",
            Metadata = new Dictionary<string, string> { [PlanCodeKey] = planCode, ["interval"] = interval },
        }, null, ct));
        return price.Id;
    }

    public Task ArchivePriceAsync(string priceId, CancellationToken ct) =>
        Call(() => new PriceService(Client()).UpdateAsync(priceId, new PriceUpdateOptions { Active = false }, null, ct));

    public async Task<string> CreateGstTaxRateAsync(CancellationToken ct)
    {
        var rate = await Call(() => new TaxRateService(Client()).CreateAsync(new TaxRateCreateOptions
        {
            DisplayName = "GST",
            Description = "Australian GST",
            Percentage = 10m,
            Inclusive = false,
            Country = "AU",
            Jurisdiction = "AU",
            TaxType = "gst",
        }, Idempotent("gst-tax-rate"), ct));
        return rate.Id;
    }

    // ---------- Pricing: promotions and add-ons ----------

    public const string AddOnCodeKey = "addon_code";

    public async Task<string> CreatePromotionCouponAsync(StripePromotionCouponRequest r, CancellationToken ct)
    {
        var coupon = await Call(() => new CouponService(Client()).CreateAsync(PromotionCouponOptions(r), null, ct));
        return coupon.Id;
    }

    public static CouponCreateOptions PromotionCouponOptions(StripePromotionCouponRequest r) => new()
    {
        Name = r.Name.Length > 40 ? r.Name[..40] : r.Name,
        PercentOff = r.PercentOff,
        AmountOff = r.AmountOffCents,
        Currency = r.AmountOffCents is null ? null : "aud",
        Duration = r.Duration,
        DurationInMonths = r.Duration == "repeating" ? r.DurationInMonths : null,
        AppliesTo = r.ProductIds is { Count: > 0 } ids ? new CouponAppliesToOptions { Products = [.. ids] } : null,
        Metadata = new Dictionary<string, string>(r.Metadata),
    };

    public async Task<string> CreatePromotionCodeAsync(StripePromotionCodeRequest r, CancellationToken ct)
    {
        var code = await Call(() => new PromotionCodeService(Client()).CreateAsync(new PromotionCodeCreateOptions
        {
            Coupon = r.CouponId,
            Code = r.Code,
            Active = true,
            MaxRedemptions = r.MaxRedemptions,
            ExpiresAt = r.ExpiresAt,
            Restrictions = r.FirstTimeOnly ? new PromotionCodeRestrictionsOptions { FirstTimeTransaction = true } : null,
            Metadata = new Dictionary<string, string>(r.Metadata),
        }, null, ct));
        return code.Id;
    }

    public Task DeactivatePromotionCodeAsync(string promotionCodeId, CancellationToken ct) =>
        Call(() => new PromotionCodeService(Client()).UpdateAsync(promotionCodeId,
            new PromotionCodeUpdateOptions { Active = false }, null, ct));

    public async Task<string> UpsertAddOnProductAsync(string? productId, string addOnCode, string name,
        CancellationToken ct)
    {
        var service = new ProductService(Client());
        if (productId is not null)
        {
            var updated = await Call(() => service.UpdateAsync(productId,
                new ProductUpdateOptions { Name = $"Kavanii, {name}", Active = true }, null, ct));
            return updated.Id;
        }

        var created = await Call(() => service.CreateAsync(new ProductCreateOptions
        {
            Name = $"Kavanii, {name}",
            Metadata = new Dictionary<string, string> { [AddOnCodeKey] = addOnCode },
        }, Idempotent($"addon-product-{addOnCode}"), ct));
        return created.Id;
    }

    public async Task<string> CreateAddOnPriceAsync(string productId, string addOnCode, long amountExGstCents,
        bool recurring, CancellationToken ct)
    {
        var price = await Call(() => new PriceService(Client()).CreateAsync(new PriceCreateOptions
        {
            Product = productId,
            Currency = "aud",
            UnitAmount = amountExGstCents,
            TaxBehavior = "exclusive",
            Recurring = recurring ? new PriceRecurringOptions { Interval = BillingIntervals.Month } : null,
            Nickname = $"{addOnCode} {(recurring ? "monthly" : "one-off")}",
            Metadata = new Dictionary<string, string> { [AddOnCodeKey] = addOnCode },
        }, null, ct));
        return price.Id;
    }

    // ---------- Money operations (Phase 2) ----------

    public const string KindKey = "kind";
    public const string MoneyRequestKey = "money_request_id";

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? value) => value is { } v && v != default ? Utc(v) : null;

    /// <summary>Pure mapping from a Stripe.net invoice to the mirror's shape (no network).</summary>
    public static StripeInvoiceInfo MapInvoice(Invoice i)
    {
        string? kind = null;
        i.Metadata?.TryGetValue(KindKey, out kind);
        var tax = i.Tax ?? 0;
        var exGst = i.TotalExcludingTax ?? i.Total - tax;
        var description = i.Description ?? i.Lines?.Data?.FirstOrDefault()?.Description;
        // The billing period is the plan line's (a renewal's line covers the coming period); otherwise the first line's.
        var periodLine = i.Lines?.Data?.FirstOrDefault(l => !l.Proration) ?? i.Lines?.Data?.FirstOrDefault();
        return new StripeInvoiceInfo(i.Id, i.Number, Utc(i.EffectiveAt ?? i.Created), i.Total, i.Status ?? "draft",
            i.InvoicePdf, i.HostedInvoiceUrl, i.CustomerId,
            exGst, tax, i.AmountPaid, i.AmountRemaining, Utc(i.DueDate), Utc(i.StatusTransitions?.PaidAt),
            (int)i.AttemptCount, Utc(i.NextPaymentAttempt), i.ChargeId, i.PaymentIntentId, i.SubscriptionId, kind,
            i.BillingReason, description is { Length: > 500 } d ? d[..500] : description,
            Utc(periodLine?.Period?.Start), Utc(periodLine?.Period?.End));
    }

    public static StripeRefundInfo MapRefund(Refund r)
    {
        string? requestId = null;
        r.Metadata?.TryGetValue(MoneyRequestKey, out requestId);
        return new StripeRefundInfo(r.Id, r.ChargeId, r.PaymentIntentId, r.Amount, r.Status ?? "pending", r.Reason,
            Utc(r.Created), requestId);
    }

    public static StripeChargeInfo MapCharge(Charge c) => new(c.Id, c.CustomerId, c.PaymentIntentId, c.InvoiceId,
        c.Amount, c.AmountRefunded, c.Refunds?.Data?.Select(MapRefund).ToList() ?? []);

    public static StripeCreditNoteInfo MapCreditNote(CreditNote n)
    {
        string? requestId = null;
        n.Metadata?.TryGetValue(MoneyRequestKey, out requestId);
        var mode = n.Type == "pre_payment" ? CreditNoteModes.Reduce
            : !string.IsNullOrEmpty(n.RefundId) ? CreditNoteModes.Refund
            : CreditNoteModes.Credit;
        return new StripeCreditNoteInfo(n.Id, n.Number, n.InvoiceId, n.CustomerId, n.Total, n.Status ?? "issued", mode,
            n.Memo, n.RefundId, Utc(n.Created), requestId);
    }

    public static StripeDisputeInfo MapDispute(Dispute d) => new(d.Id, d.ChargeId, d.PaymentIntentId, d.Amount,
        d.Reason ?? "general", d.Status ?? "needs_response", Utc(d.EvidenceDetails?.DueBy), Utc(d.Created));

    public async Task<StripeRefundInfo> CreateRefundAsync(StripeRefundRequest r, CancellationToken ct)
    {
        var refund = await Call(() => new RefundService(Client()).CreateAsync(RefundOptions(r), Idempotent(r.IdempotencyKey), ct));
        return MapRefund(refund);
    }

    /// <summary>By payment intent when known (it covers BECS too), else by charge. The staff reason goes in metadata.</summary>
    public static RefundCreateOptions RefundOptions(StripeRefundRequest r) => new()
    {
        PaymentIntent = r.PaymentIntentId,
        Charge = r.PaymentIntentId is null ? r.ChargeId : null,
        Amount = r.AmountCents,
        Reason = "requested_by_customer",
        Metadata = Metadata(r.Metadata, ("reason", r.Reason)),
    };

    public async Task<StripeCreditNoteInfo> CreateCreditNoteAsync(StripeCreditNoteRequest r, CancellationToken ct)
    {
        var note = await Call(() => new CreditNoteService(Client()).CreateAsync(CreditNoteOptions(r), Idempotent(r.IdempotencyKey), ct));
        return MapCreditNote(note);
    }

    /// <summary>
    /// The whole amount (including GST) as one credit: off what's owed on an open invoice, or for a paid one into the
    /// customer's balance (credit) or back to how they paid (refund).
    /// </summary>
    public static CreditNoteCreateOptions CreditNoteOptions(StripeCreditNoteRequest r) => new()
    {
        Invoice = r.InvoiceId,
        Amount = r.AmountCents,
        CreditAmount = r.Mode == CreditNoteModes.Credit ? r.AmountCents : null,
        RefundAmount = r.Mode == CreditNoteModes.Refund ? r.AmountCents : null,
        Memo = r.Memo.Length > 500 ? r.Memo[..500] : r.Memo,
        Metadata = Metadata(r.Metadata),
    };

    public async Task<StripeOneOffChargeResult> CreateOneOffChargeAsync(StripeOneOffChargeRequest r, CancellationToken ct)
    {
        var invoices = new InvoiceService(Client());
        var metadata = Metadata(r.Metadata, (KindKey, InvoiceKinds.OneOff));
        // The invoice first, then its one line, so no other pending item is swept onto it.
        var invoice = await Call(() => invoices.CreateAsync(new InvoiceCreateOptions
        {
            Customer = r.CustomerId,
            CollectionMethod = r.ChargeNow ? "charge_automatically" : "send_invoice",
            DaysUntilDue = r.ChargeNow ? null : r.DaysUntilDue,
            PendingInvoiceItemsBehavior = "exclude",
            AutoAdvance = false,
            Currency = "aud",
            Description = r.Description,
            Metadata = metadata,
        }, Idempotent(r.IdempotencyKey + "-invoice"), ct));

        await Call(() => new InvoiceItemService(Client()).CreateAsync(new InvoiceItemCreateOptions
        {
            Customer = r.CustomerId,
            Invoice = invoice.Id,
            Amount = r.AmountExGstCents,
            Currency = "aud",
            Description = r.Description,
            TaxBehavior = "exclusive",
            TaxRates = r.TaxRateId is null ? null : [r.TaxRateId],
            Metadata = new Dictionary<string, string>(metadata),
        }, Idempotent(r.IdempotencyKey + "-item"), ct));

        var finalised = await Call(() => invoices.FinalizeInvoiceAsync(invoice.Id,
            new InvoiceFinalizeOptions { AutoAdvance = !r.ChargeNow }, Idempotent(r.IdempotencyKey + "-finalise"), ct));

        if (!r.ChargeNow)
        {
            var sent = await Call(() => invoices.SendInvoiceAsync(finalised.Id, null, Idempotent(r.IdempotencyKey + "-send"), ct));
            return new StripeOneOffChargeResult(MapInvoice(sent), null);
        }

        try
        {
            var paid = await invoices.PayAsync(finalised.Id, null, Idempotent(r.IdempotencyKey + "-pay"), ct);
            return new StripeOneOffChargeResult(MapInvoice(paid), null);
        }
        catch (StripeException e) when (e.StripeError?.Type == "card_error" || e.HttpStatusCode == System.Net.HttpStatusCode.PaymentRequired)
        {
            // The invoice is made and open; Stripe retries it on its schedule.
            logger.LogWarning("A one-off charge was refused: {Message}", e.StripeError?.Message ?? e.Message);
            var current = await Call(() => invoices.GetAsync(finalised.Id, null, null, ct));
            return new StripeOneOffChargeResult(MapInvoice(current), e.StripeError?.Message ?? "The payment was refused.");
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    // ---------- Cards and subscriptions made inside Kavanii ----------

    public async Task<StripeSetupIntentInfo> CreateSetupIntentAsync(string customerId, Guid practiceId, string idempotencyKey,
        CancellationToken ct)
    {
        var intent = await Call(() => new SetupIntentService(Client()).CreateAsync(new SetupIntentCreateOptions
        {
            Customer = customerId,
            PaymentMethodTypes = ["card"],
            Usage = "off_session",
            Metadata = new Dictionary<string, string> { [PracticeIdKey] = practiceId.ToString() },
        }, Idempotent(idempotencyKey), ct));
        return new StripeSetupIntentInfo(intent.Id, intent.ClientSecret);
    }

    public async Task<IReadOnlyList<StripeSavedMethod>> ListPaymentMethodsAsync(string customerId, CancellationToken ct)
    {
        var service = new PaymentMethodService(Client());
        var found = new List<StripeSavedMethod>();
        foreach (var type in PaymentMethodTypes)
        {
            var list = await Call(() => service.ListAsync(new PaymentMethodListOptions { Customer = customerId, Type = type, Limit = 20 },
                null, ct));
            found.AddRange(list.Data.Where(pm => pm.CustomerId == customerId).Select(MapSaved).OfType<StripeSavedMethod>());
        }
        return found;
    }

    /// <summary>Pure mapping (no network).</summary>
    public static StripeSavedMethod? MapSaved(PaymentMethod pm) => pm.Type switch
    {
        "card" when pm.Card is not null => new StripeSavedMethod(pm.Id, "card", Brand(pm.Card.Brand), pm.Card.Last4 ?? "",
            pm.Card.ExpMonth > 0 ? (int)pm.Card.ExpMonth : null, pm.Card.ExpYear > 0 ? (int)pm.Card.ExpYear : null),
        "au_becs_debit" when pm.AuBecsDebit is not null => new StripeSavedMethod(pm.Id, "au_becs_debit", "Direct debit",
            pm.AuBecsDebit.Last4 ?? "", null, null),
        _ => null,
    };

    public async Task<string?> GetDefaultPaymentMethodIdAsync(string customerId, CancellationToken ct)
    {
        var customer = await Call(() => new CustomerService(Client()).GetAsync(customerId, null, null, ct));
        return customer.InvoiceSettings?.DefaultPaymentMethodId;
    }

    public async Task SetDefaultPaymentMethodAsync(string customerId, string? subscriptionId, string paymentMethodId, CancellationToken ct)
    {
        await Call(() => new CustomerService(Client()).UpdateAsync(customerId, new CustomerUpdateOptions
        {
            InvoiceSettings = new CustomerInvoiceSettingsOptions { DefaultPaymentMethod = paymentMethodId },
        }, null, ct));
        if (subscriptionId is not null)
            await Call(() => new SubscriptionService(Client()).UpdateAsync(subscriptionId,
                new SubscriptionUpdateOptions { DefaultPaymentMethod = paymentMethodId }, null, ct));
    }

    public async Task DetachPaymentMethodAsync(string paymentMethodId, CancellationToken ct) =>
        await Call(() => new PaymentMethodService(Client()).DetachAsync(paymentMethodId, null, null, ct));

    public async Task<StripePaymentOutcome> CreateSubscriptionAsync(StripeNewSubscriptionRequest r, CancellationToken ct)
    {
        var metadata = new Dictionary<string, string> { [PracticeIdKey] = r.PracticeId.ToString() };
        var created = await Call(() => new SubscriptionService(Client()).CreateAsync(new SubscriptionCreateOptions
        {
            Customer = r.CustomerId,
            Items = [new SubscriptionItemOptions { Price = r.PriceId, Quantity = 1, TaxRates = r.TaxRateId is null ? null : [r.TaxRateId] }],
            TrialEnd = r.TrialEnd,
            DefaultPaymentMethod = r.PaymentMethodId,
            Coupon = r.CouponId,
            PromotionCode = r.CouponId is null ? r.PromotionCodeId : null,
            // Paid now: wait for the bank (3D Secure) instead of failing; the page finishes it with the client secret.
            PaymentBehavior = r.TrialEnd is null ? "default_incomplete" : null,
            PaymentSettings = new SubscriptionPaymentSettingsOptions { SaveDefaultPaymentMethod = "on_subscription" },
            Metadata = metadata,
            Expand = ["latest_invoice.payment_intent"],
        }, Idempotent(r.IdempotencyKey), ct));
        return Outcome(created);
    }

    public async Task<StripePaymentOutcome> UpgradeNowAsync(string subscriptionId, string priceId, string? taxRateId,
        string? promotionCodeId, string idempotencyKey, CancellationToken ct)
    {
        var service = new SubscriptionService(Client());
        var current = await Call(() => service.GetAsync(subscriptionId, null, null, ct));
        var item = PlanItem(current) ?? throw new StripeGatewayException("That Stripe subscription has no item to change.");
        var updated = await Call(() => service.UpdateAsync(subscriptionId, new SubscriptionUpdateOptions
        {
            Items = [new SubscriptionItemOptions { Id = item.Id, Price = priceId, Quantity = 1, TaxRates = taxRateId is null ? null : [taxRateId] }],
            ProrationBehavior = "always_invoice",
            PaymentBehavior = promotionCodeId is null ? "pending_if_incomplete" : "error_if_incomplete",
            PromotionCode = promotionCodeId,
            CancelAtPeriodEnd = promotionCodeId is null ? null : false,
            Expand = ["latest_invoice.payment_intent"],
        }, Idempotent(idempotencyKey), ct));
        var outcome = Outcome(updated);
        if (outcome.Payment == "failed" && outcome.InvoiceId is { } invoiceId)
        {
            // The change was never made; don't leave its invoice open for Stripe to retry.
            try
            {
                await new InvoiceService(Client()).VoidInvoiceAsync(invoiceId, null, null, ct);
            }
            catch (StripeException)
            {
            }
        }
        return outcome;
    }

    public async Task<StripeScheduleInfo> ScheduleChangeAtRenewalAsync(string subscriptionId, string priceId, string? taxRateId,
        string idempotencyKey, CancellationToken ct)
    {
        var current = await Call(() => new SubscriptionService(Client()).GetAsync(subscriptionId, null, null, ct));
        var item = PlanItem(current) ?? throw new StripeGatewayException("That Stripe subscription has no item to change.");
        var schedules = new SubscriptionScheduleService(Client());
        var schedule = current.ScheduleId is { Length: > 0 } existing
            ? await Call(() => schedules.GetAsync(existing, null, null, ct))
            : await Call(() => schedules.CreateAsync(new SubscriptionScheduleCreateOptions { FromSubscription = subscriptionId },
                Idempotent(idempotencyKey + "-create"), ct));
        var now = schedule.CurrentPhase ?? throw new StripeGatewayException("That Stripe subscription has no current period.");
        List<string>? Tax(List<string>? phaseRates) => taxRateId is null ? phaseRates : [taxRateId];
        var updated = await Call(() => schedules.UpdateAsync(schedule.Id, new SubscriptionScheduleUpdateOptions
        {
            EndBehavior = "release",
            Phases =
            [
                new SubscriptionSchedulePhaseOptions
                {
                    StartDate = now.StartDate,
                    EndDate = now.EndDate,
                    Items = [new SubscriptionSchedulePhaseItemOptions { Price = item.Price.Id, Quantity = 1, TaxRates = Tax(item.TaxRates?.Select(t => t.Id).ToList()) }],
                    ProrationBehavior = "none",
                },
                new SubscriptionSchedulePhaseOptions
                {
                    Items = [new SubscriptionSchedulePhaseItemOptions { Price = priceId, Quantity = 1, TaxRates = Tax(null) }],
                    Iterations = 1,
                    ProrationBehavior = "none",
                },
            ],
        }, Idempotent(idempotencyKey), ct));
        return new StripeScheduleInfo(updated.Id, Utc(now.EndDate) ?? throw new StripeGatewayException("That Stripe subscription has no end to its period."));
    }

    public async Task<StripePaymentOutcome> PayInvoiceAsync(string invoiceId, string? paymentMethodId, string idempotencyKey,
        CancellationToken ct)
    {
        var service = new InvoiceService(Client());
        try
        {
            var paid = await service.PayAsync(invoiceId, new InvoicePayOptions { PaymentMethod = paymentMethodId },
                Idempotent(idempotencyKey), ct);
            return new StripePaymentOutcome(null, paid.Status == "paid" ? "paid" : "failed", InvoiceId: paid.Id,
                PaymentError: paid.Status == "paid" ? null : "The payment didn't go through.", AmountPaid: paid.AmountPaid);
        }
        catch (StripeException e) when (e.StripeError?.Code == "invoice_payment_intent_requires_action")
        {
            var invoice = await Call(() => service.GetAsync(invoiceId, new InvoiceGetOptions { Expand = ["payment_intent"] }, null, ct));
            return new StripePaymentOutcome(null, "requires_action", invoice.PaymentIntent?.ClientSecret, invoice.Id);
        }
        catch (StripeException e) when (e.StripeError?.Type == "card_error" || e.HttpStatusCode == System.Net.HttpStatusCode.PaymentRequired)
        {
            return new StripePaymentOutcome(null, "failed", InvoiceId: invoiceId,
                PaymentError: e.StripeError?.Message ?? "The card was declined.");
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    public async Task ReleaseScheduleAsync(string scheduleId, CancellationToken ct)
    {
        try
        {
            await new SubscriptionScheduleService(Client()).ReleaseAsync(scheduleId, new SubscriptionScheduleReleaseOptions { PreserveCancelDate = true }, null, ct);
        }
        catch (StripeException e) when (e.StripeError?.Code == "resource_missing" || (e.Message ?? "").Contains("released", StringComparison.OrdinalIgnoreCase)
                                        || (e.Message ?? "").Contains("canceled", StringComparison.OrdinalIgnoreCase))
        {
            // Already let go (it ran, or was dropped in Stripe): nothing left to release.
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    /// <summary>Pure mapping (no network): what the subscription's latest invoice needs from the person, if anything.</summary>
    public static StripePaymentOutcome Outcome(Subscription s)
    {
        var info = Map(s);
        var invoice = s.LatestInvoice;
        var intent = invoice?.PaymentIntent;
        if (invoice is null || invoice.AmountDue <= 0 || s.Status == "trialing")
            return new StripePaymentOutcome(info, "none", InvoiceId: invoice?.Id);
        if (invoice.Status == "paid" || intent?.Status == "succeeded")
            return new StripePaymentOutcome(info, "paid", InvoiceId: invoice.Id, AmountPaid: invoice.AmountPaid);
        if (intent?.Status is "requires_action" or "requires_confirmation")
            return new StripePaymentOutcome(info, "requires_action", intent.ClientSecret, invoice.Id);
        return new StripePaymentOutcome(info, "failed", null, invoice.Id,
            intent?.LastPaymentError?.Message ?? "The card was declined.");
    }

    public async Task<StripeInvoiceDetail?> GetInvoiceDetailAsync(string invoiceId, CancellationToken ct)
    {
        try
        {
            var invoice = await new InvoiceService(Client()).GetAsync(invoiceId,
                new InvoiceGetOptions { Expand = ["charge"] }, null, ct);
            return MapInvoiceDetail(invoice);
        }
        catch (StripeException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    /// <summary>Pure mapping (no network): lines ex GST, the discount, and the card or account that paid.</summary>
    public static StripeInvoiceDetail MapInvoiceDetail(Invoice i)
    {
        var lines = (i.Lines?.Data ?? []).Select(l => new StripeInvoiceLine(
            l.Description ?? "", l.Quantity ?? 1, l.Price?.UnitAmount, l.Amount,
            Utc(l.Period?.Start), Utc(l.Period?.End), l.Proration)).ToList();
        var discount = i.TotalDiscountAmounts?.Sum(d => d.Amount) ?? 0;
        var details = i.Charge?.PaymentMethodDetails;
        string? paidWith = details?.Card is { } card ? $"{Brand(card.Brand)} ending {card.Last4}"
            : details?.AuBecsDebit is { } becs ? $"Direct debit, account ending {becs.Last4}"
            : null;
        return new StripeInvoiceDetail(MapInvoice(i), lines, discount, paidWith);
    }

    public async Task<StripeInvoiceInfo?> GetInvoiceAsync(string invoiceId, CancellationToken ct)
    {
        try
        {
            return MapInvoice(await new InvoiceService(Client()).GetAsync(invoiceId, null, null, ct));
        }
        catch (StripeException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    public async Task<StripeDisputeInfo?> GetDisputeAsync(string disputeId, CancellationToken ct)
    {
        try
        {
            return MapDispute(await new DisputeService(Client()).GetAsync(disputeId, null, null, ct));
        }
        catch (StripeException e) when (e.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
    }

    public async Task<string> CreateDiscountCouponAsync(StripeCouponRequest r, string idempotencyKey, CancellationToken ct)
    {
        var coupon = await Call(() => new CouponService(Client()).CreateAsync(new CouponCreateOptions
        {
            Name = r.Name.Length > 40 ? r.Name[..40] : r.Name,
            AmountOff = r.AmountOffCents,
            Currency = r.AmountOffCents is null ? null : "aud",
            PercentOff = r.PercentOff,
            Duration = r.Duration,
            DurationInMonths = r.Duration == StripeCouponDurations.Repeating ? r.DurationInMonths : null,
        }, Idempotent(idempotencyKey), ct));
        return coupon.Id;
    }

    public Task RemoveSubscriptionDiscountAsync(string subscriptionId, CancellationToken ct) =>
        Call(() => new DiscountService(Client()).DeleteSubscriptionDiscountAsync(subscriptionId, null, ct));

    public Task ApplyDiscountCouponAsync(string subscriptionId, string couponId, string idempotencyKey, CancellationToken ct) =>
        Call(() => new SubscriptionService(Client()).UpdateAsync(subscriptionId,
            new SubscriptionUpdateOptions { Coupon = couponId }, Idempotent(idempotencyKey), ct));

    // ---------- Pricing and features (Phase 3) ----------

    public async Task<string> CreateKeyedPriceAsync(StripeKeyedPriceRequest r, CancellationToken ct)
    {
        var price = await Call(() => new PriceService(Client()).CreateAsync(new PriceCreateOptions
        {
            Product = r.ProductId,
            Currency = "aud",
            UnitAmount = r.AmountExGstCents,
            TaxBehavior = "exclusive",
            Recurring = new PriceRecurringOptions { Interval = r.Interval },
            Nickname = r.Nickname,
            Metadata = new Dictionary<string, string>(r.Metadata),
        }, Idempotent(r.IdempotencyKey), ct));
        return price.Id;
    }

    public async Task<StripeSubscriptionInfo> ChangePriceAtRenewalAsync(string subscriptionId, string priceId,
        string? taxRateId, string idempotencyKey, CancellationToken ct)
    {
        var service = new SubscriptionService(Client());
        var current = await Call(() => service.GetAsync(subscriptionId, null, null, ct));
        var item = PlanItem(current)
                   ?? throw new StripeGatewayException("That Stripe subscription has no item to change.");
        var updated = await Call(() => service.UpdateAsync(subscriptionId, new SubscriptionUpdateOptions
        {
            Items =
            [
                new SubscriptionItemOptions
                {
                    Id = item.Id,
                    Price = priceId,
                    Quantity = item.Quantity <= 0 ? 1 : item.Quantity,
                    TaxRates = taxRateId is null ? null : [taxRateId],
                },
            ],
            // No proration: the period already paid for is untouched; the next renewal is at the new price.
            ProrationBehavior = "none",
        }, Idempotent(idempotencyKey), ct));
        return Map(updated);
    }

    private static Dictionary<string, string> Metadata(IReadOnlyDictionary<string, string> values,
        params (string Key, string Value)[] extra)
    {
        var result = new Dictionary<string, string>(values);
        // Stripe keeps metadata values to 500 characters.
        foreach (var (k, v) in extra) result[k] = v.Length > 500 ? v[..500] : v;
        return result;
    }

    public static RequestOptions Idempotent(string key) => new() { IdempotencyKey = "kbo-" + key };

    private async Task<T> Call<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (StripeException e)
        {
            throw Plain(e);
        }
        catch (HttpRequestException e)
        {
            throw new StripeGatewayException("Couldn't reach Stripe. Try again in a minute.", e);
        }
    }

    private StripeGatewayException Plain(StripeException e)
    {
        logger.LogWarning("Stripe refused a call: {Type} {Message}", e.StripeError?.Type, e.StripeError?.Message ?? e.Message);
        var detail = e.StripeError?.Message;
        return new StripeGatewayException(
            string.IsNullOrWhiteSpace(detail) ? "Stripe refused the request." : $"Stripe refused the request: {detail}", e);
    }
}

public static class BillingMessages
{
    public const string NotConnected = "Billing isn't connected to Stripe on this server.";
}
