using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>The staff billing screens: who can see and do what, and that every action is audited.</summary>
public sealed class BillingStaffTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task Summary_breaks_revenue_down_and_accounts_sort_by_mrr_and_next_date()
    {
        var tag = "Sorttest" + Guid.NewGuid().ToString("N")[..6];
        var now = DateTime.UtcNow;
        var small = await factory.SeedAccount(a =>
        {
            a.PracticeName = tag + " Alpha";
            a.Status = BillingStatuses.Active;
            a.PlanCode = "KAV101";
            a.CurrentPeriodEndUtc = now.AddDays(20);
        });
        var big = await factory.SeedAccount(a =>
        {
            a.PracticeName = tag + " Beta";
            a.Status = BillingStatuses.Active;
            a.PlanCode = "KAV105";
            a.CurrentPeriodEndUtc = now.AddDays(5);
            a.CancelAtPeriodEnd = true;
        });
        var support = await factory.SignedInClient(StaffRole.Support);

        var summary = await Json(await support.GetAsync("/api/billing/summary"));
        var byPlan = summary.GetProperty("mrrByPlan").EnumerateArray().ToList();
        Assert.NotEmpty(byPlan);
        var sum = byPlan.Sum(p => p.GetProperty("mrrCents").GetInt64());
        Assert.InRange(sum, summary.GetProperty("mrrCents").GetInt64() - byPlan.Count, summary.GetProperty("mrrCents").GetInt64() + byPlan.Count);
        Assert.True(summary.GetProperty("renewingIn30Days").GetInt32() >= 1);
        Assert.True(summary.GetProperty("cancellingAtPeriodEnd").GetInt32() >= 1);

        var byMrr = await Json(await support.GetAsync($"/api/billing/accounts?search={tag}&sort=mrr"));
        Assert.Equal([big.Id, small.Id], byMrr.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToArray());
        var byNext = await Json(await support.GetAsync($"/api/billing/accounts?search={tag}&sort=next"));
        Assert.Equal([big.Id, small.Id], byNext.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToArray());
        var byName = await Json(await support.GetAsync($"/api/billing/accounts?search={tag}&sort=-name"));
        Assert.Equal([big.Id, small.Id], byName.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync("/api/billing/accounts?sort=colour")).StatusCode);
    }

    [Fact]
    public async Task Accounts_show_the_registered_owner_and_date_sort_by_registration_and_search_by_owner()
    {
        var tag = "Regtest" + Guid.NewGuid().ToString("N")[..6];
        var older = await factory.SeedAccount(a => { a.PracticeName = tag + " Older"; a.RegisteredUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc); });
        var newer = await factory.SeedAccount(a => { a.PracticeName = tag + " Newer"; a.RegisteredUtc = new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc); });
        var undated = await factory.SeedAccount(a => a.PracticeName = tag + " Undated");
        var email = $"{tag.ToLowerInvariant()}@owner.test";
        await factory.WithDb(async db =>
        {
            var now = DateTime.UtcNow;
            db.Set<Kavanii.BackOffice.Api.Customers.CustomerContact>().AddRange(
                new() { AccountId = newer.Id, Name = "Nina Newer", Email = email, Role = "owner", IsPrimary = true, CreatedUtc = now, UpdatedUtc = now },
                new() { AccountId = older.Id, Name = "Pat Billing", Email = "pat@older.test", Role = "billing", IsPrimary = true, CreatedUtc = now, UpdatedUtc = now });
            await db.SaveChangesAsync();
            return 0;
        });
        var support = await factory.SignedInClient(StaffRole.Support);

        static Guid[] Ids(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToArray();
        var newest = await Json(await support.GetAsync($"/api/billing/accounts?search={tag}&sort=registered"));
        Assert.Equal([newer.Id, older.Id, undated.Id], Ids(newest)); // undated last
        Assert.Equal([older.Id, newer.Id, undated.Id], Ids(await Json(await support.GetAsync($"/api/billing/accounts?search={tag}&sort=-registered"))));

        var rows = newest.GetProperty("items").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetGuid());
        Assert.Equal("Nina Newer", rows[newer.Id].GetProperty("ownerName").GetString());
        Assert.Equal(email, rows[newer.Id].GetProperty("ownerEmail").GetString());
        Assert.StartsWith("2026-12-03", rows[newer.Id].GetProperty("registeredUtc").GetString());
        Assert.Equal("Pat Billing", rows[older.Id].GetProperty("ownerName").GetString()); // no owner: the primary contact
        Assert.Equal(JsonValueKind.Null, rows[undated.Id].GetProperty("ownerName").ValueKind);

        // Found by the owner's email or name.
        Assert.Equal([newer.Id], Ids(await Json(await support.GetAsync($"/api/billing/accounts?search={Uri.EscapeDataString(email.ToUpperInvariant())}"))));
        Assert.Contains(newer.Id, Ids(await Json(await support.GetAsync("/api/billing/accounts?search=nina%20newer&pageSize=200"))));
    }

    [Fact]
    public async Task The_practice_sync_records_when_each_practice_registered()
    {
        var kavanii = new StubKavanii();
        using var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        var existing = await factory.SeedAccount();
        kavanii.Practices.Add(new StubKavanii.Practice(existing.PracticeId, existing.PracticeName, existing.Status)); // dated
        var fresh = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(fresh, "Undated Practice", "trialing")); // no created date

        var staff = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsync("/api/billing/sync-kavanii", null)).StatusCode);

        var accounts = await factory.WithDb(db => db.BillingAccounts.AsNoTracking()
            .Where(a => a.PracticeId == existing.PracticeId || a.PracticeId == fresh).ToListAsync());
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), accounts.Single(a => a.PracticeId == existing.PracticeId).RegisteredUtc);
        Assert.Null(accounts.Single(a => a.PracticeId == fresh).RegisteredUtc);
    }

    [Theory]
    [InlineData(0, "KAV101")]
    [InlineData(1, "KAV101")]
    [InlineData(2, "KAV102")]
    [InlineData(5, "KAV102")]
    [InlineData(6, "KAV105")]
    [InlineData(15, "KAV107")]
    [InlineData(40, "KAV107")]
    public void A_plan_is_matched_to_the_smallest_tier_that_covers_the_practitioners(int practitioners, string expected)
    {
        var plans = Plan.Seed;
        Assert.Equal(expected, PlanAlignment.ForPractitioners(plans, practitioners)!.Code);
    }

    [Fact]
    public async Task Refresh_from_Kavanii_sets_a_trial_plan_from_its_practitioners_and_leaves_Stripe_plans_alone()
    {
        var kavanii = new StubKavanii();
        using var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        var trial = await factory.SeedAccount(a => { a.PlanCode = null; a.Places = 1; });
        var paying = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeSubscriptionId = "sub_live";
        });
        foreach (var a in new[] { trial, paying })
        {
            kavanii.Practices.Add(new StubKavanii.Practice(a.PracticeId, a.PracticeName, a.Status, PlanCode: "KAV101", Places: 1));
            kavanii.Activity[a.PracticeId] = new StubKavanii.Usage(7, 2, 1, 0);
        }
        var staff = await factory.SignedInClient(StaffRole.Admin);

        var response = await staff.PostAsync($"/api/billing/accounts/{trial.Id}/refresh-from-kavanii", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await response.Content.ReadFromJsonAsync<AccountDetailDto>();
        Assert.Equal("KAV105", detail!.PlanCode);
        Assert.Equal(8, detail.Places);
        Assert.Equal(7, detail.KavaniiPractitioners);
        Assert.Equal("pending", detail.KavaniiPush.State); // Kavanii is told the new plan

        response = await staff.PostAsync($"/api/billing/accounts/{paying.Id}/refresh-from-kavanii", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await factory.Account(paying.PracticeId);
        Assert.Equal("KAV102", stored.PlanCode); // Stripe owns a paying practice's plan
        Assert.Equal(5, stored.Places);
        Assert.Equal(7, stored.KavaniiPractitioners);

        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/billing/accounts/{trial.Id}/refresh-from-kavanii", null)).StatusCode);
    }

    [Fact]
    public async Task Support_can_view_billing_but_not_act()
    {
        var account = await factory.SeedAccount();
        var support = await factory.SignedInClient(StaffRole.Support);

        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/billing/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/billing/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"/api/billing/accounts/{account.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/billing/plans")).StatusCode);

        var future = new { trialEndsUtc = DateTime.UtcNow.AddDays(20) };
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial", future)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/legacy-price", new { amountOffCents = 500 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/billing/accounts/{account.Id}/cancel-at-period-end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/billing/accounts/{account.Id}/resume", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/checkout-link", new { planCode = "KAV101", interval = "month" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsJsonAsync("/api/billing/plans/KAV101", new { name = "Changed" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync("/api/billing/plans/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync("/api/billing/sync-kavanii", null)).StatusCode);

        Assert.Equal(account.TrialEndsUtc!.Value, (await factory.Account(account.PracticeId)).TrialEndsUtc!.Value,
            TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Signed_out_callers_and_service_tokens_get_401()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/billing/accounts")).StatusCode);
        var service = await factory.BillingServiceClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await service.GetAsync("/api/billing/accounts")).StatusCode);
    }

    [Theory]
    [InlineData(StaffRole.Billing)]
    [InlineData(StaffRole.Admin)]
    public async Task Billing_and_admin_can_extend_a_trial_which_is_audited_and_pushed_to_kavanii(StaffRole role)
    {
        var account = await factory.SeedAccount();
        var client = await factory.SignedInClient(role);
        var newEnd = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(60), DateTimeKind.Utc);

        var response = await client.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial", new { trialEndsUtc = newEnd });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        // A picked date keeps access to the end of that day in Sydney (defect 84), not to 11 am on it.
        var expectedEnd = TrialDates.EndOfDay(newEnd);
        Assert.Equal(expectedEnd, (await factory.Account(account.PracticeId)).TrialEndsUtc);

        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId));
        Assert.Contains("\"status\":\"trial_extended\"", push.PayloadJson);
        Assert.Contains($"\"trialEndsAt\":\"{expectedEnd:yyyy-MM-ddTHH:mm:ss}Z\"", push.PayloadJson);

        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e =>
            e.Action == BillingAuditActions.ExtendTrial && e.Target!.Contains(account.PracticeId.ToString())));
        Assert.Equal("staff", audit.ActorType);
        Assert.Contains("Kavanii only", audit.Detail);
    }

    [Fact]
    public async Task Extend_trial_refuses_past_dates_and_paying_practices()
    {
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var trial = await factory.SeedAccount();
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync($"/api/billing/accounts/{trial.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync($"/api/billing/accounts/{trial.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(400) })).StatusCode);

        var paying = await factory.SeedAccount(a => { a.Status = BillingStatuses.Active; a.StripeSubscriptionId = "sub_x"; });
        Assert.Equal(HttpStatusCode.Conflict, (await billing.PostAsJsonAsync($"/api/billing/accounts/{paying.Id}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(10) })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await billing.PostAsJsonAsync($"/api/billing/accounts/{Guid.NewGuid()}/extend-trial",
            new { trialEndsUtc = DateTime.UtcNow.AddDays(10) })).StatusCode);
    }

    [Fact]
    public async Task A_legacy_price_is_stored_for_12_months_and_applied_to_a_live_subscription()
    {
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var subscriptionId = "sub_" + Guid.NewGuid().ToString("N");
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = "cus_" + Guid.NewGuid().ToString("N");
            a.StripeSubscriptionId = subscriptionId;
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(5);
        });

        var response = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/legacy-price", new { amountOffCents = 1500 });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await Json(response);
        Assert.Equal(7000, detail.GetProperty("nextPayment").GetProperty("amountExGst").GetInt64());
        Assert.Equal(7700, detail.GetProperty("nextPayment").GetProperty("amountIncGst").GetInt64());

        var saved = await factory.Account(account.PracticeId);
        Assert.NotNull(saved.LegacyCouponId);
        Assert.Equal(1500, saved.LegacyAmountOffCents);
        Assert.Null(saved.LegacyPercentOff);
        Assert.Equal(DateTime.UtcNow.AddMonths(12), saved.LegacyPriceUntilUtc!.Value, TimeSpan.FromMinutes(1));
        var coupon = factory.Stripe.Coupons.Single(c => c.Name.Contains(account.PracticeName));
        Assert.Equal(1500, coupon.AmountOffCents);
        Assert.Equal(12, coupon.DurationInMonths);
        Assert.Contains(factory.Stripe.AppliedCoupons, c => c.SubscriptionId == subscriptionId && c.CouponId == saved.LegacyCouponId);

        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e =>
            e.Action == BillingAuditActions.LegacyPrice && e.Target!.Contains(account.PracticeId.ToString())));
        Assert.Contains("$15.00 off", audit.Detail);

        // Both or neither is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/legacy-price",
            new { amountOffCents = 100, percentOff = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/legacy-price",
            new { })).StatusCode);
    }

    [Fact]
    public async Task A_legacy_price_without_a_subscription_goes_on_the_next_checkout()
    {
        await factory.SeedPlanPrices();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await factory.SeedAccount(a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(1));
        await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/legacy-price", new { percentOff = 20 });
        var saved = await factory.Account(account.PracticeId);
        Assert.Equal(20m, saved.LegacyPercentOff);

        var link = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/checkout-link", new { planCode = "KAV102", interval = "month" });
        Assert.Equal(HttpStatusCode.OK, link.StatusCode);
        var session = factory.Stripe.Sessions.Single(s => s.PracticeId == account.PracticeId);
        Assert.Equal(saved.LegacyCouponId, session.CouponId);
        Assert.Null(session.TrialEnd); // under 48 hours left, so no trial on the Stripe side
    }

    [Fact]
    public async Task Cancel_at_period_end_and_resume_go_to_stripe_kavanii_and_the_audit_log()
    {
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var subscriptionId = "sub_" + Guid.NewGuid().ToString("N");
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = "cus_" + Guid.NewGuid().ToString("N");
            a.StripeSubscriptionId = subscriptionId;
        });

        var cancel = await billing.PostAsync($"/api/billing/accounts/{account.Id}/cancel-at-period-end", null);
        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.True((await factory.Account(account.PracticeId)).CancelAtPeriodEnd);
        Assert.True(factory.Stripe.Subscriptions[subscriptionId].CancelAtPeriodEnd);
        Assert.Equal(HttpStatusCode.Conflict, (await billing.PostAsync($"/api/billing/accounts/{account.Id}/cancel-at-period-end", null)).StatusCode);

        var resume = await billing.PostAsync($"/api/billing/accounts/{account.Id}/resume", null);
        Assert.Equal(HttpStatusCode.OK, resume.StatusCode);
        Assert.False((await factory.Account(account.PracticeId)).CancelAtPeriodEnd);

        var actions = await factory.WithDb(db => db.AuditEvents
            .Where(e => e.Target!.Contains(account.PracticeId.ToString())).Select(e => e.Action).ToListAsync());
        Assert.Contains(BillingAuditActions.CancelAtPeriodEnd, actions);
        Assert.Contains(BillingAuditActions.Resume, actions);
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == account.PracticeId));
        Assert.Contains("\"cancelAtPeriodEnd\":false", push.PayloadJson);

        var noSubscription = await factory.SeedAccount();
        Assert.Equal(HttpStatusCode.Conflict, (await billing.PostAsync($"/api/billing/accounts/{noSubscription.Id}/cancel-at-period-end", null)).StatusCode);
    }

    [Fact]
    public async Task A_checkout_link_is_made_and_audited_without_the_url()
    {
        await factory.SeedPlanPrices();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var account = await factory.SeedAccount();
        var response = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/checkout-link", new { planCode = "KAV107", interval = "year" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var url = (await Json(response)).GetProperty("url").GetString()!;
        Assert.StartsWith("https://checkout.stripe.test/", url);
        Assert.Equal("price_KAV107_year", factory.Stripe.Sessions.Single(s => s.PracticeId == account.PracticeId).PriceId);

        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e =>
            e.Action == BillingAuditActions.CheckoutLink && e.Target!.Contains(account.PracticeId.ToString())));
        Assert.DoesNotContain(url, audit.Detail);
        Assert.Contains("Up to 15 practitioners, annual", audit.Detail);
    }

    [Fact]
    public async Task Account_list_searches_filters_and_shows_mrr_and_the_summary_adds_up()
    {
        using var isolated = new BackOfficeFactory();
        var now = DateTime.UtcNow;
        await isolated.SeedAccount(a => { a.PracticeName = "Alpha Physio"; a.Status = BillingStatuses.Active; a.PlanCode = "KAV102"; a.Interval = "month"; });
        await isolated.SeedAccount(a => { a.PracticeName = "Beta Chiro"; a.Status = BillingStatuses.Active; a.PlanCode = "KAV101"; a.Interval = "year"; });
        await isolated.SeedAccount(a => { a.PracticeName = "Gamma Psych"; a.Status = BillingStatuses.PastDue; a.PlanCode = "KAV105"; a.Interval = "month"; });
        await isolated.SeedAccount(a => { a.PracticeName = "Delta Dental"; a.Status = BillingStatuses.Trial; });
        await isolated.SeedAccount(a => { a.PracticeName = "Epsilon OT"; a.Status = BillingStatuses.Cancelled; a.CancelledUtc = now; });
        await isolated.SeedAccount(a => { a.PracticeName = "Zeta Podiatry"; a.Status = BillingStatuses.Cancelled; a.CancelledUtc = now.AddMonths(-2); });
        var support = await isolated.SignedInClient(StaffRole.Support);

        var summary = await Json(await support.GetAsync("/api/billing/summary"));
        Assert.Equal(8500 + 3333 + 13000, summary.GetProperty("mrrCents").GetInt64()); // 40000 / 12 = 3333.33
        Assert.Equal(2, summary.GetProperty("active").GetInt32());
        Assert.Equal(1, summary.GetProperty("trial").GetInt32());
        Assert.Equal(1, summary.GetProperty("pastDue").GetInt32());
        Assert.Equal(1, summary.GetProperty("cancelledThisMonth").GetInt32());
        Assert.True(summary.GetProperty("stripeConnected").GetBoolean());

        var search = await Json(await support.GetAsync("/api/billing/accounts?search=beta"));
        var row = Assert.Single(search.GetProperty("items").EnumerateArray());
        Assert.Equal("Beta Chiro", row.GetProperty("practiceName").GetString());
        Assert.Equal(3333, row.GetProperty("mrrCents").GetInt64());
        Assert.Equal("1 practitioner", row.GetProperty("planName").GetString());

        var cancelled = await Json(await support.GetAsync("/api/billing/accounts?status=cancelled"));
        Assert.Equal(2, cancelled.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await support.GetAsync("/api/billing/accounts?status=sleeping")).StatusCode);
    }

    [Fact]
    public async Task Account_detail_masks_stripe_ids()
    {
        var account = await factory.SeedAccount(a => { a.StripeCustomerId = "cus_ABCDEFGHIJ1234"; a.StripeSubscriptionId = "sub_ZYXWVUT9876"; });
        var support = await factory.SignedInClient(StaffRole.Support);
        var text = await support.GetStringAsync($"/api/billing/accounts/{account.Id}");
        Assert.DoesNotContain("cus_ABCDEFGHIJ1234", text);
        Assert.DoesNotContain("sub_ZYXWVUT9876", text);
        var detail = JsonDocument.Parse(text).RootElement;
        Assert.Equal("cus_…1234", detail.GetProperty("stripeCustomerId").GetString());
        Assert.Equal("never", detail.GetProperty("kavaniiPush").GetProperty("state").GetString());
    }
}

public sealed class PlanStaffTests
{
    [Fact]
    public async Task Editing_a_price_marks_the_plan_needs_syncing_and_sync_makes_a_new_price_and_archives_the_old()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.PlatformOwner);

        // First sync: GST rate, five products, ten prices.
        var first = await billing.PostAsync("/api/billing/plans/sync", null);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Contains("CreateGstTaxRate", factory.Stripe.Calls);
        Assert.Equal(10, factory.Stripe.Prices.Count);
        Assert.Equal("txr_fake_gst", await factory.WithDb(async db =>
            (await db.BillingSettings.SingleAsync(s => s.Key == BillingSetting.GstTaxRateId)).Value));
        var plans = await billing.GetFromJsonAsync<JsonElement>("/api/billing/plans");
        Assert.All(plans.GetProperty("plans").EnumerateArray(), p => Assert.False(p.GetProperty("needsSync").GetBoolean()));
        var oldMonthly = await factory.WithDb(async db => (await db.Plans.SingleAsync(p => p.Code == "KAV102")).StripeMonthlyPriceId);

        // Edit KAV102's monthly price.
        var edit = await billing.PutAsJsonAsync("/api/billing/plans/KAV102", new { monthlyExGstCents = 9000 });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.True((await edit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("needsSync").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PutAsJsonAsync("/api/billing/plans/KAV102", new { monthlyExGstCents = 0 })).StatusCode);

        // Second sync: one new price, the old one archived, no second tax rate.
        var second = await billing.PostAsync("/api/billing/plans/sync", null);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(11, factory.Stripe.Prices.Count);
        var newest = factory.Stripe.Prices.Last();
        Assert.Equal(("KAV102", "month", 9000L), (newest.PlanCode, newest.Interval, newest.Amount));
        Assert.Equal([oldMonthly!], factory.Stripe.ArchivedPrices.ToArray());
        Assert.Single(factory.Stripe.Calls, c => c == "CreateGstTaxRate");
        var plan = await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV102"));
        Assert.Equal(newest.PriceId, plan.StripeMonthlyPriceId);
        Assert.False(plan.NeedsSync);

        var actions = await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync());
        Assert.Contains(BillingAuditActions.PlanUpdate, actions);
        Assert.Equal(2, actions.Count(a => a == BillingAuditActions.PlanSync));
    }

    [Fact]
    public async Task An_inactive_plan_is_hidden_from_kavanii_and_cant_be_bought()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var billing = await factory.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.OK, (await billing.PutAsJsonAsync("/api/billing/plans/KAV107", new { active = false })).StatusCode);

        var account = await factory.SeedAccount();
        var service = await factory.BillingServiceClient();
        var subscription = await service.GetFromJsonAsync<JsonElement>($"/api/v1/practices/{account.PracticeId}/subscription");
        Assert.DoesNotContain(subscription.GetProperty("plans").EnumerateArray(), p => p.GetProperty("code").GetString() == "KAV107");
        var checkout = await service.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV107", interval = "month", returnUrl = BackOfficeFactory.ReturnUrl });
        Assert.Equal(HttpStatusCode.BadRequest, checkout.StatusCode);
    }

    [Fact]
    public async Task The_five_plans_are_in_the_database()
    {
        using var factory = new BackOfficeFactory();
        var plans = await factory.WithDb(db => db.Plans.OrderBy(p => p.SortOrder).ToListAsync());
        Assert.Equal(["KAV101", "KAV102", "KAV105", "KAV106", "KAV107"], plans.Select(p => p.Code).ToArray());
        Assert.Equal([40000L, 85000, 130000, 175000, 265000], plans.Select(p => p.AnnualExGstCents).ToArray());
        Assert.All(plans, p => Assert.True(p.NeedsSync));
    }
}
