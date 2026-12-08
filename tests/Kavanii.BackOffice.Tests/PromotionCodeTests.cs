using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Contract 5.9: promotion codes typed on Kavanii's Plan page are checked here, applied in Stripe at Checkout or on a plan
/// change, and counted once per practice. Also the paymentSetUp flag sent to Kavanii (contract 7.2).
/// </summary>
public sealed class PromotionCodeTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<Promotion> Live(Action<Promotion>? change = null)
    {
        var promo = new Promotion
        {
            Code = ("P" + Guid.NewGuid().ToString("N")[..10]).ToUpperInvariant(),
            Kind = PromotionKinds.Percent,
            Value = 20,
            AppliesTo = PromotionTargets.All,
            Audience = PromotionAudiences.New,
            Duration = PromotionDurations.Repeating,
            DurationMonths = 3,
            OnePerCustomer = true,
            Status = PromotionStatuses.Live,
            StripeCouponId = NewId("coupon"),
            StripePromotionCodeId = NewId("promo"),
            CreatedBy = "Test",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
        change?.Invoke(promo);
        await factory.WithDb(async db =>
        {
            db.Set<Promotion>().Add(promo);
            await db.SaveChangesAsync();
            return 0;
        });
        return promo;
    }

    private async Task<string> CheckError(HttpClient client, Guid practice, string code, string plan = "KAV102", string interval = "month")
    {
        var r = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/promotion", new { code, planCode = plan, interval });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(PromotionCodes.InvalidCode, body.GetProperty("error").GetString());
        return body.GetProperty("message").GetString()!;
    }

    private Task<HttpResponseMessage> Webhook(StripeWebhookEvent e)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(FakeStripeGateway.EventBody(e), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", "t=1,v1=fake");
        return factory.Client(withHeader: false).SendAsync(request);
    }

    [Fact]
    public async Task A_live_code_is_described_for_the_customer_whatever_case_it_is_typed_in()
    {
        await factory.SeedPlanPrices();
        var promo = await Live();
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        var client = await factory.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/promotion",
            new { code = " " + promo.Code.ToLowerInvariant() + " ", planCode = "KAV102", interval = "month" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(promo.Code, body.GetProperty("code").GetString());
        Assert.Equal("20% off for 3 months", body.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Codes_that_cant_be_used_say_why_in_plain_words()
    {
        await factory.SeedPlanPrices();
        var trial = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        var paying = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
        });
        var client = await factory.BillingServiceClient();

        Assert.Equal("That code isn't valid. Check it and try again.", await CheckError(client, trial.PracticeId, "NOSUCHCODE"));
        var draft = await Live(p => { p.Status = PromotionStatuses.Draft; p.StripePromotionCodeId = null; });
        Assert.Equal("That code isn't valid. Check it and try again.", await CheckError(client, trial.PracticeId, draft.Code));
        var expired = await Live(p => p.EndsUtc = DateTime.UtcNow.AddDays(-1));
        Assert.Equal("That code has expired.", await CheckError(client, trial.PracticeId, expired.Code));
        var later = await Live(p => p.StartsUtc = DateTime.UtcNow.AddDays(5));
        Assert.StartsWith("That code can't be used yet.", await CheckError(client, trial.PracticeId, later.Code));
        var usedUp = await Live(p => { p.MaxRedemptions = 2; p.Redemptions = 2; });
        Assert.Equal("That code has been used up.", await CheckError(client, trial.PracticeId, usedUp.Code));
        var yearly = await Live(p => p.AppliesTo = PromotionTargets.Yearly);
        Assert.Equal("That code only applies when you pay yearly.", await CheckError(client, trial.PracticeId, yearly.Code));
        var onePlan = await Live(p => { p.AppliesTo = PromotionTargets.Plans; p.AppliesToCodes = "KAV105"; });
        Assert.Equal("That code doesn't apply to the Up to 5 practitioners plan.", await CheckError(client, trial.PracticeId, onePlan.Code));
        var credits = await Live(p => p.Kind = PromotionKinds.FreeCredits);
        Assert.Equal("That code is for add-ons or credits, not for a plan.", await CheckError(client, trial.PracticeId, credits.Code));
        var newOnly = await Live();
        Assert.Equal("That code is for new customers only.", await CheckError(client, paying.PracticeId, newOnly.Code));
        var existingOnly = await Live(p => p.Audience = PromotionAudiences.Existing);
        Assert.Equal("That code is for existing customers only.", await CheckError(client, trial.PracticeId, existingOnly.Code));

        // The same rules hold at checkout: nothing reaches Stripe.
        var checkout = await client.PostAsJsonAsync($"/api/v1/practices/{trial.PracticeId}/checkout",
            new { planCode = "KAV102", interval = "month", returnUrl = BackOfficeFactory.ReturnUrl, promotionCode = expired.Code });
        Assert.Equal(HttpStatusCode.BadRequest, checkout.StatusCode);
        Assert.Equal("That code has expired.", (await Json(checkout)).GetProperty("message").GetString());
        Assert.DoesNotContain(factory.Stripe.Sessions, s => s.PracticeId == trial.PracticeId);
    }

    [Fact]
    public async Task Checkout_applies_the_code_in_stripe_and_counts_it_once_when_checkout_completes()
    {
        await factory.SeedPlanPrices();
        var promo = await Live(p => p.MaxRedemptions = 100);
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        var client = await factory.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV102", interval = "month", returnUrl = BackOfficeFactory.ReturnUrl, promotionCode = promo.Code });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var session = factory.Stripe.Sessions.Single(s => s.PracticeId == account.PracticeId);
        Assert.Equal(promo.StripePromotionCodeId, session.PromotionCodeId);
        Assert.Equal(promo.Id, session.PromotionId);
        Assert.Null(session.CouponId);

        // Not counted until Stripe says Checkout completed.
        Assert.Equal(0, await factory.WithDb(db => db.Set<PromotionRedemption>().CountAsync(x => x.AccountId == account.Id)));

        var saved = await factory.Account(account.PracticeId);
        var subscription = NewId("sub");
        factory.Stripe.Subscriptions[subscription] = new StripeSubscriptionInfo(subscription, saved.StripeCustomerId!, "trialing",
            "price_KAV102_month", "KAV102", "month", DateTime.UtcNow.AddDays(40), account.TrialEndsUtc, false, null, account.PracticeId);
        var completed = new StripeWebhookEvent(NewId("evt"), "checkout.session.completed", saved.StripeCustomerId, subscription,
            account.PracticeId, null, PromotionId: promo.Id);
        Assert.Equal(HttpStatusCode.OK, (await Webhook(completed)).StatusCode);
        // Stripe may send it again: still one use.
        Assert.Equal(HttpStatusCode.OK, (await Webhook(completed with { Id = NewId("evt") })).StatusCode);

        Assert.Equal(1, await factory.WithDb(db => db.Set<PromotionRedemption>().CountAsync(x => x.AccountId == account.Id && x.PromotionId == promo.Id)));
        Assert.Equal(1, await factory.WithDb(db => db.Set<Promotion>().Where(p => p.Id == promo.Id).Select(p => p.Redemptions).SingleAsync()));

        // The trial carries on with its payment set up, and Kavanii is told so.
        var after = await factory.Account(account.PracticeId);
        Assert.Equal(BillingStatuses.Trial, after.Status);
        var push = await factory.WithDb(db => db.KavaniiOutbox.Where(o => o.PracticeId == account.PracticeId && o.SentUtc == null).SingleAsync());
        Assert.Contains("\"paymentSetUp\":true", push.PayloadJson);
    }

    [Fact]
    public async Task A_code_used_once_by_a_practice_is_refused_the_second_time()
    {
        await factory.SeedPlanPrices();
        var promo = await Live(p => p.Audience = PromotionAudiences.Partner);
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        await factory.WithDb(async db =>
        {
            db.Set<PromotionRedemption>().Add(new PromotionRedemption
            {
                PromotionId = promo.Id, AccountId = account.Id, CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var client = await factory.BillingServiceClient();
        Assert.Equal("You've already used that code.", await CheckError(client, account.PracticeId, promo.Code));
    }

    [Fact]
    public async Task A_code_cant_be_added_to_a_discount_already_waiting_for_the_first_checkout()
    {
        await factory.SeedPlanPrices();
        var promo = await Live();
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        await factory.WithDb(async db =>
        {
            db.Set<CustomerDiscount>().Add(new CustomerDiscount
            {
                BillingAccountId = account.Id, PercentOff = 10, Months = 2, Reason = "Goodwill", StripeCouponId = NewId("coupon"),
                CreatedBy = "Test", CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var client = await factory.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV102", interval = "month", returnUrl = BackOfficeFactory.ReturnUrl, promotionCode = promo.Code });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("already has a discount", (await Json(r)).GetProperty("message").GetString());
        Assert.DoesNotContain(factory.Stripe.Sessions, s => s.PracticeId == account.PracticeId);
    }

    [Fact]
    public async Task A_plan_change_applies_an_existing_customer_code_to_the_subscription_straight_away()
    {
        await factory.SeedPlanPrices();
        var promo = await Live(p => p.Audience = PromotionAudiences.Existing);
        var subscription = NewId("sub");
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = subscription;
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
        });
        var client = await factory.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV105", interval = "month", returnUrl = BackOfficeFactory.ReturnUrl, promotionCode = promo.Code });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await Json(r)).GetProperty("changed").GetBoolean());
        Assert.Contains(factory.Stripe.PromotionCodesApplied, x => x.SubscriptionId == subscription && x.PromotionCodeId == promo.StripePromotionCodeId);
        Assert.Equal(1, await factory.WithDb(db => db.Set<PromotionRedemption>()
            .CountAsync(x => x.AccountId == account.Id && x.Source == PromotionRedemptionSources.PlanChange)));
    }

    [Fact]
    public void The_checkout_page_gets_the_code_or_a_waiting_coupon_never_both()
    {
        var practice = Guid.NewGuid();
        var promotion = Guid.NewGuid();
        var withCode = StripeGateway.CheckoutOptions(new CheckoutSessionRequest(practice, "cus_1", "price_1", null,
            "https://x.test/", "https://x.test/", null, null, "promo_1", promotion));
        Assert.Equal("promo_1", Assert.Single(withCode.Discounts!).PromotionCode);
        Assert.Equal(promotion.ToString(), withCode.Metadata[StripeGateway.PromotionIdKey]);

        var withCoupon = StripeGateway.CheckoutOptions(new CheckoutSessionRequest(practice, "cus_1", "price_1", null,
            "https://x.test/", "https://x.test/", null, "coupon_1"));
        Assert.Equal("coupon_1", Assert.Single(withCoupon.Discounts!).Coupon);
        Assert.False(withCoupon.Metadata.ContainsKey(StripeGateway.PromotionIdKey));
    }

    [Theory]
    [InlineData(PromotionKinds.Percent, 50, PromotionDurations.Once, null, "50% off on your first payment")]
    [InlineData(PromotionKinds.Amount, 2000, PromotionDurations.Repeating, 2, "$20.00 off for 2 months (before GST)")]
    [InlineData(PromotionKinds.Percent, 10, PromotionDurations.Forever, null, "10% off for as long as you subscribe")]
    [InlineData(PromotionKinds.FreeMonths, 3, PromotionDurations.Repeating, 3, "Free for 3 months")]
    [InlineData(PromotionKinds.FreeMonths, 1, PromotionDurations.Once, null, "Your first payment free")]
    public void Codes_are_described_in_plain_words(string kind, int value, string duration, int? months, string expected) =>
        Assert.Equal(expected, PromotionCodes.Describe(new Promotion
        {
            Code = "X", Kind = kind, Value = value, Duration = duration, DurationMonths = months,
        }));
}
