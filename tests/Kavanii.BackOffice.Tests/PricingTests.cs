using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Subscription configuration: price versions, add-ons, policies, promotions and one-off discounts.</summary>
public sealed class PricingTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static object Promo(string code, string action, decimal value = 25) => new
    {
        code, kind = "percent", value, appliesTo = "all", audience = "new", duration = "repeating", durationMonths = 3,
        endsUtc = DateTime.UtcNow.AddMonths(2), maxRedemptions = 100, onePerCustomer = true, action,
    };

    [Fact]
    public async Task A_price_change_makes_a_new_version_and_keeps_the_old_one()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        // First read backfills v1 from the plan row.
        var before = await Json(await owner.GetAsync("/api/pricing/plans/KAV102/versions"));
        var v1 = Assert.Single(before.EnumerateArray());
        Assert.Equal(1, v1.GetProperty("version").GetInt32());
        Assert.Equal(8500, v1.GetProperty("monthlyExGstCents").GetInt64());
        Assert.True(v1.GetProperty("inStripe").GetBoolean());

        var edit = await owner.PutAsJsonAsync("/api/pricing/plans/KAV102",
            new { monthlyExGstCents = 9000, extraPractitionerCents = 1500 });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var saved = await Json(edit);
        Assert.Equal(2, saved.GetProperty("version").GetInt32());
        Assert.True(saved.GetProperty("needsSync").GetBoolean());

        var versions = (await Json(await owner.GetAsync("/api/pricing/plans/KAV102/versions"))).EnumerateArray().ToList();
        Assert.Equal(2, versions.Count);
        Assert.Equal((2, 9000L, 1500L, true), (versions[0].GetProperty("version").GetInt32(),
            versions[0].GetProperty("monthlyExGstCents").GetInt64(), versions[0].GetProperty("extraPractitionerCents").GetInt64(),
            versions[0].GetProperty("isCurrent").GetBoolean()));
        Assert.Equal((1, 8500L, false), (versions[1].GetProperty("version").GetInt32(),
            versions[1].GetProperty("monthlyExGstCents").GetInt64(), versions[1].GetProperty("isCurrent").GetBoolean()));

        // The Plan row carries the current price, so billing keeps working.
        var plan = await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV102"));
        Assert.Equal(9000, plan.MonthlyExGstCents);
        Assert.True(plan.NeedsSync);

        // Syncing gives the new version its Stripe price; v1 keeps the old one.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/billing/plans/sync", null)).StatusCode);
        var rows = await factory.WithDb(db => db.Set<PlanPriceVersion>().Where(v => v.PlanCode == "KAV102")
            .OrderBy(v => v.Version).ToListAsync());
        Assert.Equal("price_KAV102_month", rows[0].StripeMonthlyPriceId);
        Assert.Equal(factory.Stripe.Prices.Last().PriceId, rows[1].StripeMonthlyPriceId);

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/pricing/plans/KAV102",
            new { monthlyExGstCents = 0 })).StatusCode);
        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e => e.Action == PricingAuditActions.PlanPrice));
        Assert.Contains("v2", audit.Detail);
    }

    [Theory]
    [InlineData(StaffRole.Admin)]
    [InlineData(StaffRole.Billing)]
    public async Task Only_a_platform_owner_can_change_pricing(StaffRole role)
    {
        using var factory = new BackOfficeFactory();
        var client = await factory.SignedInClient(role);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pricing/plans")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pricing/policies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pricing/addons")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pricing/promotions")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/pricing/versions")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/pricing/plans/KAV101", new { monthlyExGstCents = 5000 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/pricing/policies", new { trialDays = 14 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/pricing/addons",
            new { code = "AI-500", name = "500 AI credits", kind = "ai-credits", quantity = 500, priceExGstCents = 2000 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/pricing/addons/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/pricing/promotions/{Guid.NewGuid()}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/pricing/promotions/{Guid.NewGuid()}/end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/pricing/promotions", Promo("NOPE10", "live"))).StatusCode);

        Assert.Equal(4000, (await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV101"))).MonthlyExGstCents);

        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/pricing/promotions", Promo("SUP10", "draft"))).StatusCode);
    }

    [Fact]
    public async Task A_promotion_goes_from_draft_to_approval_to_live_with_a_stripe_coupon_and_code()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var draft = await billing.PostAsJsonAsync("/api/pricing/promotions", Promo("spring25", "draft"));
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var created = await Json(draft);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("SPRING25", created.GetProperty("code").GetString());
        Assert.Equal("draft", created.GetProperty("status").GetString());
        Assert.Empty(factory.Stripe.PromotionCoupons);

        var submitted = await billing.PostAsync($"/api/pricing/promotions/{id}/submit", null);
        Assert.Equal("pending-approval", (await Json(submitted)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsync($"/api/pricing/promotions/{id}/approve", null)).StatusCode);

        var live = await owner.PostAsync($"/api/pricing/promotions/{id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("live", (await Json(live)).GetProperty("status").GetString());

        var coupon = Assert.Single(factory.Stripe.PromotionCoupons);
        Assert.Equal((25m, "repeating", 3), (coupon.Request.PercentOff, coupon.Request.Duration, coupon.Request.DurationInMonths));
        var code = Assert.Single(factory.Stripe.PromotionCodes);
        Assert.Equal(("SPRING25", coupon.Id, true, 100), (code.Request.Code, code.Request.CouponId,
            code.Request.FirstTimeOnly, code.Request.MaxRedemptions));

        var saved = await factory.WithDb(db => db.Set<Promotion>().SingleAsync(p => p.Id == id));
        Assert.Equal(code.Id, saved.StripePromotionCodeId);
        Assert.Equal("Test PlatformOwner", saved.ApprovedBy);
        Assert.Equal("Test Billing", saved.CreatedBy);

        // Duplicate codes and bad values are refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/pricing/promotions", Promo("SPRING25", "draft"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/pricing/promotions", Promo("BIG", "draft", 150))).StatusCode);

        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == "SPRING25").Select(e => e.Action).ToListAsync());
        Assert.Contains(PricingAuditActions.PromotionSave, actions);
        Assert.Contains(PricingAuditActions.PromotionSubmit, actions);
        Assert.Contains(PricingAuditActions.PromotionLive, actions);
    }

    [Fact]
    public async Task Editing_a_live_code_makes_a_new_code_and_ends_the_old_one()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var billing = await factory.SignedInClient(StaffRole.Billing);

        var live = await Json(await owner.PostAsJsonAsync("/api/pricing/promotions", Promo("WINTER", "live")));
        Assert.Equal("live", live.GetProperty("status").GetString());
        var oldId = live.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PutAsJsonAsync($"/api/pricing/promotions/{oldId}", Promo("WINTER", "live", 30))).StatusCode);

        var edited = await owner.PutAsJsonAsync($"/api/pricing/promotions/{oldId}", Promo("WINTER", "live", 30));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var replacement = await Json(edited);
        Assert.NotEqual(oldId, replacement.GetProperty("id").GetGuid());
        Assert.Equal("WINTERV2", replacement.GetProperty("code").GetString());
        Assert.Equal("live", replacement.GetProperty("status").GetString());
        Assert.Equal(30m, replacement.GetProperty("value").GetDecimal());
        Assert.Equal(oldId, replacement.GetProperty("replacesId").GetGuid());

        var old = await factory.WithDb(db => db.Set<Promotion>().SingleAsync(p => p.Id == oldId));
        Assert.Equal(PromotionStatuses.Ended, old.Status);
        Assert.Equal(25m, old.Value);
        Assert.Equal([old.StripePromotionCodeId!], factory.Stripe.DeactivatedPromotionCodes.ToArray());
        Assert.Equal(2, factory.Stripe.PromotionCodes.Count);

        // Ending the new one deactivates its code.
        var end = await owner.PostAsync($"/api/pricing/promotions/{replacement.GetProperty("id").GetGuid()}/end", null);
        Assert.Equal("ended", (await Json(end)).GetProperty("status").GetString());
        Assert.Equal(2, factory.Stripe.DeactivatedPromotionCodes.Count);
    }

    [Fact]
    public async Task Billing_can_give_up_to_20_percent_and_more_needs_a_platform_owner()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var subscriptionId = "sub_" + Guid.NewGuid().ToString("N");
        var account = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = "cus_" + Guid.NewGuid().ToString("N");
            a.StripeSubscriptionId = subscriptionId;
        });
        var url = $"/api/pricing/accounts/{account.Id}/discount";

        var tooMuch = await billing.PostAsJsonAsync(url, new { percentOff = 25, months = 3, reason = "Unhappy with outage" });
        Assert.Equal(HttpStatusCode.Forbidden, tooMuch.StatusCode);
        Assert.Contains("Platform Owner", await tooMuch.Content.ReadAsStringAsync());
        Assert.Empty(factory.Stripe.Coupons);

        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync(url, new { percentOff = 10, months = 3, reason = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync(url, new { percentOff = 10, months = 0, reason = "x" })).StatusCode);

        var ok = await billing.PostAsJsonAsync(url, new { percentOff = 20, months = 3, reason = "Outage in March" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var coupon = Assert.Single(factory.Stripe.Coupons);
        Assert.Equal((20m, 3, (long?)null), (coupon.PercentOff, coupon.DurationInMonths, coupon.AmountOffCents));
        Assert.Contains(factory.Stripe.AppliedCoupons, c => c.SubscriptionId == subscriptionId);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync(url, new { percentOff = 50, months = 2, reason = "Partner deal" })).StatusCode);

        var list = await Json(await billing.GetAsync($"/api/pricing/accounts/{account.Id}/discounts"));
        Assert.Equal(2, list.GetArrayLength());
        var audit = await factory.WithDb(db => db.AuditEvents.Where(e => e.Action == PricingAuditActions.Discount &&
            e.Status == "success").Select(e => e.Detail).ToListAsync());
        Assert.Contains(audit, d => d!.Contains("Outage in March"));

        // Without a subscription it waits for the next Checkout.
        var trial = await factory.SeedAccount();
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsJsonAsync($"/api/pricing/accounts/{trial.Id}/discount",
            new { percentOff = 10, months = 1, reason = "Referral" })).StatusCode);
        var pending = await factory.WithDb(db => PricingEndpoints.PendingDiscountCouponAsync(db, trial.Id, CancellationToken.None));
        Assert.NotNull(pending);
    }

    [Fact]
    public async Task Policies_round_trip_with_the_exact_setting_keys()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var defaults = await Json(await owner.GetAsync("/api/pricing/policies"));
        Assert.Equal(14, defaults.GetProperty("trialDays").GetInt32());
        Assert.Equal(7, defaults.GetProperty("graceDays").GetInt32());
        Assert.True(defaults.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.Equal(1, defaults.GetProperty("includedLocations").GetInt32());

        var put = await owner.PutAsJsonAsync("/api/pricing/policies", new
        {
            trialDays = 14, graceDays = 10, cancelAtPeriodEnd = false, includedLocations = 2, extraLocationCents = 2500,
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var settings = await factory.WithDb(db => db.BillingSettings.Where(s => s.Key.StartsWith("Policy:"))
            .ToDictionaryAsync(s => s.Key, s => s.Value));
        Assert.Equal("14", settings["Policy:TrialDays"]);
        Assert.Equal("10", settings["Policy:GraceDays"]);
        Assert.Equal("false", settings["Policy:CancelAtPeriodEnd"]);
        Assert.Equal("2", settings["Policy:IncludedLocations"]);
        // Price is by practitioners only: an extra-location price is no longer kept.
        Assert.False(settings.ContainsKey("Policy:ExtraLocationCents"));

        var back = await Json(await owner.GetAsync("/api/pricing/policies"));
        Assert.Equal(14, back.GetProperty("trialDays").GetInt32());
        Assert.False(back.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.False(back.TryGetProperty("extraLocationCents", out _));

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/pricing/policies", new { trialDays = 0 })).StatusCode);
        Assert.Single(await factory.WithDb(db => db.AuditEvents.Where(e => e.Action == PricingAuditActions.Policies).ToListAsync()));
    }

    [Fact]
    public async Task Add_ons_are_created_deactivated_and_synced_to_stripe()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var created = await owner.PostAsJsonAsync("/api/pricing/addons",
            new { code = "ai-500", name = "500 AI credits", kind = "ai-credits", quantity = 500, priceExGstCents = 2000 });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await Json(created)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/pricing/addons",
            new { code = "AI-500", name = "Again", kind = "ai-credits", quantity = 500, priceExGstCents = 2000 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/pricing/addons",
            new { code = "SMS-1", name = "SMS", kind = "sms-credits", priceExGstCents = 2000 })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/pricing/addons/sync", null)).StatusCode);
        var price = Assert.Single(factory.Stripe.AddOnPrices);
        Assert.Equal(("prod_addon_AI-500", "AI-500", 2000L, false), (price.ProductId, price.Code, price.Amount, price.Recurring));

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/pricing/addons/{id}", new { active = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsync("/api/pricing/addons/sync", null)).StatusCode);
        Assert.Contains(price.PriceId, factory.Stripe.ArchivedPrices);
        var list = await Json(await owner.GetAsync("/api/pricing/addons"));
        Assert.False(list.GetProperty("addOns")[0].GetProperty("active").GetBoolean());
    }
}
