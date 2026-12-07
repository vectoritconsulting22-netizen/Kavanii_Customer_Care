using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Billing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Tests;

public sealed class BillingMathTests
{
    private static Plan Plan(string code) => Api.Billing.Plan.Seed.Single(p => p.Code == code);

    [Fact]
    public void The_five_plans_are_seeded_with_annual_at_ten_times_monthly()
    {
        var seed = Api.Billing.Plan.Seed;
        Assert.Equal(["KAV101", "KAV102", "KAV105", "KAV106", "KAV107"], seed.Select(p => p.Code).ToArray());
        Assert.Equal([1, 5, 8, 12, 15], seed.Select(p => p.Practitioners).ToArray());
        Assert.Equal([4000L, 8500, 13000, 17500, 26500], seed.Select(p => p.MonthlyExGstCents).ToArray());
        Assert.All(seed, p => Assert.Equal(p.MonthlyExGstCents * 10, p.AnnualExGstCents));
        Assert.Equal("Up to 5 practitioners", Plan("KAV102").Name);
        Assert.All(seed, p => Assert.True(p.Active));
    }

    [Theory]
    [InlineData(8500, 850, 9350)]
    [InlineData(4000, 400, 4400)]
    [InlineData(265000, 26500, 291500)]
    [InlineData(4005, 401, 4406)]   // 400.5 rounds up
    [InlineData(4004, 400, 4404)]
    [InlineData(7083, 708, 7791)]
    public void Gst_is_ten_percent_rounded_to_the_cent(long exGst, long gst, long incGst)
    {
        Assert.Equal(gst, BillingMath.Gst(exGst));
        Assert.Equal(incGst, BillingMath.IncGst(exGst));
    }

    [Fact]
    public void Mrr_is_the_monthly_price_or_annual_divided_by_twelve_for_paying_accounts_only()
    {
        var now = DateTime.UtcNow;
        var monthly = new BillingAccount { Status = BillingStatuses.Active, Interval = "month" };
        var annual = new BillingAccount { Status = BillingStatuses.Active, Interval = "year" };
        var pastDue = new BillingAccount { Status = BillingStatuses.PastDue, Interval = "month" };
        var trial = new BillingAccount { Status = BillingStatuses.Trial, Interval = "month" };
        var cancelled = new BillingAccount { Status = BillingStatuses.Cancelled, Interval = "month" };

        Assert.Equal(8500m, BillingMath.MrrCents(monthly, Plan("KAV102"), now));
        Assert.Equal(85000m / 12m, BillingMath.MrrCents(annual, Plan("KAV102"), now));
        Assert.Equal(7083, BillingMath.RoundCents(BillingMath.MrrCents(annual, Plan("KAV102"), now)));
        Assert.Equal(3333, BillingMath.RoundCents(BillingMath.MrrCents(annual, Plan("KAV101"), now)));
        Assert.Equal(8500m, BillingMath.MrrCents(pastDue, Plan("KAV102"), now));
        Assert.Equal(0m, BillingMath.MrrCents(trial, Plan("KAV102"), now));
        Assert.Equal(0m, BillingMath.MrrCents(cancelled, Plan("KAV102"), now));
        Assert.Equal(0m, BillingMath.MrrCents(monthly, null, now));
    }

    [Fact]
    public void A_legacy_price_lowers_mrr_and_the_next_payment_until_it_ends()
    {
        var now = DateTime.UtcNow;
        var account = new BillingAccount
        {
            Status = BillingStatuses.Active, Interval = "month", CurrentPeriodEndUtc = now.AddDays(10),
            LegacyAmountOffCents = 1500, LegacyPriceUntilUtc = now.AddMonths(12),
        };
        Assert.Equal(7000m, BillingMath.MrrCents(account, Plan("KAV102"), now));
        var next = BillingMath.Next(account, Plan("KAV102"))!;
        Assert.Equal(7000, next.AmountExGst);
        Assert.Equal(700, next.Gst);
        Assert.Equal(7700, next.AmountIncGst);

        account.LegacyAmountOffCents = null;
        account.LegacyPercentOff = 10;
        Assert.Equal(7650m, BillingMath.MrrCents(account, Plan("KAV102"), now));

        account.LegacyPriceUntilUtc = now.AddDays(-1);
        Assert.Equal(8500m, BillingMath.MrrCents(account, Plan("KAV102"), now));
    }

    [Fact]
    public void Next_payment_is_at_the_trial_end_or_period_end_and_none_when_cancelling()
    {
        var trialEnd = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        var trial = new BillingAccount { Status = BillingStatuses.Trial, Interval = "month", TrialEndsUtc = trialEnd };
        Assert.Equal(new NextPayment(trialEnd, 8500, 850, 9350), BillingMath.Next(trial, Plan("KAV102")));

        var annual = new BillingAccount { Status = BillingStatuses.Active, Interval = "year", CurrentPeriodEndUtc = trialEnd };
        Assert.Equal(new NextPayment(trialEnd, 130000, 13000, 143000), BillingMath.Next(annual, Plan("KAV105")));

        annual.CancelAtPeriodEnd = true;
        Assert.Null(BillingMath.Next(annual, Plan("KAV105")));
        Assert.Null(BillingMath.Next(new BillingAccount { Status = BillingStatuses.Cancelled }, Plan("KAV105")));
        Assert.Null(BillingMath.Next(trial, null));
    }

    [Theory]
    [InlineData("trialing", "trial")]
    [InlineData("active", "active")]
    [InlineData("past_due", "past_due")]
    [InlineData("unpaid", "grace_period")]
    [InlineData("canceled", "cancelled")]
    [InlineData("incomplete", null)]
    [InlineData("incomplete_expired", null)]
    public void Stripe_statuses_map_to_ours(string stripe, string? ours) =>
        Assert.Equal(ours, BillingStatuses.FromStripe(stripe));

    [Fact]
    public void Outbox_backoff_doubles_from_30_seconds_up_to_an_hour()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), KavaniiOutboxSender.Backoff(1));
        Assert.Equal(TimeSpan.FromSeconds(60), KavaniiOutboxSender.Backoff(2));
        Assert.Equal(TimeSpan.FromSeconds(120), KavaniiOutboxSender.Backoff(3));
        Assert.Equal(TimeSpan.FromHours(1), KavaniiOutboxSender.Backoff(30));
    }

    [Fact]
    public void Stripe_ids_are_masked_to_the_last_four()
    {
        Assert.Equal("cus_…3456", BillingStaffEndpoints.Mask("cus_ABCDEF123456"));
        Assert.Equal("sub_…wxyz", BillingStaffEndpoints.Mask("sub_abcdefghijklmnopqrstuvwxyz"));
        Assert.Null(BillingStaffEndpoints.Mask(null));
    }
}

public sealed class ReturnUrlTests
{
    private static BillingService Service(string returnUrls)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Kavanii:ReturnUrls"] = returnUrls }).Build();
        return new BillingService(null!, new FakeStripeGateway(), new StaticOptions<StripeOptions>(new StripeOptions()),
            config, TimeProvider.System, NullLogger<BillingService>.Instance);
    }

    [Theory]
    [InlineData("https://app.kavanii.com.au/settings/subscription", true)]
    [InlineData("https://app.kavanii.com.au", true)]
    [InlineData("https://app.kavanii.com.au?x=1", true)]
    [InlineData("https://app.kavanii.com.au.evil.example/settings", false)]
    [InlineData("https://evil.example/https://app.kavanii.com.au", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("https://dev.kavanii.com.au/anything", true)]
    public void Return_urls_must_start_with_a_configured_prefix_at_a_boundary(string? url, bool allowed) =>
        Assert.Equal(allowed, Service("https://app.kavanii.com.au, https://dev.kavanii.com.au/").IsAllowedReturnUrl(url));

    [Fact]
    public void No_configured_return_urls_allows_nothing() =>
        Assert.False(Service("").IsAllowedReturnUrl("https://app.kavanii.com.au/settings"));
}

/// <summary>The real Stripe.net gateway, offline: signature checking, event mapping and the options it would send.</summary>
public sealed class RealStripeGatewayTests
{
    private const string WebhookSecret = "whsec_test_only_not_a_real_secret";

    private static StripeGateway Gateway(string? secretKey = null, string? webhookSecret = WebhookSecret) =>
        new(new StaticOptions<StripeOptions>(new StripeOptions { SecretKey = secretKey, WebhookSecret = webhookSecret }),
            NullLogger<StripeGateway>.Instance);

    private static string Sign(string body, string secret, DateTimeOffset at)
    {
        var timestamp = at.ToUnixTimeSeconds().ToString();
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}"));
        return $"t={timestamp},v1={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    private static string SubscriptionEvent(Guid practiceId) => $$$$$"""
        {"id":"evt_test_1","object":"event","api_version":"2023-10-16","created":1764460800,
         "type":"customer.subscription.updated","livemode":false,"pending_webhooks":1,"request":{"id":null,"idempotency_key":null},
         "data":{"object":{"id":"sub_test_1","object":"subscription","customer":"cus_test_1","status":"past_due",
           "cancel_at_period_end":true,"current_period_end":1767225600,"trial_end":null,
           "default_payment_method":"pm_test_1","metadata":{"practice_id":"{{{{{practiceId}}}}}"},
           "items":{"object":"list","data":[{"id":"si_test_1","object":"subscription_item",
             "price":{"id":"price_test_1","object":"price","currency":"aud","unit_amount":85000,
               "recurring":{"interval":"year","interval_count":1},"metadata":{"plan_code":"KAV102"}}}]}}}}
        """;

    [Fact]
    public void A_correctly_signed_event_is_accepted_and_mapped()
    {
        var practiceId = Guid.NewGuid();
        var body = SubscriptionEvent(practiceId);
        var e = Gateway().ParseWebhook(body, Sign(body, WebhookSecret, DateTimeOffset.UtcNow));

        Assert.Equal("evt_test_1", e.Id);
        Assert.Equal("customer.subscription.updated", e.Type);
        Assert.Equal("cus_test_1", e.CustomerId);
        Assert.Equal(practiceId, e.PracticeId);
        Assert.Equal("pm_test_1", e.PaymentMethodId);
        var s = e.Subscription!;
        Assert.Equal("past_due", s.Status);
        Assert.Equal("price_test_1", s.PriceId);
        Assert.Equal("KAV102", s.PlanCode);
        Assert.Equal("year", s.Interval);
        Assert.True(s.CancelAtPeriodEnd);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), s.CurrentPeriodEnd);
    }

    [Fact]
    public void A_wrong_signature_a_stale_one_or_none_is_refused()
    {
        var body = SubscriptionEvent(Guid.NewGuid());
        var gateway = Gateway();
        Assert.Throws<StripeWebhookRejectedException>(() =>
            gateway.ParseWebhook(body, Sign(body, "whsec_someone_else", DateTimeOffset.UtcNow)));
        Assert.Throws<StripeWebhookRejectedException>(() =>
            gateway.ParseWebhook(body, Sign(body, WebhookSecret, DateTimeOffset.UtcNow.AddHours(-1))));
        Assert.Throws<StripeWebhookRejectedException>(() => gateway.ParseWebhook(body, null));
        Assert.Throws<StripeWebhookRejectedException>(() =>
            gateway.ParseWebhook("{not json", Sign("{not json", WebhookSecret, DateTimeOffset.UtcNow)));
        Assert.Throws<StripeWebhookRejectedException>(() =>
            Gateway(webhookSecret: "").ParseWebhook(body, Sign(body, WebhookSecret, DateTimeOffset.UtcNow)));
    }

    [Fact]
    public void No_secret_key_means_not_configured_and_calls_fail_with_the_plain_message()
    {
        var gateway = Gateway(secretKey: "");
        Assert.False(gateway.IsConfigured);
        var error = Assert.ThrowsAsync<StripeGatewayException>(() =>
            gateway.CreateCustomerAsync(Guid.NewGuid(), "City Physio", CancellationToken.None)).Result;
        Assert.Equal("Billing isn't connected to Stripe on this server.", error.Message);
    }

    [Fact]
    public void Checkout_options_are_subscription_mode_card_or_becs_with_gst_and_practice_metadata()
    {
        var practiceId = Guid.NewGuid();
        var trialEnd = DateTime.UtcNow.AddDays(10);
        var options = StripeGateway.CheckoutOptions(new CheckoutSessionRequest(practiceId, "cus_1", "price_1",
            "txr_gst", "https://app.kavanii.test/ok", "https://app.kavanii.test/ok", trialEnd, "coupon_1"));

        Assert.Equal("subscription", options.Mode);
        Assert.Equal(["card", "au_becs_debit"], options.PaymentMethodTypes);
        Assert.Equal("cus_1", options.Customer);
        var line = Assert.Single(options.LineItems);
        Assert.Equal("price_1", line.Price);
        Assert.Equal(1, line.Quantity);
        Assert.Equal(["txr_gst"], line.TaxRates);
        Assert.Equal(practiceId.ToString(), options.SubscriptionData.Metadata["practice_id"]);
        Assert.Equal(practiceId.ToString(), options.Metadata["practice_id"]);
        Assert.Equal(trialEnd, options.SubscriptionData.TrialEnd);
        Assert.Equal("coupon_1", Assert.Single(options.Discounts).Coupon);

        var customer = StripeGateway.CustomerOptions(practiceId, "City Physio");
        Assert.Equal(practiceId.ToString(), customer.Metadata["practice_id"]);
    }

    [Fact]
    public void Payment_methods_get_a_plain_label()
    {
        var card = new Stripe.PaymentMethod { Type = "card", Card = new Stripe.PaymentMethodCard { Brand = "visa", Last4 = "4242" } };
        Assert.Equal(new PaymentMethodInfo("card", "Visa ending 4242"), StripeGateway.Describe(card));
        var becs = new Stripe.PaymentMethod { Type = "au_becs_debit", AuBecsDebit = new Stripe.PaymentMethodAuBecsDebit { Last4 = "3456" } };
        Assert.Equal(new PaymentMethodInfo("au_becs_debit", "Direct debit, account ending 3456"), StripeGateway.Describe(becs));
        // Phase 4: the card's expiry is kept for the "card expiring" notice (end of the expiry month).
        var dated = new Stripe.PaymentMethod { Type = "card", Card = new Stripe.PaymentMethodCard { Brand = "visa", Last4 = "4242", ExpMonth = 2, ExpYear = 2027 } };
        Assert.Equal(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc), StripeGateway.Describe(dated).ExpiresUtc);
    }
}

public sealed class StaticOptions<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
