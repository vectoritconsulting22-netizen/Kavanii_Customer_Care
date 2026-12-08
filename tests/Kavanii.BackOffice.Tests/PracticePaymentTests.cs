using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Tests;

/// <summary>Billing & subscription (2026-12-08): cards added in Kavanii, the default for renewals, starting a plan in Kavanii.</summary>
public sealed class PracticePaymentTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static StripeSavedMethod Card(string id, string last4) => new(id, "card", "Visa", last4, 9, 2029);

    private static BackOfficeFactory Factory(bool publishable = true)
    {
        var f = new BackOfficeFactory();
        if (publishable) f.Settings["Stripe:PublishableKey"] = "pk_test_page";
        return f;
    }

    [Fact]
    public async Task Lists_cards_with_the_default_and_needs_the_write_scope_to_change_them()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a => a.StripeCustomerId = "cus_list");
        f.Stripe.SavedMethods["cus_list"] = [Card("pm_a", "4242"), Card("pm_b", "1111")];
        f.Stripe.DefaultMethods["cus_list"] = "pm_b";

        var read = await f.ReadOnlyServiceClient();
        var body = await Json(await read.GetAsync($"/api/v1/practices/{account.PracticeId}/payment-methods"));
        Assert.Equal("pk_test_page", body.GetProperty("publishableKey").GetString());
        Assert.Equal("pm_b", body.GetProperty("defaultId").GetString());
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.True(items.Single(i => i.GetProperty("id").GetString() == "pm_b").GetProperty("isDefault").GetBoolean());

        Assert.Equal(HttpStatusCode.Forbidden,
            (await read.PostAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/setup", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await read.DeleteAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/pm_a")).StatusCode);
    }

    [Fact]
    public async Task Setup_makes_the_customer_once_and_refuses_when_no_publishable_key_is_set()
    {
        using (var f = Factory())
        {
            var account = await f.SeedAccount();
            var client = await f.BillingServiceClient();
            var r = await client.PostAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/setup", null);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var saved = await f.Account(account.PracticeId);
            Assert.NotNull(saved.StripeCustomerId);
            Assert.Equal("seti_secret_" + saved.StripeCustomerId, (await Json(r)).GetProperty("clientSecret").GetString());
        }
        using (var f = Factory(publishable: false))
        {
            var account = await f.SeedAccount();
            var client = await f.BillingServiceClient();
            var r = await client.PostAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/setup", null);
            Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
            Assert.Equal("cards_not_ready", (await Json(r)).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task Make_default_updates_stripe_and_the_card_on_the_account_and_refuses_another_customers_card()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a => { a.StripeCustomerId = "cus_def"; a.StripeSubscriptionId = "sub_def"; a.Status = BillingStatuses.Active; });
        f.Stripe.SavedMethods["cus_def"] = [Card("pm_a", "4242"), Card("pm_b", "1111")];
        f.Stripe.SavedMethods["cus_other"] = [Card("pm_x", "9999")];
        var client = await f.BillingServiceClient();

        var ok = await client.PostAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/pm_b/default", null);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("SetDefault:cus_def:sub_def:pm_b", f.Stripe.Calls);
        var saved = await f.Account(account.PracticeId);
        Assert.Equal("Visa ending 1111", saved.PaymentMethodLabel);
        Assert.Equal("card", saved.PaymentMethodType);

        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/pm_x/default", null)).StatusCode);
    }

    [Fact]
    public async Task The_renewal_card_of_a_live_plan_cant_be_removed_but_another_card_can()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a => { a.StripeCustomerId = "cus_rm"; a.StripeSubscriptionId = "sub_rm"; a.Status = BillingStatuses.Active; });
        f.Stripe.SavedMethods["cus_rm"] = [Card("pm_a", "4242"), Card("pm_b", "1111")];
        f.Stripe.DefaultMethods["cus_rm"] = "pm_a";
        var client = await f.BillingServiceClient();

        var refused = await client.DeleteAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/pm_a");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("default_card", (await Json(refused)).GetProperty("error").GetString());

        Assert.Equal(HttpStatusCode.NoContent,
            (await client.DeleteAsync($"/api/v1/practices/{account.PracticeId}/payment-methods/pm_b")).StatusCode);
        Assert.Contains("Detach:pm_b", f.Stripe.Calls);
        Assert.Single(f.Stripe.SavedMethods["cus_rm"]);
    }

    [Fact]
    public async Task Subscribing_on_a_trial_keeps_the_trial_and_takes_nothing_now()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var trialEnd = DateTime.UtcNow.AddDays(9);
        var account = await f.SeedAccount(a => { a.StripeCustomerId = "cus_trial"; a.TrialEndsUtc = trialEnd; });
        f.Stripe.SavedMethods["cus_trial"] = [Card("pm_a", "4242")];
        f.Stripe.DefaultMethods["cus_trial"] = "pm_a";
        var client = await f.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe",
            new SubscribeRequest("KAV105", "month", null));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal("none", body.GetProperty("payment").GetString());

        var sent = Assert.Single(f.Stripe.NewSubscriptions);
        Assert.Equal(trialEnd, sent.TrialEnd!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal("pm_a", sent.PaymentMethodId);
        var saved = await f.Account(account.PracticeId);
        Assert.Equal("sub_new_cus_trial", saved.StripeSubscriptionId);
        Assert.Equal("KAV105", saved.PlanCode);
        Assert.Equal("Visa ending 4242", saved.PaymentMethodLabel);

        // A second attempt is refused: the practice now has a plan.
        var again = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe", new SubscribeRequest("KAV101", "month", null));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Without_a_trial_the_first_payment_is_taken_and_a_declined_card_changes_nothing()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a =>
        {
            a.StripeCustomerId = "cus_pay";
            a.Status = BillingStatuses.TrialExpired;
            a.TrialEndsUtc = DateTime.UtcNow.AddDays(-2);
        });
        f.Stripe.SavedMethods["cus_pay"] = [Card("pm_a", "4242")];
        var client = await f.BillingServiceClient();

        f.Stripe.NextPayment = "failed";
        var declined = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe",
            new SubscribeRequest("KAV101", "month", "pm_a")));
        Assert.Equal("failed", declined.GetProperty("payment").GetString());
        Assert.Equal("Your card was declined.", declined.GetProperty("error").GetString());
        Assert.Null((await f.Account(account.PracticeId)).StripeSubscriptionId);

        f.Stripe.NextPayment = "paid";
        var paid = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe",
            new SubscribeRequest("KAV101", "month", "pm_a")));
        Assert.Equal("paid", paid.GetProperty("payment").GetString());
        Assert.Null(f.Stripe.NewSubscriptions.Last().TrialEnd);
        var saved = await f.Account(account.PracticeId);
        Assert.Equal(BillingStatuses.Active, saved.Status);
        Assert.Equal("KAV101", saved.PlanCode);
    }

    [Fact]
    public async Task Subscribing_needs_a_card_of_the_practice()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a => a.StripeCustomerId = "cus_none");
        f.Stripe.SavedMethods["cus_other2"] = [Card("pm_x", "9999")];
        var client = await f.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe", new SubscribeRequest("KAV101", "month", "pm_x"));
        Assert.Equal(HttpStatusCode.Conflict, r.StatusCode);
        Assert.Equal("no_card", (await Json(r)).GetProperty("error").GetString());
        Assert.Empty(f.Stripe.NewSubscriptions);
    }

    [Fact]
    public async Task When_the_bank_asks_for_approval_nothing_changes_until_stripe_says_the_plan_is_live()
    {
        using var f = Factory();
        await f.SeedPlanPrices();
        var account = await f.SeedAccount(a =>
        {
            a.StripeCustomerId = "cus_3ds";
            a.Status = BillingStatuses.TrialExpired;
            a.TrialEndsUtc = DateTime.UtcNow.AddDays(-1);
        });
        f.Stripe.SavedMethods["cus_3ds"] = [Card("pm_a", "4242")];
        f.Stripe.SavedMethods["cus_someone"] = [];
        f.Stripe.NextPayment = "requires_action";
        var client = await f.BillingServiceClient();

        var body = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscribe",
            new SubscribeRequest("KAV105", "month", "pm_a")));
        Assert.Equal("requires_action", body.GetProperty("payment").GetString());
        Assert.Equal("pi_secret_new", body.GetProperty("clientSecret").GetString());
        var subId = body.GetProperty("subscriptionId").GetString()!;
        var unchanged = await f.Account(account.PracticeId);
        Assert.Null(unchanged.StripeSubscriptionId);
        Assert.Equal("KAV102", unchanged.PlanCode);
        Assert.Equal(BillingStatuses.TrialExpired, unchanged.Status);

        // Still waiting: a refresh changes nothing.
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscription/refresh", new RefreshRequest(subId));
        Assert.Null((await f.Account(account.PracticeId)).StripeSubscriptionId);

        // Another customer's subscription is ignored.
        f.Stripe.Subscriptions["sub_someone"] = f.Stripe.Subscriptions[subId] with { Id = "sub_someone", CustomerId = "cus_someone", Status = "active" };
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscription/refresh", new RefreshRequest("sub_someone"));
        Assert.Null((await f.Account(account.PracticeId)).StripeSubscriptionId);

        // Approved: Stripe says active, and the refresh applies it.
        f.Stripe.Subscriptions[subId] = f.Stripe.Subscriptions[subId] with { Status = "active" };
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/subscription/refresh", new RefreshRequest(subId));
        var live = await f.Account(account.PracticeId);
        Assert.Equal(subId, live.StripeSubscriptionId);
        Assert.Equal("KAV105", live.PlanCode);
        Assert.Equal(BillingStatuses.Active, live.Status);
        Assert.Equal("Visa ending 4242", live.PaymentMethodLabel);
    }
}
