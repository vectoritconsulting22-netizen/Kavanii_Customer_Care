using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;

namespace Kavanii.BackOffice.Tests;

/// <summary>Billing & subscription page (2026-12-08): richer subscription, invoice fields, a tax invoice, the history.</summary>
public sealed class PracticeBillingPageTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Subscription_gives_ids_profile_currency_restrictions_and_add_ons()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a =>
        {
            a.StripeSubscriptionId = "sub_123";
            a.Abn = "12 345 678 901";
            a.BillingAddress = "1 Test St, Sydney NSW 2000";
            a.BillingEmail = "accounts@example.test";
            a.CardExpiresUtc = new DateTime(2028, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        });
        var client = await f.ReadOnlyServiceClient();
        var body = await Json(await client.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription"));

        Assert.Equal("sub_123", body.GetProperty("subscriptionId").GetString());
        Assert.Equal("AUD", body.GetProperty("currency").GetString());
        Assert.Equal("2028-09-01T00:00:00Z", body.GetProperty("cardExpiresAt").GetString());
        var profile = body.GetProperty("billingProfile");
        Assert.Equal(account.PracticeName, profile.GetProperty("organisation").GetString());
        Assert.Equal("12 345 678 901", profile.GetProperty("abn").GetString());
        Assert.Equal("accounts@example.test", profile.GetProperty("email").GetString());
        // Every plan has every feature today, so nothing is listed as left out.
        foreach (var plan in body.GetProperty("plans").EnumerateArray())
        {
            Assert.True(plan.GetProperty("features").GetArrayLength() > 0);
            Assert.Equal(0, plan.GetProperty("restrictions").GetArrayLength());
        }
        Assert.Equal(JsonValueKind.Array, body.GetProperty("addOns").ValueKind);
    }

    [Fact]
    public async Task A_feature_one_plan_lacks_shows_as_a_restriction_on_that_plan_only()
    {
        using var f = new BackOfficeFactory();
        await f.WithDb(async db =>
        {
            db.RemoveRange(db.Set<Api.Pricing.PlanFeatureLink>().Where(l => l.PlanCode == "KAV101" && l.FeatureKey == "telehealth"));
            await db.SaveChangesAsync();
            return 0;
        });
        var account = await f.SeedAccount();
        var client = await f.ReadOnlyServiceClient();
        var plans = (await Json(await client.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription")))
            .GetProperty("plans").EnumerateArray().ToList();

        var small = plans.Single(p => p.GetProperty("code").GetString() == "KAV101");
        Assert.Equal(["Not included: Telehealth video calls"],
            small.GetProperty("restrictions").EnumerateArray().Select(r => r.GetString()).ToArray());
        Assert.DoesNotContain("Telehealth video calls", small.GetProperty("features").EnumerateArray().Select(x => x.GetString()));
        Assert.All(plans.Where(p => p.GetProperty("code").GetString() != "KAV101"),
            p => Assert.Equal(0, p.GetProperty("restrictions").GetArrayLength()));
    }

    [Fact]
    public async Task Invoice_list_gives_amounts_period_and_marks_an_unpaid_one_overdue()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a => a.StripeCustomerId = "cus_page");
        var day = DateTime.UtcNow.Date.AddDays(-10);
        f.Stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_paid", "INV-1", day.AddDays(-30), 21890, "paid", "https://pdf/1", null,
            "cus_page", ExGst: 19900, Gst: 1990, AmountPaid: 21890, AmountRemaining: 0,
            PeriodStart: day.AddDays(-30), PeriodEnd: day, Description: "Professional · Monthly"));
        f.Stripe.Invoices.Enqueue(new StripeInvoiceInfo("in_open", "INV-2", day, 21890, "open", null, "https://hosted/2", "cus_page",
            ExGst: 19900, Gst: 1990, AmountPaid: 0, AmountRemaining: 21890, PeriodStart: day, PeriodEnd: day.AddMonths(1)));

        var client = await f.ReadOnlyServiceClient();
        var items = (await Json(await client.GetAsync($"/api/v1/practices/{account.PracticeId}/invoices")))
            .GetProperty("items").EnumerateArray().ToList();

        var open = items.Single(i => i.GetProperty("id").GetString() == "in_open");
        Assert.Equal(19900, open.GetProperty("subtotalExGst").GetInt64());
        Assert.Equal(1990, open.GetProperty("gst").GetInt64());
        Assert.Equal(0, open.GetProperty("paid").GetInt64());
        Assert.Equal(21890, open.GetProperty("outstanding").GetInt64());
        Assert.True(open.GetProperty("overdue").GetBoolean());
        Assert.Equal(day, open.GetProperty("periodStart").GetDateTime().ToUniversalTime());

        var paid = items.Single(i => i.GetProperty("id").GetString() == "in_paid");
        Assert.Equal(21890, paid.GetProperty("paid").GetInt64());
        Assert.Equal(0, paid.GetProperty("outstanding").GetInt64());
        Assert.False(paid.GetProperty("overdue").GetBoolean());
        Assert.Equal("Professional · Monthly", paid.GetProperty("description").GetString());
    }

    [Fact]
    public async Task Invoice_detail_is_a_tax_invoice_and_another_customers_invoice_is_not_found()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a =>
        {
            a.StripeCustomerId = "cus_detail";
            a.Abn = "98 765 432 109";
        });
        var day = new DateTime(2026, 10, 12, 0, 0, 0, DateTimeKind.Utc);
        var mine = new StripeInvoiceInfo("in_mine", "INV-10", day, 21890, "paid", "https://pdf/10", null, "cus_detail",
            ExGst: 19900, Gst: 1990, AmountPaid: 21890, AmountRemaining: 0, PaidAt: day, PeriodStart: day, PeriodEnd: day.AddMonths(1));
        f.Stripe.InvoicesById["in_mine"] = mine;
        f.Stripe.InvoiceDetails["in_mine"] = new StripeInvoiceDetail(mine,
            [new StripeInvoiceLine("1 × Professional (at $199.00 / month)", 1, 19900, 19900, day, day.AddMonths(1), false)], 0,
            "Visa ending 4242");
        f.Stripe.InvoicesById["in_other"] = mine with { Id = "in_other", CustomerId = "cus_someone_else" };

        var client = await f.ReadOnlyServiceClient();
        var response = await client.GetAsync($"/api/v1/practices/{account.PracticeId}/invoices/in_mine");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("INV-10", body.GetProperty("invoice").GetProperty("number").GetString());
        Assert.Equal("98 765 432 109", body.GetProperty("billTo").GetProperty("abn").GetString());
        Assert.Equal(19900, body.GetProperty("subtotalExGst").GetInt64());
        Assert.Equal(1990, body.GetProperty("gst").GetInt64());
        Assert.Equal(21890, body.GetProperty("total").GetInt64());
        Assert.Equal(0, body.GetProperty("due").GetInt64());
        Assert.Equal("Visa ending 4242", body.GetProperty("paidWith").GetString());
        var line = body.GetProperty("lines").EnumerateArray().Single();
        Assert.Equal(19900, line.GetProperty("unitExGst").GetInt64());

        var other = await client.GetAsync($"/api/v1/practices/{account.PracticeId}/invoices/in_other");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        var bad = await client.GetAsync($"/api/v1/practices/{account.PracticeId}/invoices/zoho-notanumber");
        Assert.Equal(HttpStatusCode.NotFound, bad.StatusCode);
    }

    [Fact]
    public async Task History_lists_plan_and_status_changes_and_payments_newest_first()
    {
        using var f = new BackOfficeFactory();
        var t = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var account = await f.SeedAccount(a =>
        {
            a.PlanCode = "KAV106";
            a.TrialStartedUtc = t.AddDays(-14);
        });
        await f.WithDb(async db =>
        {
            db.SubscriptionChanges.AddRange(
                new SubscriptionChange { AccountId = account.Id, Field = "status", OldValue = "trial", NewValue = "active",
                    ChangedBy = "stripe", ChangedUtc = t, Reason = "internal staff note" },
                new SubscriptionChange { AccountId = account.Id, Field = "plan", OldValue = "KAV105", NewValue = "KAV106",
                    ChangedBy = "kavanii", ChangedUtc = t.AddDays(10) },
                new SubscriptionChange { AccountId = account.Id, Field = "status", OldValue = "active", NewValue = "past_due",
                    ChangedBy = "stripe", ChangedUtc = t.AddDays(40) });
            db.BillingInvoices.Add(new BillingInvoice
            {
                AccountId = account.Id, StripeInvoiceId = "in_hist", Number = "INV-7", Kind = InvoiceKinds.Subscription,
                Status = "paid", TotalIncGstCents = 21890, InvoiceDate = t.AddDays(20), PaidUtc = t.AddDays(20),
                CreatedUtc = t, UpdatedUtc = t,
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var client = await f.ReadOnlyServiceClient();
        var items = (await Json(await client.GetAsync($"/api/v1/practices/{account.PracticeId}/history")))
            .GetProperty("items").EnumerateArray().ToList();
        var events = items.Select(i => i.GetProperty("event").GetString()).ToList();

        Assert.Equal("Payment failure", events[0]);
        Assert.Equal("Payment received", events[1]);
        Assert.Equal("Upgrade", events[2]);
        Assert.Equal("Trial conversion", events[3]);
        Assert.Equal("Trial started", events[4]);
        Assert.Equal("Up to 8 practitioners", items[2].GetProperty("previousPlan").GetString());
        Assert.Equal("Up to 12 practitioners", items[2].GetProperty("newPlan").GetString());
        Assert.Equal("Your practice", items[2].GetProperty("by").GetString());
        Assert.Equal("Automatic", items[0].GetProperty("by").GetString());
        Assert.Contains("INV-7 paid · $218.90", items[1].GetProperty("details").GetString());
        // Staff reasons are internal and never shown to the practice.
        Assert.DoesNotContain(items, i => (i.GetProperty("details").GetString() ?? "").Contains("internal"));
    }

    [Fact]
    public async Task New_endpoints_need_a_read_token_and_an_unknown_practice_is_404()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount();
        var writeOnly = await f.BillingServiceClient("subscriptions.write");
        Assert.Equal(HttpStatusCode.Forbidden, (await writeOnly.GetAsync($"/api/v1/practices/{account.PracticeId}/history")).StatusCode);
        var client = await f.ReadOnlyServiceClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/practices/{Guid.NewGuid()}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/v1/practices/{Guid.NewGuid()}/invoices/in_x")).StatusCode);
    }
}
