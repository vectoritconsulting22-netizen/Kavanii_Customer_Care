using Microsoft.Extensions.Options;
using Stripe;
using Stripe.Checkout;

namespace Kavanii.BackOffice.Api.Billing;

/// <summary>Stripe.net implementation of <see cref="IStripeGateway"/>. Reads the secret key on every call.</summary>
public sealed class StripeGateway(IOptionsMonitor<StripeOptions> options, ILogger<StripeGateway> logger) : IStripeGateway
{
    public const string PracticeIdKey = "practice_id";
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
                    PracticeFrom(session.Metadata) ?? PracticeFrom(session.ClientReferenceId), null, Created: created);
            case Invoice invoice:
                return new StripeWebhookEvent(e.Id, e.Type, invoice.CustomerId, invoice.SubscriptionId,
                    PracticeFrom(invoice.SubscriptionDetails?.Metadata), null, Created: created);
            default:
                return new StripeWebhookEvent(e.Id, e.Type, null, null, null, null, Created: created);
        }
    }

    public static StripeSubscriptionInfo Map(Subscription s)
    {
        var item = s.Items?.Data?.FirstOrDefault();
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
            Discounts = r.CouponId is null ? null : [new SessionDiscountOptions { Coupon = r.CouponId }],
            Metadata = metadata,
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
        string? taxRateId, CancellationToken ct)
    {
        var service = new SubscriptionService(Client());
        var current = await Call(() => service.GetAsync(subscriptionId, null, null, ct));
        var item = current.Items.Data.FirstOrDefault()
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
        }, null, ct));
        return Map(updated);
    }

    public async Task<StripeSubscriptionInfo> SetCancelAtPeriodEndAsync(string subscriptionId, bool cancelAtPeriodEnd,
        CancellationToken ct)
    {
        var updated = await Call(() => new SubscriptionService(Client()).UpdateAsync(subscriptionId,
            new SubscriptionUpdateOptions { CancelAtPeriodEnd = cancelAtPeriodEnd }, null, ct));
        return Map(updated);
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
            .Select(i => new StripeInvoiceInfo(i.Id, i.Number, DateTime.SpecifyKind(i.Created, DateTimeKind.Utc),
                i.Total, i.Status ?? "draft", i.InvoicePdf, i.HostedInvoiceUrl, i.CustomerId))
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
            new PaymentMethodInfo("card", $"{Brand(pm.Card.Brand)} ending {pm.Card.Last4}"),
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

    private static RequestOptions Idempotent(string key) => new() { IdempotencyKey = "kbo-" + key };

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
