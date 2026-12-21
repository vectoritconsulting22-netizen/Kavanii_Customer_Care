using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Notices;
using Kavanii.BackOffice.Api.Referrals;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The practice referral program (approved 13 Dec 2026, D1 to D8).</summary>
public sealed class ReferralTests
{
    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    /// <summary>A paying practice with a live Stripe subscription and an owner contact.</summary>
    private static async Task<BillingAccount> Paying(BackOfficeFactory f, string name = "Harbourside Dental", string email = "owner@harbourside.test",
        Action<BillingAccount>? change = null)
    {
        var account = await f.SeedAccount(a =>
        {
            a.PracticeName = name;
            a.Status = BillingStatuses.Active;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.TrialEndsUtc = null;
            a.FirstPaidUtc = DateTime.UtcNow.AddMonths(-6);
            change?.Invoke(a);
        });
        await Contact(f, account, email);
        return account;
    }

    private static Task Contact(BackOfficeFactory f, BillingAccount account, string email) => f.WithDb(async db =>
    {
        db.Set<CustomerContact>().Add(new CustomerContact
        {
            AccountId = account.Id, Name = "Owner", Email = email, Role = ContactRoles.Owner, IsPrimary = true,
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        });
        return await db.SaveChangesAsync();
    });

    private static async Task<string> CodeOf(BackOfficeFactory f, BillingAccount account)
    {
        var admin = await f.SignedInClient(StaffRole.Admin);
        var card = await Json(await admin.GetAsync($"/api/referrals/accounts/{account.Id}"));
        return card.GetProperty("code").GetString()!;
    }

    private static async Task<ReferralRunResult> Run(BackOfficeFactory f)
    {
        using var scope = f.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ReferralService>().RunAsync(CancellationToken.None);
    }

    private static Task<Referral> ReferralOf(BackOfficeFactory f, BillingAccount referred) =>
        f.WithDb(db => db.Set<Referral>().AsNoTracking().SingleAsync(r => r.ReferredAccountId == referred.Id));

    private static Task<List<ReferralReward>> RewardsOf(BackOfficeFactory f, Guid referralId) =>
        f.WithDb(db => db.Set<ReferralReward>().AsNoTracking().Where(r => r.ReferralId == referralId).ToListAsync());

    /// <summary>Links by hand as Sales, then moves the referred practice to "paid its first invoice this long ago".</summary>
    private static async Task<BillingAccount> ReferredAndPaid(BackOfficeFactory f, string code, int paidDaysAgo, string email = "owner@newclinic.test")
    {
        var referred = await f.SeedAccount(a =>
        {
            a.PracticeName = "New Clinic " + Guid.NewGuid().ToString("N")[..4];
            a.StripeCustomerId = NewId("cus");
        });
        await Contact(f, referred, email);
        var sales = await f.SignedInClient(StaffRole.Sales);
        var linked = await sales.PostAsJsonAsync("/api/referrals/link", new { referredAccountId = referred.Id, code });
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        await f.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == referred.Id);
            a.Status = BillingStatuses.Active;
            a.StripeSubscriptionId = NewId("sub");
            a.FirstPaidUtc = DateTime.UtcNow.AddDays(-paidDaysAgo);
            return await db.SaveChangesAsync();
        });
        return referred;
    }

    // ---------- Codes and joining ----------

    [Fact]
    public async Task Only_paying_practices_get_a_code_and_Kavanii_sees_the_card()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f);
        var trial = await f.SeedAccount();
        var admin = await f.SignedInClient(StaffRole.Admin);

        var card = await Json(await admin.GetAsync($"/api/referrals/accounts/{referrer.Id}"));
        Assert.True(card.GetProperty("canRefer").GetBoolean());
        var code = card.GetProperty("code").GetString()!;
        Assert.StartsWith("HARBOURS-", code);
        Assert.Equal($"https://kavanii.com.au/?ref={code}", card.GetProperty("link").GetString());

        var trialCard = await Json(await admin.GetAsync($"/api/referrals/accounts/{trial.Id}"));
        Assert.False(trialCard.GetProperty("canRefer").GetBoolean());
        Assert.Equal(JsonValueKind.Null, trialCard.GetProperty("code").ValueKind);

        var kavanii = await f.BillingServiceClient();
        var practice = await Json(await kavanii.GetAsync($"/api/v1/practices/{referrer.PracticeId}/referral"));
        Assert.Equal(code, practice.GetProperty("code").GetString());
        Assert.Equal(10_000, practice.GetProperty("referrerRewardCents").GetInt64());
        Assert.Equal(30, practice.GetProperty("daysToWait").GetInt32());
    }

    [Fact]
    public async Task A_website_sign_up_with_a_code_is_linked_with_a_welcome_discount_and_the_referrer_is_told()
    {
        // A trial needs Kavanii to confirm the owner's verified mobile (contract 11.3).
        var kavanii = new StubKavanii();
        using var f = new BackOfficeFactory { KavaniiHandler = kavanii };
        f.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        f.Settings["Kavanii:ClientId"] = "backoffice";
        f.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        var referrer = await Paying(f);
        var code = await CodeOf(f, referrer);
        var website = await f.WebsiteServiceClient();

        var check = await Json(await website.GetAsync($"/api/v1/referrals/{code.ToLowerInvariant()}"));
        Assert.True(check.GetProperty("valid").GetBoolean());
        Assert.Equal("Harbourside Dental", check.GetProperty("practiceName").GetString());
        Assert.False((await Json(await website.GetAsync("/api/v1/referrals/NOPE-123"))).GetProperty("valid").GetBoolean());

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/trials")
        {
            Content = JsonContent.Create(new
            {
                firstName = "Synthetic", lastName = "Owner", practiceName = "Bayview Physio", email = "owner@bayview.test",
                planCode = "KAV102", emailConsent = true, referralCode = code,
                mobileNumber = "+61412345678", mobileVerificationId = kavanii.VerifiedMobile(),
            }),
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.Accepted, (await website.SendAsync(request)).StatusCode);

        var referral = await f.WithDb(db => db.Set<Referral>().AsNoTracking().SingleAsync());
        Assert.Equal(referrer.Id, referral.ReferrerAccountId);
        Assert.Equal(ReferralSources.Website, referral.Source);
        Assert.Equal(ReferralStatuses.Trial, referral.Status);
        Assert.Equal("", referral.Flags);

        var welcome = Assert.Single(await RewardsOf(f, referral.Id));
        Assert.Equal(ReferralRewardSides.Referred, welcome.Side);
        Assert.Equal(ReferralRewardStatuses.Ready, welcome.Status);
        Assert.Equal(10_000, welcome.AmountCents);
        var coupon = Assert.Single(f.Stripe.Coupons);
        Assert.Equal(10_000, coupon.AmountOffCents);
        Assert.Equal(StripeCouponDurations.Once, coupon.Duration);

        var request2 = await f.WithDb(db => db.MoneyRequests.AsNoTracking().SingleAsync(m => m.Id == welcome.MoneyRequestId));
        Assert.Equal(MoneyRequestKinds.ReferralReward, request2.Kind);
        Assert.Equal(MoneyRequestStatuses.Done, request2.Status);
        Assert.Equal(11_000, request2.AmountCents);

        Assert.True(await f.WithDb(db => db.Set<Lead>().AnyAsync(l => l.LinkedAccountId == referral.ReferredAccountId && l.Source == LeadSources.Referral)));
        var notice = await f.WithDb(db => db.Set<NoticeSend>().AsNoTracking().SingleAsync(n => n.Trigger == NoticeTriggers.ReferralJoined));
        Assert.Equal(referrer.Id, notice.AccountId);
        Assert.Equal("Bayview Physio joined with your link", notice.Title);
        Assert.Contains("$100.00 off your next invoice", notice.Message);
    }

    [Fact]
    public async Task The_welcome_discount_goes_on_the_first_subscription()
    {
        using var f = new BackOfficeFactory();
        await f.SeedPlanPrices();
        var referrer = await Paying(f);
        var code = await CodeOf(f, referrer);
        var referred = await f.SeedAccount(a => a.StripeCustomerId = "cus_welcome");
        var sales = await f.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync("/api/referrals/link", new { referredAccountId = referred.Id, code })).StatusCode);
        var welcome = Assert.Single(await RewardsOf(f, (await ReferralOf(f, referred)).Id));

        f.Stripe.SavedMethods["cus_welcome"] = [new StripeSavedMethod("pm_a", "card", "Visa", "4242", 9, 2029)];
        f.Stripe.DefaultMethods["cus_welcome"] = "pm_a";
        var kavanii = await f.BillingServiceClient();
        var r = await kavanii.PostAsJsonAsync($"/api/v1/practices/{referred.PracticeId}/subscribe", new SubscribeRequest("KAV102", "month", null));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);

        Assert.Equal(welcome.StripeCouponId, Assert.Single(f.Stripe.NewSubscriptions).CouponId);
        var after = Assert.Single(await RewardsOf(f, welcome.ReferralId));
        Assert.Equal(ReferralRewardStatuses.Applied, after.Status);
        // Already on the subscription, so the job doesn't put it on again.
        await Run(f);
        Assert.Empty(f.Stripe.AppliedCoupons);
    }

    // ---------- Rewards ----------

    [Fact]
    public async Task The_referrer_is_rewarded_once_the_new_practice_has_paid_for_30_days()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f);
        var code = await CodeOf(f, referrer);
        var referred = await ReferredAndPaid(f, code, paidDaysAgo: 10);

        await Run(f);
        var waiting = await ReferralOf(f, referred);
        Assert.Equal(ReferralStatuses.Waiting, waiting.Status);
        Assert.Equal(waiting.FirstPaidUtc!.Value.AddDays(30), waiting.QualifiesUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(await RewardsOf(f, waiting.Id), x => x.Side == ReferralRewardSides.Referrer);

        await f.WithDb(async db =>
        {
            var r = await db.Set<Referral>().SingleAsync(x => x.Id == waiting.Id);
            r.FirstPaidUtc = DateTime.UtcNow.AddDays(-31);
            r.QualifiesUtc = DateTime.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        var result = await Run(f);
        Assert.Equal(1, result.Rewarded);

        var done = await ReferralOf(f, referred);
        Assert.Equal(ReferralStatuses.Rewarded, done.Status);
        var reward = Assert.Single(await RewardsOf(f, done.Id), x => x.Side == ReferralRewardSides.Referrer);
        Assert.Equal(ReferralRewardStatuses.Applied, reward.Status);
        Assert.Contains((referrer.StripeSubscriptionId!, reward.StripeCouponId!), f.Stripe.AppliedCoupons);
        var notice = await f.WithDb(db => db.Set<NoticeSend>().AsNoTracking().SingleAsync(n => n.Trigger == NoticeTriggers.ReferralRewarded));
        Assert.Equal("You've earned $100.00 off", notice.Title);
        Assert.Contains(referred.PracticeName, notice.Message);
    }

    [Fact]
    public async Task A_shared_email_domain_needs_review_and_approving_gives_the_reward()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f, email: "owner@harbourside.test");
        var code = await CodeOf(f, referrer);
        var referred = await ReferredAndPaid(f, code, paidDaysAgo: 40, email: "manager@harbourside.test");

        var linked = await ReferralOf(f, referred);
        Assert.Contains(ReferralFlags.SameDomain, linked.Flags);
        await Run(f);
        var review = await ReferralOf(f, referred);
        Assert.Equal(ReferralStatuses.NeedsReview, review.Status);
        Assert.DoesNotContain(await RewardsOf(f, review.Id), x => x.Side == ReferralRewardSides.Referrer);

        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var approved = await marketing.PostAsJsonAsync($"/api/referrals/{review.Id}/approve", new { reason = "Sister clinic, separate owners" });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("rewarded", (await Json(approved)).GetProperty("referral").GetProperty("status").GetString());
        Assert.True(await f.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == ReferralAuditActions.Approve && e.Detail!.Contains("Sister clinic"))));
    }

    [Fact]
    public async Task Rejecting_stops_the_reward_and_needs_a_reason()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f);
        var referred = await ReferredAndPaid(f, await CodeOf(f, referrer), paidDaysAgo: 5);
        var referral = await ReferralOf(f, referred);
        var sales = await f.SignedInClient(StaffRole.Sales);

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/referrals/{referral.Id}/reject", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await sales.PostAsJsonAsync($"/api/referrals/{referral.Id}/reject", new { reason = "Same owner as the referrer" })).StatusCode);
        await f.WithDb(async db =>
        {
            var r = await db.Set<Referral>().SingleAsync(x => x.Id == referral.Id);
            r.QualifiesUtc = DateTime.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        await Run(f);
        Assert.Equal(ReferralStatuses.Rejected, (await ReferralOf(f, referred)).Status);
        Assert.DoesNotContain(await RewardsOf(f, referral.Id), x => x.Side == ReferralRewardSides.Referrer);
    }

    [Fact]
    public async Task A_refund_in_the_wait_or_the_referrer_stopping_paying_lapses_it()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f);
        var code = await CodeOf(f, referrer);
        var refunded = await ReferredAndPaid(f, code, paidDaysAgo: 10, email: "a@one.test");
        var other = await ReferredAndPaid(f, code, paidDaysAgo: 10, email: "b@two.test");
        await f.WithDb(async db =>
        {
            db.Set<BillingRefund>().Add(new BillingRefund
            {
                AccountId = refunded.Id, StripeRefundId = NewId("re"), AmountCents = 5000, Status = "succeeded",
                CreatedUtc = DateTime.UtcNow.AddDays(-2), UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        await Run(f);
        Assert.Equal(ReferralStatuses.Lapsed, (await ReferralOf(f, refunded)).Status);
        Assert.Equal(ReferralStatuses.Waiting, (await ReferralOf(f, other)).Status);

        await f.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == referrer.Id);
            a.Status = BillingStatuses.Cancelled;
            return await db.SaveChangesAsync();
        });
        await Run(f);
        Assert.Equal(ReferralStatuses.Lapsed, (await ReferralOf(f, other)).Status);
        var codeRow = await f.WithDb(db => db.Set<ReferralCode>().AsNoTracking().SingleAsync(c => c.AccountId == referrer.Id));
        Assert.NotNull(codeRow.DisabledUtc);
        var website = await f.WebsiteServiceClient();
        Assert.False((await Json(await website.GetAsync($"/api/v1/referrals/{code}"))).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task A_reward_over_the_approval_limit_waits_for_a_person_then_goes_on()
    {
        using var f = new BackOfficeFactory();
        await f.WithDb(async db =>
        {
            db.BillingSettings.Add(new BillingSetting { Key = MoneySettings.ThresholdKey, Value = "5000", UpdatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var referrer = await Paying(f);
        var referred = await ReferredAndPaid(f, await CodeOf(f, referrer), paidDaysAgo: 40);
        await Run(f);

        var reward = Assert.Single(await RewardsOf(f, (await ReferralOf(f, referred)).Id), x => x.Side == ReferralRewardSides.Referrer);
        Assert.Equal(ReferralRewardStatuses.Pending, reward.Status);
        var request = await f.WithDb(db => db.MoneyRequests.AsNoTracking().SingleAsync(m => m.Id == reward.MoneyRequestId));
        Assert.Equal(MoneyRequestStatuses.PendingApproval, request.Status);
        Assert.Equal(MoneyOperations.ReferralProgramName, request.RequestedByName);

        var billing = await f.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync($"/api/billing/money-requests/{request.Id}/approve", null)).StatusCode);
        var after = await f.WithDb(db => db.Set<ReferralReward>().AsNoTracking().SingleAsync(x => x.Id == reward.Id));
        Assert.Equal(ReferralRewardStatuses.Applied, after.Status);
    }

    [Fact]
    public async Task A_reward_waits_while_another_discount_runs_and_can_be_reversed()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f, change: a =>
        {
            a.LegacyCouponId = "coupon_legacy";
            a.LegacyPriceUntilUtc = DateTime.UtcNow.AddMonths(2);
        });
        var referred = await ReferredAndPaid(f, await CodeOf(f, referrer), paidDaysAgo: 40);
        await Run(f);
        var reward = Assert.Single(await RewardsOf(f, (await ReferralOf(f, referred)).Id), x => x.Side == ReferralRewardSides.Referrer);
        Assert.Equal(ReferralRewardStatuses.Ready, reward.Status);
        Assert.DoesNotContain(f.Stripe.AppliedCoupons, c => c.SubscriptionId == referrer.StripeSubscriptionId);

        await f.WithDb(async db =>
        {
            var a = await db.BillingAccounts.SingleAsync(x => x.Id == referrer.Id);
            a.LegacyPriceUntilUtc = DateTime.UtcNow.AddDays(-1);
            return await db.SaveChangesAsync();
        });
        await Run(f);
        Assert.Equal(ReferralRewardStatuses.Applied,
            (await f.WithDb(db => db.Set<ReferralReward>().AsNoTracking().SingleAsync(x => x.Id == reward.Id))).Status);

        var sales = await f.SignedInClient(StaffRole.Sales);
        var reversed = await sales.PostAsJsonAsync($"/api/referrals/rewards/{reward.Id}/reverse", new { reason = "Practice asked to cancel" });
        Assert.Equal(HttpStatusCode.OK, reversed.StatusCode);
        Assert.Contains(referrer.StripeSubscriptionId!, f.Stripe.RemovedDiscounts);
        Assert.Equal(ReferralRewardStatuses.Reversed,
            (await f.WithDb(db => db.Set<ReferralReward>().AsNoTracking().SingleAsync(x => x.Id == reward.Id))).Status);
    }

    // ---------- Who can do what ----------

    [Fact]
    public async Task Linking_needs_edit_settings_need_the_Platform_owner()
    {
        using var f = new BackOfficeFactory();
        var referrer = await Paying(f);
        var code = await CodeOf(f, referrer);
        var referred = await f.SeedAccount();

        var support = await f.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/referrals")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PostAsJsonAsync("/api/referrals/link", new { referredAccountId = referred.Id, code })).StatusCode);
        var technical = await f.SignedInClient(StaffRole.Technical);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/referrals")).StatusCode);

        // Self-referral is refused outright.
        var sales = await f.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await sales.PostAsJsonAsync("/api/referrals/link", new { referredAccountId = referrer.Id, code })).StatusCode);

        var settings = new { enabled = true, referrerRewardCents = 15_000, referredRewardCents = 5_000, daysToWait = 45, yearlyCap = 5, linkBase = "https://kavanii.com.au/?ref=" };
        var admin = await f.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync("/api/referrals/settings", settings)).StatusCode);
        var owner = await f.SignedInClient(StaffRole.PlatformOwner);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync("/api/referrals/settings", settings)).StatusCode);
        var saved = await Json(await support.GetAsync("/api/referrals/settings"));
        Assert.Equal(15_000, saved.GetProperty("referrerRewardCents").GetInt64());
        Assert.Equal(45, saved.GetProperty("daysToWait").GetInt32());
        Assert.False(saved.GetProperty("canEdit").GetBoolean());
        Assert.True(await f.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == ReferralAuditActions.Settings)));
    }

    [Fact]
    public void Permission_defaults_follow_the_plan()
    {
        foreach (var role in new[] { StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Sales, StaffRole.Marketing })
            Assert.Contains(Perms.ReferralsEdit, Perms.Defaults(role));
        foreach (var role in new[] { StaffRole.Billing, StaffRole.Support })
        {
            Assert.Contains(Perms.ReferralsView, Perms.Defaults(role));
            Assert.DoesNotContain(Perms.ReferralsEdit, Perms.Defaults(role));
        }
        Assert.DoesNotContain(Perms.ReferralsView, Perms.Defaults(StaffRole.Technical));
    }

    [Fact]
    public void Codes_are_short_and_readable()
    {
        Assert.Matches("^HARBOURS-[2-9A-HJKMNP-Z]{3}$", ReferralService.MakeCode("Harbourside Dental"));
        Assert.Matches("^CITY-[2-9A-HJKMNP-Z]{3}$", ReferralService.MakeCode("City Physio"));
        Assert.Matches("^KAVANII-[2-9A-HJKMNP-Z]{3}$", ReferralService.MakeCode("A1 & Co"));
    }
}
