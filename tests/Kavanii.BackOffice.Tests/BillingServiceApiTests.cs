using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Contract 5.2: the calls Kavanii's Settings, Subscription page makes.</summary>
public sealed class BillingServiceApiTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static object Checkout(string plan = "KAV105", string interval = "year",
        string returnUrl = BackOfficeFactory.ReturnUrl) => new { planCode = plan, interval, returnUrl };

    [Fact]
    public async Task Get_subscription_gives_status_next_payment_with_gst_and_the_plans()
    {
        var trialEnd = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        var account = await factory.SeedAccount(a =>
        {
            a.TrialEndsUtc = trialEnd;
            a.PaymentMethodType = "card";
            a.PaymentMethodLabel = "Visa ending 4242";
        });
        var client = await factory.ReadOnlyServiceClient();

        var response = await client.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("trial", body.GetProperty("status").GetString());
        Assert.Equal("KAV102", body.GetProperty("planCode").GetString());
        Assert.Equal("Up to 5 practitioners", body.GetProperty("planName").GetString());
        Assert.Equal("month", body.GetProperty("interval").GetString());
        Assert.Equal(5, body.GetProperty("places").GetInt32());
        Assert.Equal("2026-12-14T00:00:00Z", body.GetProperty("trialEndsAt").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("currentPeriodEnd").ValueKind);
        var next = body.GetProperty("nextPayment");
        Assert.Equal("2026-12-14T00:00:00Z", next.GetProperty("dueAt").GetString());
        Assert.Equal(8500, next.GetProperty("amountExGst").GetInt64());
        Assert.Equal(850, next.GetProperty("gst").GetInt64());
        Assert.Equal(9350, next.GetProperty("amountIncGst").GetInt64());
        Assert.Equal("card", body.GetProperty("paymentMethod").GetProperty("type").GetString());
        Assert.Equal("Visa ending 4242", body.GetProperty("paymentMethod").GetProperty("label").GetString());
        var plans = body.GetProperty("plans").EnumerateArray().ToList();
        Assert.Equal(5, plans.Count);
        Assert.Equal("KAV101", plans[0].GetProperty("code").GetString());
        Assert.Equal(4000, plans[0].GetProperty("monthlyExGst").GetInt64());
        Assert.Equal(40000, plans[0].GetProperty("annualExGst").GetInt64());
        Assert.Equal(1, plans[0].GetProperty("practitioners").GetInt32());
    }

    [Fact]
    public async Task Unknown_practice_is_404_not_found_on_every_call()
    {
        var client = await factory.BillingServiceClient();
        var id = Guid.NewGuid();
        foreach (var response in new[]
                 {
                     await client.GetAsync($"/api/v1/practices/{id}/subscription"),
                     await client.PostAsJsonAsync($"/api/v1/practices/{id}/checkout", Checkout()),
                     await client.PostAsJsonAsync($"/api/v1/practices/{id}/portal", new { returnUrl = BackOfficeFactory.ReturnUrl }),
                     await client.GetAsync($"/api/v1/practices/{id}/invoices"),
                 })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("not_found", (await Json(response)).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task A_read_only_client_gets_403_on_checkout_and_portal_and_no_token_gets_401()
    {
        var account = await factory.SeedAccount();
        var readOnly = await factory.ReadOnlyServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readOnly.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readOnly.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/portal",
                new { returnUrl = BackOfficeFactory.ReturnUrl })).StatusCode);

        // A write-only token can't read.
        var writeOnly = await factory.BillingServiceClient("subscriptions.write");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await writeOnly.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription")).StatusCode);

        var anonymous = factory.Client(withHeader: false);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription")).StatusCode);
        Assert.DoesNotContain(factory.Stripe.Customers, c => c.Value == account.PracticeId);
    }

    [Theory]
    [InlineData("https://evil.example/settings")]
    [InlineData("https://app.kavanii.test.evil.example/settings")]
    [InlineData("not a url")]
    [InlineData("")]
    public async Task A_return_url_outside_the_allowed_list_is_400_invalid_return_url(string returnUrl)
    {
        var account = await factory.SeedAccount();
        var client = await factory.BillingServiceClient();

        var checkout = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            Checkout(returnUrl: returnUrl));
        Assert.Equal(HttpStatusCode.BadRequest, checkout.StatusCode);
        Assert.Equal("invalid_return_url", (await Json(checkout)).GetProperty("error").GetString());

        var portal = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/portal", new { returnUrl });
        Assert.Equal(HttpStatusCode.BadRequest, portal.StatusCode);
        Assert.Equal("invalid_return_url", (await Json(portal)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_bad_plan_or_interval_is_400_invalid_request()
    {
        var account = await factory.SeedAccount();
        var client = await factory.BillingServiceClient();
        var badPlan = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout(plan: "KAV999"));
        Assert.Equal("invalid_request", (await Json(badPlan)).GetProperty("error").GetString());
        var badInterval = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout(interval: "week"));
        Assert.Equal(HttpStatusCode.BadRequest, badInterval.StatusCode);
    }

    [Fact]
    public async Task Checkout_without_a_subscription_makes_the_customer_and_returns_a_checkout_url()
    {
        await factory.SeedPlanPrices();
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(10));
        var client = await factory.BillingServiceClient();

        var response = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout("KAV105", "year"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var url = (await Json(response)).GetProperty("url").GetString();
        Assert.StartsWith("https://checkout.stripe.test/", url);

        var saved = await factory.Account(account.PracticeId);
        Assert.NotNull(saved.StripeCustomerId);
        Assert.Equal(account.PracticeId, factory.Stripe.Customers[saved.StripeCustomerId!]); // practice_id metadata

        var session = factory.Stripe.Sessions.Single(s => s.PracticeId == account.PracticeId);
        Assert.Equal(saved.StripeCustomerId, session.CustomerId);
        Assert.Equal("price_KAV105_year", session.PriceId);
        Assert.Equal(BackOfficeFactory.ReturnUrl, session.SuccessUrl);
        Assert.Equal(account.TrialEndsUtc!.Value, session.TrialEnd!.Value, TimeSpan.FromSeconds(1)); // charged when the trial ends

        // A second checkout reuses the same customer.
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout("KAV101", "month"));
        Assert.Single(factory.Stripe.Customers, c => c.Value == account.PracticeId);
    }

    [Fact]
    public async Task Checkout_with_a_subscription_changes_the_price_pro_rata_and_returns_changed()
    {
        await factory.SeedPlanPrices();
        var subscriptionId = "sub_" + Guid.NewGuid().ToString("N");
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = "cus_" + Guid.NewGuid().ToString("N");
            a.StripeSubscriptionId = subscriptionId;
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
        });
        var client = await factory.BillingServiceClient();

        var response = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout("KAV106", "month"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("url").ValueKind);
        Assert.True(body.GetProperty("changed").GetBoolean());

        var change = factory.Stripe.PriceChanges.Single(c => c.SubscriptionId == subscriptionId);
        Assert.Equal("price_KAV106_month", change.PriceId);
        Assert.DoesNotContain(factory.Stripe.Sessions, s => s.PracticeId == account.PracticeId);

        var saved = await factory.Account(account.PracticeId);
        Assert.Equal("KAV106", saved.PlanCode);
        Assert.Equal(12, saved.Places);
        Assert.Equal("month", saved.Interval);
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId));
        Assert.Contains("\"planCode\":\"KAV106\"", push.PayloadJson);
        Assert.Contains("\"places\":12", push.PayloadJson);
    }

    [Fact]
    public async Task Checkout_before_the_plans_are_synced_is_409_plan_not_ready()
    {
        using var isolated = new BackOfficeFactory();
        var account = await isolated.SeedAccount();
        var client = await isolated.BillingServiceClient();
        var response = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("plan_not_ready", (await Json(response)).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Portal_is_409_no_customer_before_the_practice_has_a_stripe_customer()
    {
        var account = await factory.SeedAccount();
        var client = await factory.BillingServiceClient();
        var response = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/portal",
            new { returnUrl = BackOfficeFactory.ReturnUrl });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("no_customer", (await Json(response)).GetProperty("error").GetString());

        var withCustomer = await factory.SeedAccount(a => a.StripeCustomerId = "cus_portal_" + Guid.NewGuid().ToString("N")[..8]);
        var ok = await client.PostAsJsonAsync($"/api/v1/practices/{withCustomer.PracticeId}/portal",
            new { returnUrl = BackOfficeFactory.ReturnUrl });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains(withCustomer.StripeCustomerId!, (await Json(ok)).GetProperty("url").GetString());
    }

    [Fact]
    public async Task Invoices_are_only_that_customers_issued_invoices_newest_first()
    {
        using var isolated = new BackOfficeFactory();
        var mine = await isolated.SeedAccount(a => a.StripeCustomerId = "cus_mine");
        var stripe = isolated.Stripe;
        var day = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_old", "KAV-0001", day, 9350, "paid", "https://pdf/old", null, "cus_mine"));
        stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_theirs", "KAV-0002", day.AddDays(1), 4400, "paid", "https://pdf/theirs", null, "cus_theirs"));
        stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_new", "KAV-0003", day.AddDays(30), 9350, "open", null, "https://hosted/new", "cus_mine"));
        stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_draft", null, day.AddDays(31), 9350, "draft", null, null, "cus_mine"));

        var client = await isolated.ReadOnlyServiceClient();
        var body = await Json(await client.GetAsync($"/api/v1/practices/{mine.PracticeId}/invoices"));
        var items = body.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["in_new", "in_old"], items.Select(i => i.GetProperty("id").GetString()).ToArray());
        Assert.Equal("KAV-0003", items[0].GetProperty("number").GetString());
        Assert.Equal(9350, items[0].GetProperty("totalIncGst").GetInt64());
        Assert.Equal("open", items[0].GetProperty("status").GetString());
        Assert.Equal("https://hosted/new", items[0].GetProperty("pdfUrl").GetString());
        Assert.Equal("https://pdf/old", items[1].GetProperty("pdfUrl").GetString());
        Assert.Contains("ListInvoices:cus_mine", stripe.Calls);

        // No customer yet: an empty list, no Stripe call.
        var none = await isolated.SeedAccount();
        var empty = await Json(await client.GetAsync($"/api/v1/practices/{none.PracticeId}/invoices"));
        Assert.Equal(0, empty.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Service_billing_calls_are_audited_without_bodies()
    {
        using var isolated = new BackOfficeFactory();
        var account = await isolated.SeedAccount();
        var client = await isolated.BillingServiceClient();
        await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout());

        var row = await isolated.WithDb(db => db.AuditEvents.SingleAsync(e =>
            e.Action == "service.call" && e.Target!.EndsWith("/checkout")));
        Assert.Equal(BackOfficeFactory.BillingClientId, row.ActorId);
        Assert.Equal($"POST /api/v1/practices/{account.PracticeId}/checkout", row.Target);
        Assert.DoesNotContain("returnUrl", row.Detail ?? "");
    }

    [Fact]
    public async Task Stripe_not_configured_gives_a_plain_503_message()
    {
        using var noStripe = new BackOfficeFactory { UseRealStripeGateway = true };
        await noStripe.SeedPlanPrices();
        var account = await noStripe.SeedAccount(a => a.StripeCustomerId = "cus_x");
        var client = await noStripe.BillingServiceClient();

        var checkout = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout", Checkout());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkout.StatusCode);
        Assert.Equal("Billing isn't connected to Stripe on this server.", (await Json(checkout)).GetProperty("message").GetString());

        var portal = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/portal", new { returnUrl = BackOfficeFactory.ReturnUrl });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, portal.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync($"/api/v1/practices/{account.PracticeId}/invoices")).StatusCode);

        // Reading the subscription needs no Stripe call, so it still works.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription")).StatusCode);

        var webhook = await noStripe.Client(withHeader: false).PostAsync("/webhooks/stripe", new StringContent("{}"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, webhook.StatusCode);

        var billing = await noStripe.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Billing);
        var sync = await billing.PostAsync("/api/billing/plans/sync", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, sync.StatusCode);
        Assert.Equal("Billing isn't connected to Stripe on this server.", (await Json(sync)).GetProperty("title").GetString());
    }
}
