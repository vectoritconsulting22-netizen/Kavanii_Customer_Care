using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Retention;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 6 churn-risk rules with no database: each warning sign, the cap, the bands and the suggestions.</summary>
public sealed class RetentionRuleTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    private static RetentionInputs Healthy(string status = BillingStatuses.Active) => new(status, false, Now.AddDays(20), null,
        null, 0, false, false, null, null, null, null, 0, 0, null, null);

    [Fact]
    public void A_healthy_customer_scores_zero_and_needs_nothing()
    {
        var s = RetentionRules.Score(Healthy(), Now);
        Assert.Equal(0, s.Score);
        Assert.Equal(RetentionBands.Low, s.Band);
        Assert.Empty(s.Reasons);
        Assert.Equal(["Nothing needed now."], s.Actions);
        Assert.Null(s.SuggestedOffer);
    }

    [Fact]
    public void A_scheduled_cancellation_says_why_and_suggests_an_offer_that_fits_the_reason()
    {
        var expensive = RetentionRules.Score(Healthy(BillingStatuses.CancellationScheduled) with
        {
            CancellationReason = CancellationReasons.TooExpensive,
        }, Now);
        Assert.Equal(RetentionRules.CancellationPoints, expensive.Score);
        Assert.Equal(RetentionBands.Medium, expensive.Band);
        Assert.Contains("too expensive", expensive.Reasons[0].Label);
        Assert.Equal(RetentionOfferKinds.PercentOff, expensive.SuggestedOffer);

        var closing = RetentionRules.Score(Healthy() with { CancelAtPeriodEnd = true, CancellationReason = CancellationReasons.Closing }, Now);
        Assert.Null(closing.SuggestedOffer);
        Assert.Contains(closing.Actions, a => a.Contains("export"));

        // With two failed payments as well, it's high risk.
        var both = RetentionRules.Score(Healthy(BillingStatuses.CancellationScheduled) with { PaymentFailures180Days = 2 }, Now);
        Assert.Equal(65, both.Score);
        Assert.Equal(RetentionBands.High, both.Band);
    }

    [Fact]
    public void Payment_trouble_now_and_before_both_count()
    {
        var grace = RetentionRules.Score(Healthy(BillingStatuses.GracePeriod) with
        {
            GraceEndsUtc = Now.AddDays(3), GraceOrSuspendedLastYear = true,
        }, Now);
        Assert.Equal(RetentionRules.GracePoints, grace.Score); // the history point isn't added for the current grace
        Assert.Equal(RetentionOfferKinds.ExtendedGrace, grace.SuggestedOffer);

        var pastDue = RetentionRules.Score(Healthy(BillingStatuses.PastDue) with { PaymentFailures180Days = 1 }, Now);
        Assert.Equal(RetentionRules.PastDuePoints, pastDue.Score); // the current failure isn't counted twice

        var history = RetentionRules.Score(Healthy() with { PaymentFailures180Days = 1, GraceOrSuspendedLastYear = true }, Now);
        Assert.Equal(RetentionRules.OneFailurePoints + RetentionRules.GraceHistoryPoints, history.Score);
    }

    [Theory]
    [InlineData(100, 40, RetentionRules.BigUsageDropPoints)] // down 60%
    [InlineData(100, 70, RetentionRules.UsageDropPoints)]    // down 30%
    [InlineData(100, 80, 0)]                                 // down 20%: normal
    [InlineData(10, 0, 0)]                                   // too few texts to compare
    public void A_drop_in_texts_sent_counts_when_it_is_big_enough(int before, int now, int points)
    {
        var s = RetentionRules.Score(Healthy() with { SmsLast30Days = now, PreviousSmsLast30Days = before }, Now);
        Assert.Equal(points, s.Score);
        if (points > 0) Assert.Equal(RetentionOfferKinds.FreeCredits, s.SuggestedOffer);
    }

    [Fact]
    public void Staff_tickets_quiet_spells_downgrades_and_price_rises_add_up_and_are_capped()
    {
        var s = RetentionRules.Score(Healthy() with
        {
            ActiveStaff = 2, PreviousActiveStaff = 5, Tickets90Days = 4, Severe90Days = 3, LastActiveUtc = Now.AddDays(-9),
            Downgraded90Days = true, LegacyPriceUntilUtc = Now.AddDays(30),
        }, Now);
        Assert.Equal(RetentionRules.FewerStaffPoints + RetentionRules.SomeTicketsPoints + 2 * RetentionRules.SevereTicketPoints +
                     RetentionRules.QuietWeekPoints + RetentionRules.DowngradePoints + RetentionRules.LegacyEndingPoints, s.Score);
        Assert.Equal(new[] { "staff", "tickets", "severe-tickets", "quiet", "downgrade", "price-rise" }.Order(), s.Reasons.Select(r => r.Code).Order());

        var worst = RetentionRules.Score(Healthy(BillingStatuses.CancellationScheduled) with
        {
            PaymentFailures180Days = 3, Downgraded90Days = true, Tickets90Days = 9, LastActiveUtc = Now.AddDays(-30),
        }, Now);
        Assert.Equal(100, worst.Score);

        // A legacy price ending far away doesn't count yet.
        Assert.Equal(0, RetentionRules.Score(Healthy() with { LegacyPriceUntilUtc = Now.AddDays(200) }, Now).Score);
    }

    [Fact]
    public void Reasons_survive_being_stored()
    {
        var reasons = new[] { new RetentionReason("usage", "Texts fell | a lot", 20), new RetentionReason("staff", "Fewer staff", 10) };
        var back = RetentionRules.DecodeReasons(RetentionRules.EncodeReasons(reasons));
        Assert.Equal(2, back.Count);
        Assert.Equal("Texts fell / a lot", back[0].Label);
        Assert.Equal(10, back[1].Points);
        Assert.Empty(RetentionRules.DecodeReasons(null));
    }

    [Theory]
    [InlineData("Too expensive for us now", CancellationReasons.TooExpensive)]
    [InlineData("reason: not_using", CancellationReasons.NotUsing)]
    [InlineData("We're switching to another product", CancellationReasons.Switching)]
    [InlineData("Customer cancelled from Kavanii settings.", null)]
    [InlineData(null, null)]
    public void Cancellation_reasons_are_read_from_the_change_log(string? text, string? code) =>
        Assert.Equal(code, HistoryCancellationReasonSource.Parse(text));

    [Fact]
    public void A_move_to_a_cheaper_plan_is_a_downgrade()
    {
        var plans = Plan.Seed.ToDictionary(p => p.Code);
        Assert.True(RetentionSignalService.IsDowngrade("KAV105", "KAV102", plans));
        Assert.False(RetentionSignalService.IsDowngrade("KAV102", "KAV105", plans));
        Assert.False(RetentionSignalService.IsDowngrade(null, "KAV102", plans));
    }
}

/// <summary>Phase 6 Retention page and offers through the API, including the D16 second approver.</summary>
public sealed class RetentionApiTests
{
    private static BackOfficeFactory WithKavanii(StubKavanii kavanii)
    {
        var f = new BackOfficeFactory { KavaniiHandler = kavanii };
        f.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        f.Settings["Kavanii:ClientId"] = "backoffice";
        f.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return f;
    }

    private static Task<BillingAccount> Paying(BackOfficeFactory f, string plan = "KAV102", string status = BillingStatuses.Active,
        Action<BillingAccount>? change = null) =>
        f.SeedAccount(a =>
        {
            a.Status = status;
            a.PlanCode = plan;
            a.TrialEndsUtc = null;
            a.CreatedUtc = DateTime.UtcNow.AddDays(-200);
            a.FirstPaidUtc = DateTime.UtcNow.AddDays(-190);
            a.StripeSubscriptionId = "sub_" + Guid.NewGuid().ToString("N")[..8];
            change?.Invoke(a);
        });

    private static async Task<JsonElement> Offer(HttpClient client, Guid accountId, object body, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var response = await client.PostAsJsonAsync($"/api/retention/accounts/{accountId}/offers", body);
        Assert.Equal(expected, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    [Fact]
    public async Task The_page_lists_paying_customers_at_risk_with_reasons_and_actions()
    {
        using var f = new BackOfficeFactory();
        var leaving = await Paying(f, status: BillingStatuses.CancellationScheduled, change: a => a.CancelAtPeriodEnd = true);
        await f.WithDb(async db =>
        {
            db.SubscriptionChanges.Add(new SubscriptionChange
            {
                AccountId = leaving.Id, Field = SubscriptionChangeFields.Status, OldValue = BillingStatuses.Active,
                NewValue = BillingStatuses.CancellationScheduled, Reason = "Too expensive", ChangedUtc = DateTime.UtcNow.AddDays(-2),
            });
            return await db.SaveChangesAsync();
        });
        var fine = await Paying(f);
        await f.SeedAccount(); // a trial: not scored

        var client = await f.SignedInClient(StaffRole.Sales);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/retention/");
        Assert.Equal(1, list.GetProperty("medium").GetInt32());
        Assert.Equal(1, list.GetProperty("low").GetInt32());
        Assert.False(list.GetProperty("canEdit").GetBoolean()); // Sales can look, not make offers
        var row = Assert.Single(list.GetProperty("accounts").EnumerateArray());
        Assert.Equal(leaving.Id, row.GetProperty("accountId").GetGuid());
        Assert.Equal(RetentionRules.CancellationPoints, row.GetProperty("score").GetInt32());
        Assert.Equal(CancellationReasons.TooExpensive, row.GetProperty("cancellationReason").GetString());
        Assert.Equal(RetentionOfferKinds.PercentOff, row.GetProperty("suggestedOffer").GetString());
        Assert.Contains(row.GetProperty("actions").EnumerateArray(), a => a.GetString()!.Contains("discount"));
        Assert.Equal(8500, list.GetProperty("mrrAtRiskCents").GetInt64());

        var all = await client.GetFromJsonAsync<JsonElement>("/api/retention/?band=all");
        Assert.Equal(2, all.GetProperty("accounts").GetArrayLength());
        var detail = await client.GetFromJsonAsync<JsonElement>($"/api/retention/accounts/{fine.Id}");
        Assert.Equal(0, detail.GetProperty("account").GetProperty("score").GetInt32());

        // Sales can't make offers or run the check.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/retention/run", new { })).StatusCode);
        await Offer(client, leaving.Id, new { kind = "percent-off", percentOff = 10, months = 3, reason = "Stay" }, HttpStatusCode.Forbidden);

        // Support can't see the page at all; nor can Marketing.
        var support = await f.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/retention/")).StatusCode);
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.Forbidden, (await marketing.GetAsync("/api/retention/")).StatusCode);
    }

    [Fact]
    public async Task A_drop_in_usage_against_a_month_ago_shows_as_a_reason()
    {
        var kavanii = new StubKavanii();
        using var f = WithKavanii(kavanii);
        var account = await Paying(f);
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "active"));
        kavanii.Activity[account.PracticeId] = new StubKavanii.Usage(2, 3, 1, 30);
        await f.WithDb(async db =>
        {
            db.Set<RetentionUsageReading>().Add(new RetentionUsageReading
            {
                AccountId = account.Id, SmsLast30Days = 100, ActiveStaff = 4, Utc = DateTime.UtcNow.AddDays(-30),
            });
            // Older than we keep: removed on the next run.
            db.Set<RetentionUsageReading>().Add(new RetentionUsageReading
            {
                AccountId = account.Id, SmsLast30Days = 1, ActiveStaff = 1, Utc = DateTime.UtcNow.AddDays(-200),
            });
            return await db.SaveChangesAsync();
        });

        var client = await f.SignedInClient(StaffRole.Billing);
        var run = await (await client.PostAsJsonAsync("/api/retention/run", new { })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, run.GetProperty("scored").GetInt32());
        Assert.Equal(1, run.GetProperty("usageRead").GetInt32());

        var list = await client.GetFromJsonAsync<JsonElement>("/api/retention/?band=all");
        var row = Assert.Single(list.GetProperty("accounts").EnumerateArray());
        var codes = row.GetProperty("reasons").EnumerateArray().Select(r => r.GetProperty("code").GetString()).ToList();
        Assert.Contains("usage", codes); // 100 to 30 texts
        Assert.Contains("staff", codes); // 4 to 3 staff
        Assert.Equal(RetentionRules.BigUsageDropPoints + RetentionRules.FewerStaffPoints, row.GetProperty("score").GetInt32());
        Assert.Equal(30, row.GetProperty("smsLast30Days").GetInt32());
        Assert.Equal(100, row.GetProperty("previousSmsLast30Days").GetInt32());

        var readings = await f.WithDb(db => db.Set<RetentionUsageReading>().AsNoTracking().CountAsync());
        Assert.Equal(2, readings); // the month-old one and today's
        Assert.Equal(1, await f.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == RetentionAuditActions.Run)));
    }

    [Fact]
    public async Task A_small_discount_from_Billing_goes_on_straight_away()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f);
        var billing = await f.SignedInClient(StaffRole.Billing);

        var result = await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 10, months = 3, reason = "Price worry" });
        var offer = result.GetProperty("offer");
        Assert.Equal(RetentionOfferStatuses.Applied, offer.GetProperty("status").GetString());
        Assert.Equal(2550, offer.GetProperty("valueCents").GetInt64()); // $85 x 10% x 3
        Assert.Contains("Stripe subscription", result.GetProperty("message").GetString());
        var applied = Assert.Single(f.Stripe.AppliedCoupons);
        Assert.Equal(account.StripeSubscriptionId, applied.SubscriptionId);
        var discount = await f.WithDb(db => db.Set<CustomerDiscount>().AsNoTracking().SingleAsync(d => d.BillingAccountId == account.Id));
        Assert.Equal(10m, discount.PercentOff);
        Assert.True(discount.AppliedToSubscription);

        // Recording what happened.
        var id = offer.GetProperty("id").GetGuid();
        var outcome = await billing.PutAsJsonAsync($"/api/retention/offers/{id}/outcome", new { outcome = "stayed", note = "Renewed" });
        Assert.Equal(HttpStatusCode.OK, outcome.StatusCode);
        Assert.Equal("stayed", (await outcome.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("outcome").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PutAsJsonAsync($"/api/retention/offers/{id}/outcome", new { outcome = "maybe" })).StatusCode);
    }

    [Fact]
    public async Task Offers_over_200_dollars_need_a_Platform_Owner_who_did_not_ask_for_it()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f, plan: "KAV107"); // $265 a month
        var billing = await f.SignedInClient(StaffRole.Billing);

        var result = await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 20, months = 6, reason = "Big customer" });
        var offer = result.GetProperty("offer");
        var id = offer.GetProperty("id").GetGuid();
        Assert.Equal(RetentionOfferStatuses.PendingApproval, offer.GetProperty("status").GetString());
        Assert.Equal(31800, offer.GetProperty("valueCents").GetInt64()); // $265 x 20% x 6
        Assert.Equal(Perms.PricesEdit, offer.GetProperty("approverPermission").GetString());
        Assert.False(offer.GetProperty("canDecide").GetBoolean());
        Assert.True(offer.GetProperty("canWithdraw").GetBoolean());
        Assert.Empty(f.Stripe.Coupons); // nothing happens until it's approved

        // The person who asked can't approve it, and another Billing person isn't enough.
        var own = await billing.PostAsJsonAsync($"/api/retention/offers/{id}/approve", new { note = "ok" });
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        var otherBilling = await f.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await otherBilling.PostAsJsonAsync($"/api/retention/offers/{id}/approve", new { note = "ok" })).StatusCode);

        // A Platform Owner sees it waiting and approves it.
        var owner = await f.SignedInClient(StaffRole.PlatformOwner);
        var list = await owner.GetFromJsonAsync<JsonElement>("/api/retention/");
        var pending = Assert.Single(list.GetProperty("pendingApprovals").EnumerateArray());
        Assert.True(pending.GetProperty("canDecide").GetBoolean());
        var approved = await owner.PostAsJsonAsync($"/api/retention/offers/{id}/approve", new { note = "Worth keeping" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var body = await approved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(RetentionOfferStatuses.Applied, body.GetProperty("offer").GetProperty("status").GetString());
        Assert.Single(f.Stripe.AppliedCoupons);
        var discount = await f.WithDb(db => db.Set<CustomerDiscount>().AsNoTracking().SingleAsync(d => d.BillingAccountId == account.Id));
        Assert.Contains("approved by", discount.CreatedBy);

        // Approving twice does nothing.
        Assert.Equal(HttpStatusCode.Conflict,
            (await owner.PostAsJsonAsync($"/api/retention/offers/{id}/approve", new { })).StatusCode);
        Assert.Equal(1, await f.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == RetentionAuditActions.Approve)));
    }

    [Fact]
    public async Task Not_even_a_Platform_Owner_approves_their_own_big_offer()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f, plan: "KAV107");
        var owner = await f.SignedInClient(StaffRole.PlatformOwner);
        var result = await Offer(owner, account.Id, new { kind = "percent-off", percentOff = 50, months = 3, reason = "Rescue" });
        var id = result.GetProperty("offer").GetProperty("id").GetGuid();
        Assert.Equal(RetentionOfferStatuses.PendingApproval, result.GetProperty("offer").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict,
            (await owner.PostAsJsonAsync($"/api/retention/offers/{id}/approve", new { })).StatusCode);

        // Another Platform Owner turns it down; a note is needed.
        var second = await f.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await second.PostAsJsonAsync($"/api/retention/offers/{id}/reject", new { note = " " })).StatusCode);
        var rejected = await second.PostAsJsonAsync($"/api/retention/offers/{id}/reject", new { note = "Too much off" });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal(RetentionOfferStatuses.Rejected, (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Empty(f.Stripe.Coupons);
    }

    [Fact]
    public async Task Over_20_percent_needs_a_Platform_Owner_even_when_it_is_cheap()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f, plan: "KAV101"); // $40 a month
        var billing = await f.SignedInClient(StaffRole.Billing);
        var result = await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 25, months = 1, reason = "One month" });
        var offer = result.GetProperty("offer");
        Assert.Equal(1000, offer.GetProperty("valueCents").GetInt64());
        Assert.Equal(RetentionOfferStatuses.PendingApproval, offer.GetProperty("status").GetString());
        Assert.Equal(Perms.PricesEdit, offer.GetProperty("approverPermission").GetString());

        // The person who asked can withdraw it while it waits.
        var id = offer.GetProperty("id").GetGuid();
        var withdrawn = await billing.PostAsJsonAsync($"/api/retention/offers/{id}/withdraw", new { });
        Assert.Equal(RetentionOfferStatuses.Withdrawn, (await withdrawn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_sales_manager_offer_needs_someone_in_Billing()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f);
        var salesManager = await f.SignedInClientAs(new Guid("6b1c0f0e-0000-4000-8000-00000000000b"));
        var result = await Offer(salesManager, account.Id, new { kind = "percent-off", percentOff = 10, months = 2, reason = "Asked nicely" });
        var offer = result.GetProperty("offer");
        Assert.Equal(RetentionOfferStatuses.PendingApproval, offer.GetProperty("status").GetString());
        Assert.Equal(Perms.BillingEdit, offer.GetProperty("approverPermission").GetString());

        var billing = await f.SignedInClient(StaffRole.Billing);
        var approved = await billing.PostAsJsonAsync($"/api/retention/offers/{offer.GetProperty("id").GetGuid()}/approve", new { });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Single(f.Stripe.AppliedCoupons);
    }

    [Fact]
    public async Task More_time_to_pay_moves_the_grace_end_and_tells_Kavanii()
    {
        using var f = new BackOfficeFactory();
        var graceEnds = DateTime.UtcNow.AddDays(3);
        var account = await Paying(f, status: BillingStatuses.GracePeriod, change: a => a.GraceEndsUtc = graceEnds);
        var active = await Paying(f);
        var billing = await f.SignedInClient(StaffRole.Billing);

        await Offer(billing, active.Id, new { kind = "extended-grace", graceDays = 7, reason = "Waiting on funds" }, HttpStatusCode.Conflict);
        await Offer(billing, account.Id, new { kind = "extended-grace", graceDays = 30, reason = "Too long" }, HttpStatusCode.BadRequest);
        var result = await Offer(billing, account.Id, new { kind = "extended-grace", graceDays = 7, reason = "Waiting on funds" });
        Assert.Equal(RetentionOfferStatuses.Applied, result.GetProperty("offer").GetProperty("status").GetString());

        var after = await f.Account(account.PracticeId);
        Assert.Equal(graceEnds.AddDays(7), after.GraceEndsUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.True(await f.WithDb(db => db.KavaniiOutbox.AnyAsync(o => o.PracticeId == account.PracticeId)));
        var change = await f.WithDb(db => db.SubscriptionChanges.AsNoTracking().Where(c => c.AccountId == account.Id).ToListAsync());
        Assert.DoesNotContain(change, c => c.ChangedUtc > DateTime.UtcNow.AddMinutes(-1)); // grace moved, status unchanged
    }

    [Fact]
    public async Task Free_credits_for_a_paying_customer_use_Kavanii_credit_adjust_once()
    {
        var kavanii = new StubKavanii();
        using var f = WithKavanii(kavanii);
        var account = await Paying(f);
        var billing = await f.SignedInClient(StaffRole.Billing);

        var result = await Offer(billing, account.Id, new { kind = "free-credits", credits = 500, reason = "Try the AI notes" });
        var offer = result.GetProperty("offer");
        Assert.Equal(RetentionOfferStatuses.Applied, offer.GetProperty("status").GetString());
        // 500 x 2c including GST (Billing money settings) = $10.00, $9.09 before GST.
        Assert.Equal(909, offer.GetProperty("valueCents").GetInt64());
        var (path, body) = Assert.Single(kavanii.Adjusts);
        Assert.Equal($"/service/v1/practices/{account.PracticeId}/credits/adjust", path);
        Assert.Equal(500, body.GetProperty("credits").GetInt32());
        Assert.StartsWith(RetentionOfferService.ReferencePrefix, body.GetProperty("reference").GetString());
        Assert.Contains("Balance", result.GetProperty("message").GetString());

        // The most one offer gives (10,000 credits) is exactly the $200 (inc GST) limit, so it still goes ahead.
        var big = await Offer(billing, account.Id, new { kind = "free-credits", credits = 10_000, reason = "Lots" });
        Assert.Equal(RetentionOfferStatuses.Applied, big.GetProperty("offer").GetProperty("status").GetString());
        Assert.Equal(2, kavanii.Adjusts.Count);
    }

    [Fact]
    public async Task When_Kavanii_cannot_add_credits_yet_the_offer_says_so_and_nothing_is_added()
    {
        var kavanii = new StubKavanii { SupportsAdjust = false };
        using var f = WithKavanii(kavanii);
        var account = await Paying(f);
        var billing = await f.SignedInClient(StaffRole.Billing);

        var result = await Offer(billing, account.Id, new { kind = "free-credits", credits = 100, reason = "Try it" });
        Assert.Equal(RetentionOfferStatuses.Failed, result.GetProperty("offer").GetProperty("status").GetString());
        Assert.Contains("doesn't have this way of adding credits", result.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Bad_offers_are_explained()
    {
        using var f = new BackOfficeFactory();
        var account = await Paying(f);
        var gone = await Paying(f, status: BillingStatuses.Cancelled);
        var billing = await f.SignedInClient(StaffRole.Billing);
        await Offer(billing, account.Id, new { kind = "free-lunch", reason = "x" }, HttpStatusCode.BadRequest);
        await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 10, months = 3, reason = "" }, HttpStatusCode.BadRequest);
        await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 10, months = 13, reason = "x" }, HttpStatusCode.BadRequest);
        await Offer(billing, account.Id, new { kind = "percent-off", percentOff = 10.555, months = 3, reason = "x" }, HttpStatusCode.BadRequest);
        await Offer(billing, account.Id, new { kind = "free-credits", credits = 0, reason = "x" }, HttpStatusCode.BadRequest);
        await Offer(billing, gone.Id, new { kind = "percent-off", percentOff = 10, months = 3, reason = "x" }, HttpStatusCode.Conflict);
        await Offer(billing, Guid.NewGuid(), new { kind = "percent-off", percentOff = 10, months = 3, reason = "x" }, HttpStatusCode.NotFound);
        Assert.Empty(f.Stripe.Coupons);
    }
}
