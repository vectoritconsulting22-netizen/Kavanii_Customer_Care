using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 3, pricing and features: pricing models (by practitioners only), the feature matrix and scheduled price moves.</summary>
public sealed class PricingPhase3Tests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static BackOfficeFactory WithKavanii(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static Task<BillingAccount> Paying(BackOfficeFactory factory, string interval = "month",
        Action<BillingAccount>? change = null) =>
        factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.Interval = interval;
            a.TrialEndsUtc = null;
            a.StripeCustomerId = "cus_" + a.PracticeId.ToString("N")[..8];
            a.StripeSubscriptionId = "sub_" + a.PracticeId.ToString("N")[..8];
            a.StripePriceId = interval == "year" ? "price_KAV102_year" : "price_KAV102_month";
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
            change?.Invoke(a);
        });

    private static async Task<T> Run<T>(BackOfficeFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    // ---------- Maths ----------

    [Fact]
    public void Unit_maths()
    {
        Assert.Equal(8500, BillingMath.UnitChargeExGst(8500, 5, 1500, 3));
        Assert.Equal(8500 + 2 * 1500, BillingMath.UnitChargeExGst(8500, 5, 1500, 7));
        Assert.Equal(8500, BillingMath.UnitChargeExGst(8500, 5, -100, 9));
        Assert.Equal(50m, BillingMath.MonthlyEffectCents(600, BillingIntervals.Year));
        Assert.Equal(new DateTime(2027, 3, 15), PricingEndpoints.FirstRenewalOnOrAfter(new DateTime(2027, 1, 15), new DateTime(2027, 3, 1), "month"));
        Assert.Equal(new DateTime(2027, 6, 1), PricingEndpoints.FirstRenewalOnOrAfter(new DateTime(2027, 6, 1), new DateTime(2027, 3, 1), "year"));
    }

    [Fact]
    public void The_plan_item_is_found_whatever_order_stripe_lists_the_items_in()
    {
        var addOn = new Stripe.SubscriptionItem
        {
            Id = "si_addon", Quantity = 2,
            Price = new Stripe.Price { Id = "price_addon", Metadata = new Dictionary<string, string> { ["addon_code"] = "SMS-500" } },
        };
        var plan = new Stripe.SubscriptionItem
        {
            Id = "si_plan", Quantity = 1,
            Price = new Stripe.Price
            {
                Id = "price_plan", Recurring = new Stripe.PriceRecurring { Interval = "month" },
                Metadata = new Dictionary<string, string> { ["plan_code"] = "KAV102" },
            },
        };
        var sub = new Stripe.Subscription
        {
            Id = "sub_1", Status = "active", CustomerId = "cus_1",
            Items = new Stripe.StripeList<Stripe.SubscriptionItem> { Data = [addOn, plan] },
        };
        var mapped = StripeGateway.Map(sub);
        Assert.Equal(("price_plan", "KAV102", "month"), (mapped.PriceId, mapped.PlanCode, mapped.Interval));
        Assert.Equal("si_plan", StripeGateway.PlanItem(sub)!.Id);
    }

    // ---------- Price is by practitioners only (Platform Owner, 7 Dec 2026): no location charge ----------

    [Fact]
    public async Task Kavanii_is_never_sent_location_terms_and_changing_locations_included_sends_nothing()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedAccount();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var r = await owner.PutAsJsonAsync("/api/pricing/plans/KAV102", new { includedLocations = 2, extraLocationCents = 4500 });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var plan = await Json(r);
        Assert.False(plan.TryGetProperty("extraLocationCents", out _));
        Assert.Empty(await factory.WithDb(db => db.KavaniiOutbox.AsNoTracking().ToListAsync()));

        var json = JsonSerializer.Serialize(BillingService.PayloadFor(new BillingAccount { Status = "active", PlanCode = "KAV102" }),
            BillingService.PayloadJson);
        Assert.DoesNotContain("locationsIncluded", json);
        Assert.DoesNotContain("extraLocationPriceCents", json);
    }

    [Fact]
    public async Task The_practice_facing_subscription_lists_features_and_no_location_charge_for_each_plan()
    {
        using var factory = new BackOfficeFactory();
        var account = await factory.SeedAccount();
        var client = await factory.ReadOnlyServiceClient();

        var body = await Json(await client.GetAsync($"/api/v1/practices/{account.PracticeId}/subscription"));
        var plans = body.GetProperty("plans").EnumerateArray().ToList();
        Assert.Equal(5, plans.Count);
        var kav102 = plans.Single(p => p.GetProperty("code").GetString() == "KAV102");
        Assert.False(kav102.TryGetProperty("locationsIncluded", out _));
        Assert.False(kav102.TryGetProperty("extraLocationMonthlyExGst", out _));
        var features = kav102.GetProperty("features").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.Equal(FeatureCatalogue.Seed.Length, features.Count);
        Assert.Equal("Appointments and calendar", features[0]);
        Assert.Contains("Medicare, DVA and health fund claiming", features);
        Assert.Contains("AI features (paid with credits)", features);
    }

    [Fact]
    public async Task Changing_the_billing_period_makes_no_extra_location_call()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var account = await Paying(factory);
        var client = await factory.BillingServiceClient();

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{account.PracticeId}/checkout",
            new { planCode = "KAV102", interval = "year", returnUrl = BackOfficeFactory.ReturnUrl });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(["ChangeSubscriptionPrice"], factory.Stripe.Calls.Where(c => c != "GetSubscription").ToList());
        Assert.Equal("year", (await factory.Account(account.PracticeId)).Interval);
    }

    // ---------- Pricing model ----------

    [Fact]
    public async Task Plans_are_priced_per_practitioner_and_per_resident_is_not_offered_yet()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var list = await Json(await owner.GetAsync("/api/pricing/plans"));
        var first = list.GetProperty("plans")[0];
        Assert.Equal(("per_practitioner", "practitioner"), (first.GetProperty("pricingModel").GetString(), first.GetProperty("unitLabel").GetString()));

        var resident = await owner.PutAsJsonAsync("/api/pricing/plans/KAV101", new { pricingModel = "per_resident" });
        Assert.Equal(HttpStatusCode.BadRequest, resident.StatusCode);
        Assert.Contains("coming later", (await Json(resident)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/pricing/plans/KAV101", new { pricingModel = "per_seat" })).StatusCode);

        var unit = await owner.PutAsJsonAsync("/api/pricing/plans/KAV101", new { unitLabel = "clinician" });
        Assert.Equal("clinician", (await Json(unit)).GetProperty("unitLabel").GetString());
        Assert.Equal("per_practitioner", (await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV101"))).PricingModel);
        Assert.Contains("unit", (await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == "KAV101").Select(e => e.Detail).ToListAsync())).Last());
    }

    // ---------- Features ----------

    [Fact]
    public async Task Every_plan_starts_with_every_core_feature()
    {
        using var factory = new BackOfficeFactory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var matrix = await Json(await billing.GetAsync("/api/pricing/features"));
        var features = matrix.GetProperty("features").EnumerateArray().ToList();
        Assert.Equal(FeatureCatalogue.Seed.Length, features.Count);
        Assert.All(features, f => Assert.Equal("core", f.GetProperty("kind").GetString()));
        foreach (var plan in matrix.GetProperty("plans").EnumerateArray())
            Assert.Equal(features.Count, plan.GetProperty("featureKeys").GetArrayLength());

        // Only a Platform Owner changes them.
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync("/api/pricing/features",
            new { key = "aged-care", name = "Aged care", group = "Clinical", kind = "add_on" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync("/api/pricing/plans/KAV101/features/telehealth/remove",
            new { grandfather = true, reason = "x" })).StatusCode);
    }

    [Fact]
    public async Task A_feature_never_leaves_customers_who_have_it()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var customer = await factory.SeedAccount(a => a.PlanCode = "KAV105");
        await factory.SeedAccount(a => { a.PlanCode = "KAV105"; a.Status = BillingStatuses.Cancelled; });

        var refused = await owner.PostAsJsonAsync("/api/pricing/plans/KAV105/features/telehealth/remove", new { });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("1 customer is on this plan", (await Json(refused)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/pricing/plans/KAV105/features/telehealth/remove",
            new { grandfather = true })).StatusCode);

        var removed = await owner.PostAsJsonAsync("/api/pricing/plans/KAV105/features/telehealth/remove",
            new { grandfather = true, reason = "Moving telehealth to a paid add-on later" });
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal(1, (await Json(removed)).GetProperty("customersKeepingIt").GetInt32());
        var kept = await factory.WithDb(db => db.Set<FeatureGrandfather>().SingleAsync());
        Assert.Equal((customer.Id, "telehealth", "KAV105"), (kept.AccountId, kept.FeatureKey, kept.PlanCode));

        var matrix = await Json(await owner.GetAsync("/api/pricing/features"));
        var kav105 = matrix.GetProperty("plans").EnumerateArray().Single(p => p.GetProperty("code").GetString() == "KAV105");
        Assert.DoesNotContain("telehealth", kav105.GetProperty("featureKeys").EnumerateArray().Select(k => k.GetString()));
        Assert.Equal(1, matrix.GetProperty("grandfathered")[0].GetProperty("customers").GetInt32());

        // A plan nobody is on loses it straight away; adding it back works.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/pricing/plans/KAV107/features/telehealth/remove", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsync("/api/pricing/plans/KAV105/features/telehealth", null)).StatusCode);
        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target!.Contains("telehealth")).Select(e => e.Action).ToListAsync());
        Assert.Equal(2, actions.Count(a => a == PricingAuditActions.PlanFeatureRemove));
        Assert.Contains(PricingAuditActions.PlanFeatureAdd, actions);

        // A feature plans include can't be hidden.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PutAsJsonAsync("/api/pricing/features/telehealth", new { active = false })).StatusCode);
    }

    [Fact]
    public async Task A_paid_add_on_feature_starts_in_no_plan_and_a_core_one_in_every_plan()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);

        var addOn = await owner.PostAsJsonAsync("/api/pricing/features",
            new { key = "aged-care", name = "Aged care module", group = "Clinical", kind = "add_on" });
        Assert.Equal(HttpStatusCode.OK, addOn.StatusCode);
        Assert.Equal("Paid add-on", (await Json(addOn)).GetProperty("kindLabel").GetString());
        Assert.Equal(0, await factory.WithDb(db => db.Set<PlanFeatureLink>().CountAsync(l => l.FeatureKey == "aged-care")));

        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/pricing/features",
            new { key = "waitlist", name = "Wait list", group = "Running the practice" })).StatusCode);
        Assert.Equal(5, await factory.WithDb(db => db.Set<PlanFeatureLink>().CountAsync(l => l.FeatureKey == "waitlist")));

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/pricing/features",
            new { key = "waitlist", name = "Again", group = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/pricing/features",
            new { key = "Bad Key", name = "x", group = "x" })).StatusCode);

        var renamed = await owner.PutAsJsonAsync("/api/pricing/features/aged-care", new { kind = "core", name = "Aged care" });
        Assert.Equal("core", (await Json(renamed)).GetProperty("kind").GetString());
        Assert.Equal(3, await factory.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == PricingAuditActions.FeatureSave)));
    }

    // ---------- Scheduled price moves ----------

    private static object Move(string plan, long cents, int daysAhead, string interval = "month") => new
    {
        planCode = plan, interval, newPriceExGstCents = cents, effectiveDate = DateTime.UtcNow.Date.AddDays(daysAhead),
        note = "Yearly review",
    };

    [Fact]
    public async Task A_price_rise_needs_someone_else_to_approve_it()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        await Paying(factory);
        await Paying(factory);
        await Paying(factory, "year");

        var created = await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 9000, 45));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var move = await Json(created);
        var id = move.GetProperty("id").GetGuid();
        Assert.Equal("pending-approval", move.GetProperty("status").GetString());
        Assert.True(move.GetProperty("isRise").GetBoolean());
        Assert.Equal(2, move.GetProperty("affectedCustomers").GetInt32());
        Assert.Equal(1000, move.GetProperty("monthlyRevenueEffectCents").GetInt64());
        Assert.False(move.GetProperty("canApprove").GetBoolean());
        Assert.Equal(DateTime.UtcNow.Date.AddDays(15), move.GetProperty("notifyByUtc").GetDateTime().Date);

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/pricing/price-moves/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsync($"/api/pricing/price-moves/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV101", 3000, 45))).StatusCode);

        var list = await Json(await admin.GetAsync("/api/pricing/price-moves"));
        Assert.Equal(30, list.GetProperty("noticeDays").GetInt32());
        Assert.True(list.GetProperty("items")[0].GetProperty("canApprove").GetBoolean());

        var approved = await admin.PostAsync($"/api/pricing/price-moves/{id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var body = await Json(approved);
        Assert.Equal(("scheduled", "Test Admin"), (body.GetProperty("status").GetString(), body.GetProperty("approvedBy").GetString()));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/pricing/price-moves/{id}/approve", null)).StatusCode);

        var who = await Json(await admin.GetAsync($"/api/pricing/price-moves/{id}/customers"));
        Assert.Equal(2, who.GetArrayLength());

        var actions = await factory.WithDb(db => db.AuditEvents.Where(e => e.Target == "KAV102 monthly").Select(e => e.Action).ToListAsync());
        Assert.Contains(PricingAuditActions.PriceMoveCreate, actions);
        Assert.Contains(PricingAuditActions.PriceMoveApprove, actions);
    }

    [Fact]
    public async Task Price_moves_need_notice_one_at_a_time_and_drops_need_no_approval()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var tooSoon = await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 9000, 10));
        Assert.Equal(HttpStatusCode.BadRequest, tooSoon.StatusCode);
        Assert.Contains("30 days ahead", (await Json(tooSoon)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 8500, 40))).StatusCode);

        var drop = await Json(await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 8000, 40)));
        Assert.Equal("scheduled", drop.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 9000, 60))).StatusCode);
        // The other billing period is separate.
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 90000, 60, "year"))).StatusCode);

        var cancelled = await owner.PostAsJsonAsync($"/api/pricing/price-moves/{drop.GetProperty("id").GetGuid()}/cancel", new { reason = "Changed our mind" });
        Assert.Equal("cancelled", (await Json(cancelled)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync($"/api/pricing/price-moves/{drop.GetProperty("id").GetGuid()}/cancel", JsonContent.Create(new { }))).StatusCode);

        // The notice is configurable.
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/pricing/price-moves/settings", new { noticeDays = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV101", 3500, 10))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PutAsJsonAsync("/api/pricing/price-moves/settings", new { noticeDays = 400 })).StatusCode);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == PricingAuditActions.PriceMoveCancel)));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == PricingAuditActions.PriceMoveSettings)));
    }

    [Fact]
    public async Task A_rise_turned_down_says_why_and_the_booker_cannot_turn_down_their_own()
    {
        using var factory = new BackOfficeFactory();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var id = (await Json(await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 9500, 45)))).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync($"/api/pricing/price-moves/{id}/reject", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/pricing/price-moves/{id}/reject", new { })).StatusCode);
        var rejected = await Json(await admin.PostAsJsonAsync($"/api/pricing/price-moves/{id}/reject", new { reason = "Too big a jump" }));
        Assert.Equal(("rejected", "Too big a jump"), (rejected.GetProperty("status").GetString(), rejected.GetProperty("rejectedReason").GetString()));
    }

    [Fact]
    public async Task On_the_day_new_sign_ups_get_the_new_price_and_customers_move_at_renewal_without_proration()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var renewsLater = await Paying(factory);
        var renewedBefore = await Paying(factory, change: a => a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(-3));
        var trial = await factory.SeedAccount(a => a.StripeSubscriptionId = "sub_trialing");
        var yearly = await Paying(factory, "year");

        var id = (await Json(await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 8000, 40)))).GetProperty("id").GetGuid();
        // Time passes: the effective date was an hour ago.
        await factory.WithDb(async db =>
        {
            var m = await db.Set<PriceMove>().SingleAsync(x => x.Id == id);
            m.EffectiveUtc = DateTime.UtcNow.AddHours(-1);
            return await db.SaveChangesAsync();
        });

        var result = await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Equal((1, 1, 1, 0), (result.Started, result.Applied, result.Moved, result.Failed));

        var price = Assert.Single(factory.Stripe.KeyedPrices);
        Assert.Equal((8000L, "month", "prod_KAV102"), (price.Request.AmountExGstCents, price.Request.Interval, price.Request.ProductId));
        Assert.Contains($"kbo-price-move-{id:N}", factory.Stripe.IdempotencyKeys);
        var renewal = Assert.Single(factory.Stripe.RenewalPriceChanges);
        Assert.Equal((renewsLater.StripeSubscriptionId, price.Id), (renewal.SubscriptionId, renewal.PriceId));
        Assert.StartsWith($"price-move-{id:N}-", renewal.IdempotencyKey);
        Assert.Empty(factory.Stripe.PriceChanges); // no prorated change
        Assert.Contains("price_KAV102_month", factory.Stripe.ArchivedPrices);

        var plan = await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV102"));
        Assert.Equal((8000L, 85000L, price.Id, false), (plan.MonthlyExGstCents, plan.AnnualExGstCents, plan.StripeMonthlyPriceId, plan.NeedsSync));
        var version = await factory.WithDb(db => db.Set<PlanPriceVersion>().Where(v => v.PlanCode == "KAV102" && v.IsCurrent).SingleAsync());
        Assert.Equal((8000L, price.Id), (version.MonthlyExGstCents, version.StripeMonthlyPriceId));
        Assert.StartsWith("Scheduled price move", version.CreatedBy);

        var history = await factory.WithDb(db => db.SubscriptionChanges.SingleAsync(c => c.Field == SubscriptionChangeFields.Price));
        Assert.Equal((renewsLater.Id, "$85.00", "$80.00"), (history.AccountId, history.OldValue, history.NewValue));
        Assert.Equal(price.Id, (await factory.Account(renewsLater.PracticeId)).StripePriceId);
        Assert.Equal("price_KAV102_month", (await factory.Account(renewedBefore.PracticeId)).StripePriceId);

        // Running again moves nobody twice. Once the early renewer renews, they're moved too.
        await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Single(factory.Stripe.RenewalPriceChanges);
        await factory.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == renewedBefore.Id);
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(27);
            return await db.SaveChangesAsync();
        });
        await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Equal(2, factory.Stripe.RenewalPriceChanges.Count);
        Assert.DoesNotContain(factory.Stripe.RenewalPriceChanges, c => c.SubscriptionId == trial.StripeSubscriptionId || c.SubscriptionId == yearly.StripeSubscriptionId);

        var owners = await Json(await owner.GetAsync("/api/pricing/price-moves"));
        var row = owners.GetProperty("items")[0];
        Assert.Equal(("started", 2, false), (row.GetProperty("status").GetString(), row.GetProperty("moved").GetInt32(),
            row.GetProperty("canCancel").GetBoolean()));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/pricing/price-moves/{id}/cancel", JsonContent.Create(new { }))).StatusCode);

        // Done once every renewal has passed.
        await factory.WithDb(async db =>
        {
            var m = await db.Set<PriceMove>().SingleAsync(x => x.Id == id);
            m.EffectiveUtc = DateTime.UtcNow.AddDays(-40);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(1, (await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None))).Done);
        var actions = await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync());
        foreach (var a in new[] { PricingAuditActions.PriceMoveStart, PricingAuditActions.PriceMoveCustomer, PricingAuditActions.PriceMoveApplied, PricingAuditActions.PriceMoveDone })
            Assert.Contains(a, actions);
    }

    [Fact]
    public async Task A_day_before_customers_move_but_new_sign_ups_keep_the_old_price_until_the_day()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var customer = await Paying(factory, change: a => a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(10));

        var id = (await Json(await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 9000, 40)))).GetProperty("id").GetGuid();
        // Not approved: it never starts.
        await factory.WithDb(async db =>
        {
            var m = await db.Set<PriceMove>().SingleAsync(x => x.Id == id);
            m.EffectiveUtc = DateTime.UtcNow.AddHours(12);
            m.NotifyByUtc = m.EffectiveUtc.Date.AddDays(-30);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(0, (await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None))).Started);
        // Approving after the notify-by day is too late.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/pricing/price-moves/{id}/approve", null)).StatusCode);

        await factory.WithDb(async db =>
        {
            var m = await db.Set<PriceMove>().SingleAsync(x => x.Id == id);
            m.Status = PriceMoveStatuses.Scheduled;
            return await db.SaveChangesAsync();
        });
        var result = await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Equal((1, 0, 1), (result.Started, result.Applied, result.Moved));
        Assert.Equal(customer.StripeSubscriptionId, Assert.Single(factory.Stripe.RenewalPriceChanges).SubscriptionId);
        Assert.Equal(8500, (await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV102"))).MonthlyExGstCents);
    }

    [Fact]
    public async Task A_stripe_failure_is_retried_on_the_next_run()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        await Paying(factory);
        var id = (await Json(await owner.PostAsJsonAsync("/api/pricing/price-moves", Move("KAV102", 8000, 40)))).GetProperty("id").GetGuid();
        await factory.WithDb(async db =>
        {
            var m = await db.Set<PriceMove>().SingleAsync(x => x.Id == id);
            m.EffectiveUtc = DateTime.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });

        factory.Stripe.FailNext.Enqueue("ok for price");
        // The first failure is the price itself: nothing else happens.
        var first = await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Equal((1, 0), (first.Failed, first.Applied));
        Assert.NotNull((await factory.WithDb(db => db.Set<PriceMove>().SingleAsync())).LastError);

        await Run(factory, sp => sp.GetRequiredService<PriceMoveJob>().RunAsync(CancellationToken.None));
        Assert.Single(factory.Stripe.RenewalPriceChanges);
        var row = await factory.WithDb(db => db.Set<PriceMoveAccount>().SingleAsync());
        Assert.Equal(PriceMoveAccountStatuses.Moved, row.Status);
    }
}
