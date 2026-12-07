using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Notices;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 4: billing notices (rules, wording, engine, delivery through Kavanii), the practice portal and history.</summary>
public sealed class Phase4NoticesTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static string NewId(string prefix) => $"{prefix}_{Guid.NewGuid():N}";

    private static BackOfficeFactory WithKavanii(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    /// <summary>A practice Kavanii knows, with one owner (owner@practice.test).</summary>
    private static void KnownToKavanii(StubKavanii kavanii, BillingAccount a, bool owner = true)
    {
        kavanii.Practices.Add(new StubKavanii.Practice(a.PracticeId, a.PracticeName, a.Status));
        if (owner) kavanii.SummaryOwners[a.PracticeId] = [("Olive Owner", "owner@practice.test")];
    }

    private static Task<BillingAccount> Paying(BackOfficeFactory factory, Action<BillingAccount>? change = null) =>
        factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.TrialEndsUtc = null;
            a.StripeCustomerId = NewId("cus");
            a.StripeSubscriptionId = NewId("sub");
            a.StripePriceId = "price_KAV102_month";
            a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(20);
            a.BillingEmail = "accounts@practice.test";
            change?.Invoke(a);
        });

    private static async Task<T> Run<T>(BackOfficeFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static Task<NoticeScanResult> Scan(BackOfficeFactory f) =>
        Run(f, sp => sp.GetRequiredService<NoticeEngine>().ScanAsync(CancellationToken.None));

    private static Task<NoticeDeliverResult> Deliver(BackOfficeFactory f) =>
        Run(f, sp => sp.GetRequiredService<NoticeService>().DeliverDueAsync(CancellationToken.None));

    private static Task<List<NoticeSend>> Sends(BackOfficeFactory f, Guid accountId) =>
        f.WithDb(db => db.Set<NoticeSend>().AsNoTracking().Include(s => s.Deliveries).Where(s => s.AccountId == accountId).ToListAsync());

    private static Task SetRule(BackOfficeFactory f, string trigger, bool enabled) => f.WithDb(async db =>
    {
        await NoticeService.EnsureRulesAsync(db, DateTime.UtcNow, CancellationToken.None);
        var rule = await db.Set<NoticeRule>().SingleAsync(r => r.Trigger == trigger);
        rule.Enabled = enabled;
        return await db.SaveChangesAsync();
    });

    // ---------- Wording ----------

    [Fact]
    public void Templates_fill_placeholders_and_bad_wording_is_refused_in_plain_words()
    {
        var values = new NoticeValues("City Physio", "Up to 5", "$93.50", "$80.00", "14 January 2027", "/settings/subscription");
        Assert.Equal("City Physio pays $93.50 (was $80.00) on 14 January 2027 for Up to 5 at /settings/subscription",
            NoticeText.Fill("{practiceName} pays {amount} (was {oldAmount}) on {date} for {planName} at {link}", values));
        Assert.Null(NoticeText.Check("Hi", "Pay {amount}", "/settings/subscription"));
        Assert.Contains("isn't a placeholder", NoticeText.Check("Hi", "Pay {total}", "/x"));
        Assert.Contains("starting with /", NoticeText.Check("Hi", "Pay", "https://evil.test/"));
        Assert.Contains("starting with /", NoticeText.Check("Hi", "Pay", "//evil.test"));
        Assert.Contains("120", NoticeText.Check(new string('a', 121), "Pay", "/x"));

        var account = Guid.NewGuid();
        var id = NoticeText.NoticeId("payment_failed", account, "20270114");
        Assert.Equal($"bo-payment_failed-{account:N}-20270114", id);
        Assert.Equal(id, NoticeText.NoticeId("payment_failed", account, "20270114"));
        var longId = NoticeText.NoticeId("cancellation_confirmed", account, new string('x', 60));
        Assert.Equal(80, longId.Length);
        Assert.NotEqual(longId, NoticeText.NoticeId("cancellation_confirmed", account, new string('y', 60)));
    }

    [Fact]
    public void Trial_steps_send_the_nearest_step_and_never_a_missed_one_late()
    {
        string[] all = [NoticeTriggers.TrialEnding7, NoticeTriggers.TrialEnding3, NoticeTriggers.TrialEnding1, NoticeTriggers.TrialEnding0];
        Assert.Null(NoticeEngine.TrialStepFor(9, all));
        Assert.Equal(NoticeTriggers.TrialEnding7, NoticeEngine.TrialStepFor(7, all));
        Assert.Equal(NoticeTriggers.TrialEnding7, NoticeEngine.TrialStepFor(5, all));
        Assert.Equal(NoticeTriggers.TrialEnding3, NoticeEngine.TrialStepFor(2, all));
        Assert.Equal(NoticeTriggers.TrialEnding0, NoticeEngine.TrialStepFor(0, all));
        Assert.Null(NoticeEngine.TrialStepFor(-1, all));
        // 3 switched off: with two days left nothing goes (7 was due earlier, 1 isn't due yet).
        Assert.Null(NoticeEngine.TrialStepFor(2, [NoticeTriggers.TrialEnding7, NoticeTriggers.TrialEnding1]));
        Assert.Equal(new[] { 60d, 120d, 3600d }, new[] { 1, 2, 9 }.Select(a => NoticeService.Backoff(a).TotalSeconds));
    }

    [Fact]
    public void Trial_reminders_start_on_and_only_critical_notices_may_text()
    {
        foreach (var t in NoticeTriggers.All)
        {
            if (t.Key.StartsWith("trial_")) Assert.True(t.Enabled); // the Back Office is the only sender (D17, 7 Dec 2026)
            if (t.Channels.Contains("sms")) Assert.Equal(NoticeSeverities.Critical, t.Severity);
            Assert.Null(NoticeText.Check(t.Title, t.Message, NoticeTriggers.DefaultLink));
            Assert.DoesNotContain("location", t.Key);
        }
        Assert.Equal(["bell", "email"], NoticeService.AllowedChannels(NoticeSeverities.Warning, "sms,email,bell"));
        Assert.Equal(["bell", "email", "sms"], NoticeService.AllowedChannels(NoticeSeverities.Critical, "sms,email,bell"));
    }

    // ---------- Engine and delivery ----------

    [Fact]
    public async Task A_failed_payment_is_told_once_through_kavanii_with_each_delivery_recorded()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var a = await Paying(factory, x =>
        {
            x.Status = BillingStatuses.PastDue;
            x.StatusChangedUtc = DateTime.UtcNow.AddHours(-1);
            x.BillingEmail = "owner@practice.test";
        });
        KnownToKavanii(kavanii, a);

        var scan = await Scan(factory);
        Assert.Equal(1, scan.ByTrigger[NoticeTriggers.PaymentFailed]);
        Assert.Equal(0, (await Scan(factory)).Queued);
        var result = await Deliver(factory);
        Assert.Equal(1, result.Sent);
        await Deliver(factory);

        var send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal($"bo-payment_failed-{a.Id:N}-{NoticeEngine.DayKey(a.StatusChangedUtc!.Value)}", send.NoticeId);
        Assert.Equal((NoticeSendStatuses.Sent, NoticeRoutes.Kavanii, 1), (send.Status, send.Route, send.TemplateVersion));
        Assert.Equal("We couldn't take your payment", send.Title);
        Assert.Equal(["bell", "email"], send.Deliveries.Select(d => d.Channel).Order());
        Assert.All(send.Deliveries, d => Assert.Equal("sent", d.Status));
        var post = Assert.Single(kavanii.NoticePosts);
        Assert.Equal("payment_failed", post.Body.GetProperty("kind").GetString());
        Assert.Equal("/settings/subscription", post.Body.GetProperty("link").GetString());
        // The billing email is an owner's address, so no extra copy, and no direct email at all.
        Assert.DoesNotContain(factory.Emails.Sent, e => e.Subject == send.Title);
        Assert.Contains(await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync()), x => x == NoticeService.AuditSend);
    }

    [Fact]
    public async Task With_no_kavanii_owner_the_notice_is_emailed_to_the_billing_email_instead()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var a = await Paying(factory, x => { x.Status = BillingStatuses.Suspended; x.StatusChangedUtc = DateTime.UtcNow; });
        KnownToKavanii(kavanii, a, owner: false);

        await Scan(factory);
        await Deliver(factory);
        var send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal((NoticeSendStatuses.Sent, NoticeRoutes.Email), (send.Status, send.Route));
        Assert.Empty(kavanii.NoticePosts);
        var mail = Assert.Single(factory.Emails.Sent, e => e.To == "accounts@practice.test");
        Assert.Equal("Kavanii is paused", mail.Subject);
        Assert.Equal("accounts@practice.test", Assert.Single(send.Deliveries).Address);
    }

    [Fact]
    public async Task A_money_notice_sends_a_copy_to_a_billing_email_that_isnt_an_owner()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var a = await Paying(factory, x => { x.Status = BillingStatuses.PastDue; x.StatusChangedUtc = DateTime.UtcNow; });
        KnownToKavanii(kavanii, a);

        await Scan(factory);
        await Deliver(factory);
        var send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal(NoticeSendStatuses.Sent, send.Status);
        Assert.Single(kavanii.NoticePosts);
        Assert.Single(factory.Emails.Sent, e => e.To == "accounts@practice.test" && e.Subject == send.Title);
    }

    [Fact]
    public async Task Held_back_practices_never_get_a_notice_and_kavanii_test_practices_count_as_held()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var held = await Paying(factory, x =>
        {
            x.Status = BillingStatuses.PastDue; x.StatusChangedUtc = DateTime.UtcNow; x.NoticesHeld = true; x.NoticesHeldReason = "QA test practice";
        });
        var test = await Paying(factory, x => { x.Status = BillingStatuses.PastDue; x.StatusChangedUtc = DateTime.UtcNow; x.BillingEmail = null; });
        KnownToKavanii(kavanii, held);
        KnownToKavanii(kavanii, test);
        kavanii.TestPractices[test.PracticeId] = true;

        await Scan(factory);
        await Deliver(factory);
        Assert.Empty(await Sends(factory, held.Id));
        Assert.Equal(NoticeSendStatuses.Held, Assert.Single(await Sends(factory, test.Id)).Status);
        Assert.DoesNotContain(kavanii.NoticePosts, p => p.PracticeId == held.PracticeId);

        // A notice made by hand for a held practice is held too, and can't be resent.
        var made = await Run(factory, sp => sp.GetRequiredService<NoticeService>().QueueAsync(held, NoticeTriggers.CardUpdateRequest, "m1",
            new NoticeValues(held.PracticeName), "test", manual: true, ct: CancellationToken.None));
        Assert.Equal(NoticeSendStatuses.Held, made.Send!.Status);
        Assert.Contains("QA test practice", made.Send.LastError);
        Assert.Empty(factory.Emails.Sent);
    }

    [Fact]
    public async Task Failures_are_tried_again_and_a_resend_only_retries_the_failed_delivery()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var a = await Paying(factory, x =>
        {
            x.Status = BillingStatuses.PastDue; x.StatusChangedUtc = DateTime.UtcNow; x.BillingEmail = "owner@practice.test";
        });
        KnownToKavanii(kavanii, a);
        await Scan(factory);

        // Kavanii is down: wait a minute and try again.
        kavanii.NoticeResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        await Deliver(factory);
        var send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal(NoticeSendStatuses.Retrying, send.Status);
        Assert.True(send.NextAttemptUtc > DateTime.UtcNow.AddSeconds(30));

        // Next try: the email fails, the bell goes.
        await factory.WithDb(db => db.Set<NoticeSend>().Where(s => s.Id == send.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.NextAttemptUtc, DateTime.UtcNow.AddMinutes(-1))));
        kavanii.FailChannelOnce.Enqueue("email");
        await Deliver(factory);
        send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal(NoticeSendStatuses.Retrying, send.Status);
        Assert.Equal("failed", send.Deliveries.Single(d => d.Channel == "email").Status);

        // Given up after two days: staff resend it, and Kavanii only tries the email again.
        await factory.WithDb(db => db.Set<NoticeSend>().Where(s => s.Id == send.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, NoticeSendStatuses.Failed)));
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var r = await staff.PostAsync($"/api/billing/notices/sends/{send.Id}/resend", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("sent", (await Json(r)).GetProperty("status").GetString());
        var stored = kavanii.Notices[send.NoticeId];
        Assert.Equal(1, stored.Deliveries.Single(d => d.Channel == "bell").Attempts);
        Assert.Equal(2, stored.Deliveries.Single(d => d.Channel == "email").Attempts);
        Assert.Contains(await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync()), x => x == NoticeService.AuditResend);

        // A sent notice can't be resent.
        Assert.Equal(HttpStatusCode.Conflict, (await staff.PostAsync($"/api/billing/notices/sends/{send.Id}/resend", null)).StatusCode);
    }

    [Fact]
    public async Task Status_notices_cover_trials_grace_renewals_cards_and_cancellations_when_switched_on()
    {
        using var factory = new BackOfficeFactory();
        await SetRule(factory, NoticeTriggers.TrialEnding3, true);
        await SetRule(factory, NoticeTriggers.TrialEnded, true);
        var trial = await factory.SeedAccount(x => { x.TrialEndsUtc = DateTime.UtcNow.Date.AddDays(3).AddHours(5); x.BillingEmail = "t@practice.test"; });
        var ended = await factory.SeedAccount(x =>
        {
            x.Status = BillingStatuses.TrialExpired; x.TrialEndsUtc = DateTime.UtcNow.AddDays(-1); x.StatusChangedUtc = DateTime.UtcNow.AddDays(-1);
        });
        var oldNews = await Paying(factory, x => { x.Status = BillingStatuses.Suspended; x.StatusChangedUtc = DateTime.UtcNow.AddDays(-20); });
        var grace = await Paying(factory, x => { x.Status = BillingStatuses.GracePeriod; x.GraceEndsUtc = DateTime.UtcNow.AddDays(1); });
        var yearly = await Paying(factory, x => { x.Interval = BillingIntervals.Year; x.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(10); });
        var card = await Paying(factory, x =>
        {
            x.PaymentMethodType = "card"; x.CardExpiresUtc = DateTime.UtcNow.Date.AddDays(12);
        });
        var cancelling = await Paying(factory, x =>
        {
            x.Status = BillingStatuses.CancellationScheduled; x.CancelAtPeriodEnd = true; x.StatusChangedUtc = DateTime.UtcNow;
        });

        await Scan(factory);
        async Task<string?> Trigger(BillingAccount acc) => (await Sends(factory, acc.Id)).SingleOrDefault()?.Trigger;
        Assert.Equal(NoticeTriggers.TrialEnding3, await Trigger(trial));
        Assert.Equal(NoticeTriggers.TrialEnded, await Trigger(ended));
        Assert.Null(await Trigger(oldNews));
        Assert.Equal(NoticeTriggers.GraceEnding, await Trigger(grace));
        Assert.Equal(NoticeTriggers.RenewalReminder, await Trigger(yearly));
        Assert.Equal(NoticeTriggers.CardExpiring, await Trigger(card));
        Assert.Equal(NoticeTriggers.CancellationScheduled, await Trigger(cancelling));

        var graceSend = (await Sends(factory, grace.Id)).Single();
        Assert.Equal(["bell", "email", "sms"], NoticeChannels.Parse(graceSend.Channels));
        Assert.Contains("Pay by", graceSend.Title);
        Assert.Contains("We'll charge $", (await Sends(factory, yearly.Id)).Single().Message);
    }

    // ---------- Rules and wording through the API ----------

    [Fact]
    public async Task Staff_edit_rules_and_wording_and_new_notices_record_the_version_sent()
    {
        using var factory = new BackOfficeFactory();
        var staff = await factory.SignedInClient(StaffRole.Billing);
        var rules = await Json(await staff.GetAsync("/api/billing/notices/rules"));
        Assert.Equal(NoticeTriggers.All.Length, rules.GetArrayLength());

        // SMS only for critical notices.
        var sms = await staff.PutAsJsonAsync($"/api/billing/notices/rules/{NoticeTriggers.PaymentFailed}", new { channels = new[] { "bell", "sms" } });
        Assert.Equal(HttpStatusCode.BadRequest, sms.StatusCode);
        Assert.Contains("critical", await sms.Content.ReadAsStringAsync());
        var ok = await staff.PutAsJsonAsync($"/api/billing/notices/rules/{NoticeTriggers.PaymentFailed}",
            new { severity = "critical", channels = new[] { "bell", "email", "sms" } });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        var bad = await staff.PostAsJsonAsync($"/api/billing/notices/rules/{NoticeTriggers.PaymentFailed}/templates",
            new { title = "Hi", message = "Pay {total}" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var v2 = await staff.PostAsJsonAsync($"/api/billing/notices/rules/{NoticeTriggers.PaymentFailed}/templates",
            new { title = "Payment problem for {practiceName}", message = "We couldn't take {amount}.", link = "/settings/subscription" });
        Assert.Equal(HttpStatusCode.OK, v2.StatusCode);
        Assert.Equal(2, (await Json(v2)).GetProperty("templateVersion").GetInt32());
        var versions = await Json(await staff.GetAsync($"/api/billing/notices/rules/{NoticeTriggers.PaymentFailed}/templates"));
        Assert.Equal(2, versions.GetArrayLength());

        var preview = await Json(await staff.PostAsJsonAsync("/api/billing/notices/preview", new { trigger = NoticeTriggers.PaymentFailed }));
        Assert.Equal("Payment problem for City Physio", preview.GetProperty("title").GetString());

        var a = await Paying(factory, x => { x.Status = BillingStatuses.PastDue; x.StatusChangedUtc = DateTime.UtcNow; });
        await Scan(factory);
        var send = (await Sends(factory, a.Id)).Single();
        Assert.Equal(2, send.TemplateVersion);
        Assert.Equal($"Payment problem for {a.PracticeName}", send.Title);
        Assert.Equal("bell,email,sms", send.Channels);

        var actions = await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync());
        Assert.Contains(NoticeService.AuditRule, actions);
        Assert.Contains(NoticeService.AuditTemplate, actions);

        var log = await Json(await staff.GetAsync($"/api/billing/notices/sends?accountId={a.Id}"));
        Assert.Equal(1, log.GetProperty("total").GetInt32());
        Assert.Equal("Waiting to send", log.GetProperty("items")[0].GetProperty("statusLabel").GetString());
    }

    [Fact]
    public async Task Notice_permissions_follow_the_catalogue_and_holding_back_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var a = await Paying(factory);
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/billing/notices/rules")).StatusCode);
        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.GetAsync("/api/billing/notices/sends")).StatusCode);

        Assert.Contains(Perms.NoticesEdit, Perms.Defaults(StaffRole.Billing));
        Assert.Contains(Perms.NoticesView, Perms.Closure([Perms.NoticesEdit]));
        Assert.Contains(Perms.BillingView, Perms.Closure([Perms.NoticesView]));

        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await billing.PutAsJsonAsync($"/api/billing/accounts/{a.Id}/notices-held", new { held = true })).StatusCode);
        var r = await billing.PutAsJsonAsync($"/api/billing/accounts/{a.Id}/notices-held", new { held = true, reason = "QA test practice" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.True((await factory.Account(a.PracticeId)).NoticesHeld);
        Assert.Contains(await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync()), x => x == NoticeService.AuditHold);
    }

    // ---------- Phase 2 reminders now go through the notice engine ----------

    [Fact]
    public async Task Overdue_reminders_go_through_kavanii_once_with_no_direct_email()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var a = await Paying(factory);
        KnownToKavanii(kavanii, a);
        await factory.WithDb(async db =>
        {
            db.BillingInvoices.Add(new BillingInvoice
            {
                AccountId = a.Id, StripeInvoiceId = NewId("in"), Number = "KAV-1", Status = "open", TotalIncGstCents = 9350,
                AmountRemainingCents = 9350, InvoiceDate = DateTime.UtcNow.Date.AddDays(-22), DueDate = DateTime.UtcNow.Date.AddDays(-8),
                HostedUrl = "https://invoice.stripe.test/x", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        var first = await Run(factory, sp => sp.GetRequiredService<BillingReminderService>().RunAsync(CancellationToken.None));
        Assert.Equal(1, first.Sent);
        var second = await Run(factory, sp => sp.GetRequiredService<BillingReminderService>().RunAsync(CancellationToken.None));
        Assert.Equal(0, second.Sent);
        await Deliver(factory);

        var send = Assert.Single(await Sends(factory, a.Id));
        Assert.Equal((NoticeTriggers.PaymentOverdue, NoticeRoutes.Kavanii, NoticeSendStatuses.Sent), (send.Trigger, send.Route, send.Status));
        Assert.Contains("$93.50", send.Message);
        Assert.Single(kavanii.NoticePosts);
        // The billing email (not an owner's) gets the one copy of a money notice; nothing else is emailed.
        Assert.Single(factory.Emails.Sent);
        var reminder = await factory.WithDb(db => db.BillingReminders.SingleAsync(r => r.AccountId == a.Id));
        Assert.Equal("sent", reminder.Outcome);

        // Switching the notice off stops the reminders too (one sender).
        await SetRule(factory, NoticeTriggers.PaymentOverdue, false);
        var off = await Run(factory, sp => sp.GetRequiredService<BillingReminderService>().RunAsync(CancellationToken.None));
        Assert.Equal(0, off.Checked);
    }

    // ---------- Price change notices ----------

    [Fact]
    public async Task A_scheduled_price_change_tells_each_affected_practice_once_and_records_who_was_told()
    {
        var kavanii = new StubKavanii();
        using var factory = WithKavanii(kavanii);
        var told = await Paying(factory);
        var other = await Paying(factory, x => x.Interval = BillingIntervals.Year);
        var cancelling = await Paying(factory, x => { x.Status = BillingStatuses.CancellationScheduled; x.CancelAtPeriodEnd = true; });
        KnownToKavanii(kavanii, told);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var price = (await factory.WithDb(db => db.Plans.SingleAsync(p => p.Code == "KAV102"))).MonthlyExGstCents;

        var r = await owner.PostAsJsonAsync("/api/pricing/price-moves", new
        {
            planCode = "KAV102", interval = "month", newPriceExGstCents = price - 500, effectiveDate = DateTime.UtcNow.Date.AddDays(60),
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var moveId = (await Json(r)).GetProperty("id").GetGuid();

        var send = Assert.Single(await Sends(factory, told.Id));
        Assert.Equal((NoticeTriggers.PriceChange, moveId.ToString()), (send.Trigger, send.RelatedId));
        Assert.Contains("(now $", send.Message);
        Assert.Empty(await Sends(factory, other.Id));
        Assert.Empty(await Sends(factory, cancelling.Id));
        Assert.Equal(0, (await Scan(factory)).ByTrigger.GetValueOrDefault(NoticeTriggers.PriceChange));

        await Deliver(factory);
        var customers = await Json(await owner.GetAsync($"/api/pricing/price-moves/{moveId}/customers"));
        var row = customers.EnumerateArray().Single(c => c.GetProperty("accountId").GetGuid() == told.Id);
        Assert.Equal("sent", row.GetProperty("notice").GetString());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("toldUtc").ValueKind);
    }

    // ---------- Practice portal (contract 5.5 to 5.7) ----------

    [Fact]
    public async Task Preview_prices_a_plan_change_from_stripe_and_refuses_unknown_plans_and_no_subscription()
    {
        using var factory = new BackOfficeFactory();
        await factory.SeedPlanPrices();
        var a = await Paying(factory);
        var trial = await factory.SeedAccount();
        var client = await factory.BillingServiceClient();
        factory.Stripe.Preview = new StripeChangePreview(-2000, -200, -2200, 16500, new DateTime(2027, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        var r = await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/preview", new { planCode = "KAV105", interval = "month" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(-2200, body.GetProperty("dueNowIncGst").GetInt64());
        Assert.Equal(-200, body.GetProperty("dueNowGst").GetInt64());
        Assert.Equal(16500, body.GetProperty("renewalIncGst").GetInt64());
        Assert.Equal("now", body.GetProperty("effective").GetString());
        Assert.Equal(a.StripeSubscriptionId, factory.Stripe.Previews.Single().SubscriptionId);

        var unknown = await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/preview", new { planCode = "NOPE", interval = "month" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.False(string.IsNullOrEmpty((await Json(unknown)).GetProperty("message").GetString()));
        var none = await client.PostAsJsonAsync($"/api/v1/practices/{trial.PracticeId}/preview", new { planCode = "KAV105", interval = "month" });
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);

        var readOnly = await factory.ReadOnlyServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await readOnly.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/preview", new { planCode = "KAV105", interval = "month" })).StatusCode);
    }

    [Fact]
    public async Task Cancel_and_reactivate_from_kavanii_update_stripe_with_keys_record_the_reason_push_and_notify()
    {
        using var factory = new BackOfficeFactory();
        var a = await Paying(factory);
        var client = await factory.BillingServiceClient();

        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/cancel", new { reason = "bored" })).StatusCode);
        var r = await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/cancel",
            new { reason = "too_expensive", feedback = "Just too dear for a solo practice." });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("cancellation_scheduled", (await Json(r)).GetProperty("status").GetString());
        var after = await factory.Account(a.PracticeId);
        Assert.True(after.CancelAtPeriodEnd);
        Assert.Contains(factory.Stripe.IdempotencyKeys, k => k.StartsWith($"kbo-cancel-{a.Id:N}-on-"));
        var record = await factory.WithDb(db => db.Set<CancellationRecord>().SingleAsync(x => x.AccountId == a.Id));
        Assert.Equal(("too_expensive", "Just too dear for a solo practice."), (record.Reason, record.Feedback));
        Assert.True(await factory.WithDb(db => db.KavaniiOutbox.AnyAsync(o => o.PracticeId == a.PracticeId && o.PayloadJson.Contains("cancellation_scheduled"))));
        Assert.Equal(NoticeTriggers.CancellationScheduled, Assert.Single(await Sends(factory, a.Id)).Trigger);

        // Cancelling twice changes nothing more.
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/cancel", new { reason = "other" })).StatusCode);
        Assert.Single(factory.Stripe.Calls, c => c == "CancelAtPeriodEnd");

        var undo = await client.PostAsJsonAsync($"/api/v1/practices/{a.PracticeId}/reactivate", new { });
        Assert.Equal(HttpStatusCode.OK, undo.StatusCode);
        Assert.Equal("active", (await Json(undo)).GetProperty("status").GetString());
        Assert.False((await factory.Account(a.PracticeId)).CancelAtPeriodEnd);
        Assert.NotNull((await factory.WithDb(db => db.Set<CancellationRecord>().SingleAsync(x => x.AccountId == a.Id))).WithdrawnUtc);
        Assert.Contains(await Sends(factory, a.Id), s => s.Trigger == NoticeTriggers.Reactivated);
        var actions = await factory.WithDb(db => db.AuditEvents.Select(e => e.Action).ToListAsync());
        Assert.Contains(PracticePortalEndpoints.ActionCancel, actions);
        Assert.Contains(PracticePortalEndpoints.ActionReactivate, actions);

        var ended = await Paying(factory, x => x.Status = BillingStatuses.Cancelled);
        var late = await client.PostAsJsonAsync($"/api/v1/practices/{ended.PracticeId}/reactivate", new { });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Contains("already ended", (await Json(late)).GetProperty("message").GetString());
    }

    // ---------- Billing history ----------

    [Fact]
    public async Task Staff_see_one_billing_history_with_invoices_credits_refunds_credit_notes_and_zoho()
    {
        using var factory = new BackOfficeFactory();
        var a = await Paying(factory, x => x.StripeCustomerId = null);
        var now = DateTime.UtcNow;
        await factory.WithDb(async db =>
        {
            db.BillingInvoices.Add(new BillingInvoice { AccountId = a.Id, StripeInvoiceId = "in_1", Number = "S-1", Status = "paid", Kind = InvoiceKinds.Subscription, TotalIncGstCents = 9350, InvoiceDate = now.AddDays(-5), CreatedUtc = now, UpdatedUtc = now });
            db.BillingInvoices.Add(new BillingInvoice { AccountId = a.Id, StripeInvoiceId = "in_2", Number = "C-1", Status = "paid", Kind = InvoiceKinds.Credits, TotalIncGstCents = 2200, InvoiceDate = now.AddDays(-4), CreatedUtc = now, UpdatedUtc = now });
            db.BillingRefunds.Add(new BillingRefund { AccountId = a.Id, StripeRefundId = "re_1", AmountCents = 1000, Status = "succeeded", CreatedUtc = now.AddDays(-3), UpdatedUtc = now });
            db.BillingCreditNotes.Add(new BillingCreditNote { AccountId = a.Id, StripeCreditNoteId = "cn_1", Number = "CN-1", AmountCents = 500, CreatedUtc = now.AddDays(-2), UpdatedUtc = now });
            db.ImportedInvoices.Add(new ImportedInvoice { AccountId = a.Id, Number = "Z-1", Date = now.AddYears(-1), TotalIncGstCents = 8800, Status = "paid", ImportedUtc = now });
            return await db.SaveChangesAsync();
        });
        var staff = await factory.SignedInClient(StaffRole.Support);
        var body = await Json(await staff.GetAsync($"/api/billing/accounts/{a.Id}/billing-history"));
        var kinds = body.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("kind").GetString(), i.GetProperty("amountCents").GetInt64())).ToList();
        Assert.Equal(new (string?, long)[]
        {
            (BillingHistory.Kinds.CreditNote, -500), (BillingHistory.Kinds.Refund, -1000), (BillingHistory.Kinds.Credits, 2200),
            (BillingHistory.Kinds.Subscription, 9350), (BillingHistory.Kinds.ZohoInvoice, 8800),
        }, kinds);
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.Forbidden, (await marketing.GetAsync($"/api/billing/accounts/{a.Id}/billing-history")).StatusCode);
    }
}
