using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 5 rules with no database or network: thresholds, wording, costs in force and margin maths.</summary>
public sealed class UsageCreditsRuleTests
{
    [Theory]
    [InlineData(1000, 1000, new int[0])]
    [InlineData(1000, 501, new int[0])]
    [InlineData(1000, 500, new[] { 50 })]
    [InlineData(1000, 250, new[] { 50, 75 })]
    [InlineData(1000, 100, new[] { 50, 75, 90 })]
    [InlineData(1000, 1, new[] { 50, 75, 90 })]
    [InlineData(1000, 0, new[] { 50, 75, 90, 100 })]
    [InlineData(1000, -20, new[] { 50, 75, 90, 100 })]
    [InlineData(0, -5, new int[0])]
    public void Thresholds_are_the_share_used_of_the_cycle_start_and_100_means_none_left(long start, long balance, int[] expected) =>
        Assert.Equal(expected, CreditNoticeJob.Crossed(start, balance));

    [Fact]
    public void Notice_ids_are_fixed_per_practice_type_cycle_and_threshold()
    {
        var practice = Guid.NewGuid();
        var a = CreditNoticeJob.NoticeIdFor(practice, "sms", "purchase:abc", 90);
        Assert.Equal(a, CreditNoticeJob.NoticeIdFor(practice, "sms", "purchase:abc", 90));
        Assert.NotEqual(a, CreditNoticeJob.NoticeIdFor(practice, "sms", "purchase:abc", 100));
        Assert.NotEqual(a, CreditNoticeJob.NoticeIdFor(practice, "ai", "purchase:abc", 90));
        Assert.NotEqual(a, CreditNoticeJob.NoticeIdFor(practice, "sms", "purchase:def", 90));
        Assert.True(a.Length <= 80);
    }

    [Theory]
    [InlineData("sms", 50, "info", false)]
    [InlineData("ai", 75, "info", false)]
    [InlineData("sms", 90, "warning", false)]
    [InlineData("ai", 100, "critical", true)]
    [InlineData("sms", 100, "critical", true)]
    public void Only_running_out_is_critical_and_only_critical_goes_by_sms(string type, int threshold, string severity, bool sms)
    {
        var w = CreditNoticeJob.Wording(type, threshold, 123);
        Assert.Equal(severity, w.Severity);
        Assert.Equal(sms, w.Channels.Contains("sms"));
        Assert.Contains("bell", w.Channels);
        Assert.Contains("email", w.Channels);
        Assert.InRange(w.Title.Length, 1, 120);
        Assert.InRange(w.Message.Length, 1, 1000);
        Assert.Contains(type == "ai" ? "AI credits" : "SMS credits", w.Title);
        if (threshold < 100) Assert.Contains("123 left", w.Message);
    }

    [Fact]
    public void The_cost_in_force_is_the_newest_dated_on_or_before_the_day()
    {
        var costs = new CostTable(
        [
            new UnitCost { Key = UnitCostKeys.Sms, Value = 4m, EffectiveFrom = new DateOnly(2026, 11, 1) },
            new UnitCost { Key = UnitCostKeys.Sms, Value = 5m, EffectiveFrom = new DateOnly(2026, 12, 10) },
        ]);
        Assert.Equal(0m, costs.At(UnitCostKeys.Sms, new DateOnly(2026, 10, 31)));
        Assert.Equal(4m, costs.At(UnitCostKeys.Sms, new DateOnly(2026, 12, 9)));
        Assert.Equal(5m, costs.At(UnitCostKeys.Sms, new DateOnly(2026, 12, 10)));
        Assert.Equal(0m, costs.At(UnitCostKeys.PhoneMinute, new DateOnly(2026, 12, 10)));
        Assert.True(costs.Has(UnitCostKeys.Sms, new DateOnly(2026, 11, 30)));
        Assert.False(costs.Has(UnitCostKeys.Sms, new DateOnly(2026, 10, 30)));
    }

    [Fact]
    public void Margin_counts_each_day_at_its_own_cost_and_adds_stripe_fees()
    {
        var costs = new CostTable(
        [
            new UnitCost { Key = UnitCostKeys.Sms, Value = 4m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.Sms, Value = 6m, EffectiveFrom = new DateOnly(2026, 12, 15) },
            new UnitCost { Key = UnitCostKeys.AiNotes, Value = 0.5m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.AiReceptionist, Value = 0.25m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.PhoneMinute, Value = 3m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.VideoMinute, Value = 0.5m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.StripePercent, Value = 1.75m, EffectiveFrom = new DateOnly(2026, 1, 1) },
            new UnitCost { Key = UnitCostKeys.StripeFixed, Value = 30m, EffectiveFrom = new DateOnly(2026, 1, 1) },
        ]);
        PracticeUsageDay[] days =
        [
            new() { Date = new DateOnly(2026, 12, 2), SmsUsed = 100, AiNotes = 200, AiReceptionist = 40, PhoneMinutes = 10, VideoMinutes = 30 },
            new()
            {
                Date = new DateOnly(2026, 12, 20), SmsUsed = 100, Purchases = 1, PurchaseSubtotalCents = 10000, PurchaseGstCents = 1000,
                PurchaseTotalCents = 11000, PurchaseRefundedCents = 1100,
            },
        ];
        var row = MarginCalculator.Row(new MarginCalculator.PracticeInput(Guid.NewGuid(), null, "Margin Physio", "KAV102",
            "Up to 5 practitioners", BillingStatuses.Active, BillingIntervals.Month, 8500), days, costs, new DateOnly(2026, 12, 31));

        Assert.Equal(400 + 600, row.SmsCostCents); // 100 at 4c, then 100 at 6c after the new cost started
        Assert.Equal(100 + 10, row.AiCostCents);
        Assert.Equal(30, row.PhoneCostCents);
        Assert.Equal(15, row.VideoCostCents);
        // Purchase: 1.75% of $110 + 30c = 222.5c; subscription: 1.75% of $93.50 + 30c = 193.625c; 416.125 rounds to 416.
        Assert.Equal(416, row.StripeFeeCents);
        Assert.Equal(10000 - 1000, row.CreditRevenueCents); // the $11 refund includes GST: $10 ex GST comes off
        Assert.Equal(8500 + 9000, row.RevenueCents);
        Assert.Equal(1000 + 110 + 30 + 15 + 416, row.CostCents);
        Assert.Equal(row.RevenueCents - row.CostCents, row.MarginCents);
        Assert.Equal(Math.Round((row.RevenueCents - row.CostCents) * 100m / row.RevenueCents, 1), row.MarginPercent);
        Assert.Equal(10m, row.PhoneMinutes);
        Assert.Equal(30m, row.VideoMinutes);
    }

    [Fact]
    public void An_annual_plan_pays_a_twelfth_of_the_fixed_stripe_fee_and_no_revenue_means_no_percent()
    {
        var costs = new CostTable([new UnitCost { Key = UnitCostKeys.StripeFixed, Value = 36m, EffectiveFrom = new DateOnly(2026, 1, 1) }]);
        var annual = MarginCalculator.Row(new MarginCalculator.PracticeInput(Guid.NewGuid(), null, "A", "KAV101", "1", "active",
            BillingIntervals.Year, 3333), [], costs, new DateOnly(2026, 12, 31));
        Assert.Equal(3, annual.StripeFeeCents);
        var none = MarginCalculator.Row(new MarginCalculator.PracticeInput(Guid.NewGuid(), null, "B", null, "No plan", "trial",
            BillingIntervals.Month, 0), [], costs, new DateOnly(2026, 12, 31));
        Assert.Null(none.MarginPercent);
        Assert.Equal(0, none.CostCents);
    }

    [Fact]
    public void Status_and_plan_at_a_time_come_from_the_history()
    {
        var at = new DateTime(2026, 11, 30, 13, 0, 0, DateTimeKind.Utc);
        SubscriptionChange[] history =
        [
            new() { Id = 1, Field = SubscriptionChangeFields.Status, OldValue = "trial", NewValue = "active", ChangedUtc = at.AddDays(-10) },
            new() { Id = 2, Field = SubscriptionChangeFields.Status, OldValue = "active", NewValue = "cancelled", ChangedUtc = at.AddDays(3) },
            new() { Id = 3, Field = SubscriptionChangeFields.Status, OldValue = "cancelled", NewValue = "reactivated", ChangedUtc = at.AddDays(5) },
        ];
        Assert.Equal("active", MarginCalculator.AsAt("reactivated", history, SubscriptionChangeFields.Status, at));
        Assert.Equal("reactivated", MarginCalculator.AsAt("reactivated", history, SubscriptionChangeFields.Status, at.AddDays(6)));
        Assert.Equal("KAV105", MarginCalculator.AsAt("KAV105", history, SubscriptionChangeFields.Plan, at));
    }

    [Fact]
    public void The_csv_quotes_names_and_stops_formulas()
    {
        var row = MarginCalculator.Row(new MarginCalculator.PracticeInput(Guid.NewGuid(), null, "=HYPERLINK(\"x\")", null, "No plan", null,
            BillingIntervals.Month, 1234), [], new CostTable([]), new DateOnly(2026, 12, 31));
        var report = new MarginReport("2026-12", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), MarginCalculator.Totals([row]),
            MarginCalculator.ByPlan([row]), [row], [], null, DateTime.UtcNow);
        var csv = MarginCalculator.Csv(report);
        Assert.StartsWith("Practice,Plan,Status,Subscription revenue", csv);
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\")\"", csv);
        Assert.Contains(",12.34,", csv);
        Assert.Contains("\r\nTotal,", csv);
    }
}

/// <summary>Phase 5 end to end: the usage pull, credit notices, costs, margin and who can see them.</summary>
public sealed class UsageCreditsTests
{
    private static BackOfficeFactory Factory(HttpMessageHandler? kavanii = null)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        if (kavanii is not null)
        {
            factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
            factory.Settings["Kavanii:ClientId"] = "backoffice";
            factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        }
        return factory;
    }

    private static async Task<T> InScope<T>(BackOfficeFactory factory, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static DateOnly Today => SydneyDates.Today(TimeProvider.System);

    // ---------- Usage pull ----------

    [Fact]
    public async Task The_pull_reads_the_feed_and_pulling_again_replaces_rather_than_adds()
    {
        var kavanii = new StubKavanii { UsagePageSize = 1 };
        using var factory = Factory(kavanii);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var day = Today.AddDays(-1);
        kavanii.UsageEntries.Add(new StubKavanii.UsageEntry(a, day, SmsSent: 12, PhoneMinutes: 7.5m, VideoMinutes: 22, SmsUsed: 14,
            AiUsed: 90, AiNotes: 50, AiReceptionist: 15, AiTelehealthVideo: 25, Purchases: 1, SubtotalCents: 5000, TotalCents: 5500,
            SmsClosing: 486, AiClosing: 910));
        kavanii.UsageEntries.Add(new StubKavanii.UsageEntry(b, day, SmsUsed: 3, SmsClosing: 97));

        var first = await InScope(factory, sp => sp.GetRequiredService<UsagePullService>().PullRecentAsync(CancellationToken.None));
        Assert.Equal(2, first.Practices);
        // Every day in the window for both practices (page size 1 makes it page through).
        Assert.Equal(2 * (UsagePullService.RecentDays + 1), first.Rows);

        var row = await factory.WithDb(db => db.PracticeUsageDays.AsNoTracking().SingleAsync(r => r.PracticeId == a && r.Date == day));
        Assert.Equal(12, row.SmsSent);
        Assert.Equal(7.5m, row.PhoneMinutes);
        Assert.Equal(22m, row.VideoMinutes);
        Assert.Equal(14, row.SmsUsed);
        Assert.Equal(90, row.AiUsed);
        Assert.Equal(50, row.AiNotes);
        Assert.Equal(15, row.AiReceptionist);
        Assert.Equal(25, row.AiTelehealthVideo);
        Assert.Equal(1, row.Purchases);
        Assert.Equal(5000, row.PurchaseSubtotalCents);
        Assert.Equal(500, row.PurchaseGstCents);
        Assert.Equal(910, row.AiClosingBalance);

        // Same again: nothing doubles. A changed figure replaces the old one; a practice no longer listed is cleared.
        kavanii.UsageEntries.RemoveAll(e => e.PracticeId == b);
        kavanii.UsageEntries[0] = kavanii.UsageEntries[0] with { SmsUsed = 20 };
        await InScope(factory, sp => sp.GetRequiredService<UsagePullService>().PullRecentAsync(CancellationToken.None));
        Assert.Equal(UsagePullService.RecentDays + 1, await factory.WithDb(db => db.PracticeUsageDays.CountAsync()));
        Assert.Equal(20, (await factory.WithDb(db => db.PracticeUsageDays.AsNoTracking().SingleAsync(r => r.PracticeId == a && r.Date == day))).SmsUsed);

        var status = await (await factory.SignedInClient(StaffRole.Support)).GetFromJsonAsync<JsonElement>("/api/billing/usage/status");
        Assert.True(status.GetProperty("lastPull").GetProperty("ok").GetBoolean());
        Assert.Equal(1, status.GetProperty("lastPull").GetProperty("practices").GetInt32());
    }

    [Fact]
    public async Task A_failed_pull_is_recorded_and_the_staff_pull_checks_dates_and_role()
    {
        using var factory = Factory(new FailingKavanii());
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var failed = await billing.PostAsJsonAsync("/api/billing/usage/pull", new { });
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        var status = await billing.GetFromJsonAsync<JsonElement>("/api/billing/usage/status");
        Assert.False(status.GetProperty("lastPull").GetProperty("ok").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/usage/pull",
            new { from = Today, to = Today.AddDays(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/usage/pull",
            new { from = Today.AddDays(-500), to = Today })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/usage/pull",
            new { from = Today, to = Today.AddDays(1) })).StatusCode);

        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/billing/usage/pull", new { })).StatusCode);
    }

    [Fact]
    public async Task The_account_page_shows_this_and_last_month_with_phone_and_video_minutes_apart()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount();
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        kavanii.UsageEntries.Add(new StubKavanii.UsageEntry(account.PracticeId, Today, SmsSent: 5, PhoneMinutes: 12, VideoMinutes: 40,
            AiUsed: 100, AiReceptionist: 24, AiTelehealthVideo: 80, SmsClosing: 95, AiClosing: 400));
        kavanii.UsageEntries.Add(new StubKavanii.UsageEntry(account.PracticeId, monthStart.AddDays(-3), PhoneMinutes: 3, AiPromotion: 500));

        var billing = await factory.SignedInClient(StaffRole.Billing);
        var refreshed = await billing.PostAsync($"/api/billing/accounts/{account.Id}/usage/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Contains(kavanii.Requests, r => r.StartsWith($"GET /service/v1/practices/{account.PracticeId}/usage?from="));

        // Support can look at usage too.
        var support = await factory.SignedInClient(StaffRole.Support);
        var usage = await support.GetFromJsonAsync<JsonElement>($"/api/billing/accounts/{account.Id}/usage");
        var thisMonth = usage.GetProperty("thisMonth");
        Assert.Equal(12m, thisMonth.GetProperty("phoneMinutes").GetDecimal());
        Assert.Equal(40m, thisMonth.GetProperty("videoMinutes").GetDecimal());
        Assert.Equal(24, thisMonth.GetProperty("aiByFeature").GetProperty("receptionist").GetInt64());
        Assert.Equal(80, thisMonth.GetProperty("aiByFeature").GetProperty("telehealthVideo").GetInt64());
        Assert.Equal(3m, usage.GetProperty("lastMonth").GetProperty("phoneMinutes").GetDecimal());
        Assert.Equal(500, usage.GetProperty("lastMonth").GetProperty("ai").GetProperty("promotion").GetInt64());
        Assert.Equal(95, usage.GetProperty("smsBalance").GetInt64());
        Assert.Equal(400, usage.GetProperty("aiBalance").GetInt64());

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/billing/accounts/{account.Id}/usage/refresh", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await billing.GetAsync($"/api/billing/accounts/{Guid.NewGuid()}/usage")).StatusCode);
    }

    // ---------- Credit notices ----------

    private static Task<CreditNoticeRunResult> RunNotices(BackOfficeFactory factory) =>
        InScope(factory, sp => sp.GetRequiredService<CreditNoticeJob>().RunAsync(CancellationToken.None));

    [Fact]
    public async Task Only_the_highest_new_threshold_is_sent_once_and_running_out_is_critical_with_sms()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        kavanii.Balances.Add(new StubKavanii.Balance(practice, "sms", 80, 1000, "purchase:one"));

        var first = await RunNotices(factory);
        Assert.Equal(1, first.Sent);
        Assert.Equal(2, first.Covered);
        var (path, body) = Assert.Single(kavanii.NoticeCalls);
        Assert.Equal($"/service/v1/practices/{practice}/notices", path);
        Assert.Equal("warning", body.GetProperty("severity").GetString());
        Assert.Equal("/credits", body.GetProperty("link").GetString());
        Assert.Equal(new[] { "bell", "email" }, body.GetProperty("channels").EnumerateArray().Select(c => c.GetString()).ToArray());
        Assert.Equal(CreditNoticeJob.NoticeIdFor(practice, "sms", "purchase:one", 90), body.GetProperty("noticeId").GetString());
        var rows = await factory.WithDb(db => db.CreditNotices.AsNoTracking().OrderBy(n => n.Threshold).ToListAsync());
        Assert.Equal(new[] { CreditNoticeStatuses.Covered, CreditNoticeStatuses.Covered, CreditNoticeStatuses.Sent }, rows.Select(r => r.Status).ToArray());
        Assert.Equal("bell sent 1, email sent 1", rows[2].DeliverySummary);

        // Nothing new: nothing sent.
        Assert.Equal(0, (await RunNotices(factory)).Sent);
        Assert.Single(kavanii.NoticeCalls);

        // Down to zero: critical, by SMS too.
        kavanii.Balances[0] = kavanii.Balances[0] with { Amount = 0 };
        Assert.Equal(1, (await RunNotices(factory)).Sent);
        var critical = kavanii.NoticeCalls.Last().Body;
        Assert.Equal("critical", critical.GetProperty("severity").GetString());
        Assert.Contains("sms", critical.GetProperty("channels").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal("You've run out of SMS credits", critical.GetProperty("title").GetString());

        // A top-up starts a new cycle: half of it used sends the 50% notice again.
        kavanii.Balances[0] = new StubKavanii.Balance(practice, "sms", 400, 900, "purchase:two");
        Assert.Equal(1, (await RunNotices(factory)).Sent);
        Assert.Equal("info", kavanii.NoticeCalls.Last().Body.GetProperty("severity").GetString());
        Assert.Equal(3, kavanii.NoticeCalls.Count);
    }

    [Fact]
    public async Task A_failed_send_is_retried_with_the_same_notice_id_and_a_partial_one_too()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        kavanii.Balances.Add(new StubKavanii.Balance(practice, "ai", 500, 1000, "promotion:trial"));
        kavanii.NoticeResults.Enqueue(HttpStatusCode.ServiceUnavailable);

        var first = await RunNotices(factory);
        Assert.Equal(0, first.Sent);
        Assert.Equal(1, first.Failed);
        var row = await factory.WithDb(db => db.CreditNotices.AsNoTracking().SingleAsync());
        Assert.Equal(CreditNoticeStatuses.Failed, row.Status);
        Assert.NotNull(row.LastError);

        kavanii.NoticeDeliveryStatus = "failed";
        await RunNotices(factory);
        row = await factory.WithDb(db => db.CreditNotices.AsNoTracking().SingleAsync());
        Assert.Equal(CreditNoticeStatuses.PartlySent, row.Status);

        kavanii.NoticeDeliveryStatus = "sent";
        await RunNotices(factory);
        row = await factory.WithDb(db => db.CreditNotices.AsNoTracking().SingleAsync());
        Assert.Equal(CreditNoticeStatuses.Sent, row.Status);
        Assert.Equal(3, row.Attempts);
        Assert.Equal(3, kavanii.NoticeCalls.Count);
        Assert.Single(kavanii.NoticeCalls.Select(n => n.Body.GetProperty("noticeId").GetString()).Distinct());
        Assert.Equal(0, (await RunNotices(factory)).Sent);
    }

    [Fact]
    public async Task A_lower_failed_notice_is_covered_when_a_higher_threshold_is_passed()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        kavanii.Balances.Add(new StubKavanii.Balance(practice, "sms", 450, 1000, "purchase:x"));
        kavanii.NoticeResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        await RunNotices(factory);

        kavanii.Balances[0] = kavanii.Balances[0] with { Amount = 200 };
        var result = await RunNotices(factory);
        Assert.Equal(1, result.Sent);
        var rows = await factory.WithDb(db => db.CreditNotices.AsNoTracking().OrderBy(n => n.Threshold).ToListAsync());
        Assert.Equal(new[] { (50, CreditNoticeStatuses.Covered), (75, CreditNoticeStatuses.Sent) }, rows.Select(r => (r.Threshold, r.Status)).ToArray());
    }

    [Fact]
    public async Task No_notices_for_ended_accounts_or_without_a_connection()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var cancelled = await factory.SeedAccount(a => a.Status = BillingStatuses.Cancelled);
        kavanii.Balances.Add(new StubKavanii.Balance(cancelled.PracticeId, "sms", 0, 1000, "purchase:c"));
        var result = await RunNotices(factory);
        Assert.Equal(1, result.Checked);
        Assert.Empty(kavanii.NoticeCalls);

        using var unconnected = Factory();
        Assert.Equal(0, (await RunNotices(unconnected)).Checked);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync("/api/billing/credit-notices/run", null)).StatusCode);
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync("/api/billing/credit-notices/run", null)).StatusCode);
    }

    // ---------- Costs and margin ----------

    [Fact]
    public async Task Costs_are_added_with_later_dates_only_and_audited()
    {
        using var factory = Factory();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var start = Today.AddDays(-10);

        var added = await billing.PostAsJsonAsync("/api/billing/costs", new { key = "sms", value = 4.2m, effectiveFrom = start, note = "Burst invoice" });
        Assert.Equal(HttpStatusCode.OK, added.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "sms", value = 5m, effectiveFrom = start })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "sms", value = 5m, effectiveFrom = start.AddDays(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "sms", value = 5m, effectiveFrom = start.AddDays(1) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "fax", value = 1m, effectiveFrom = start })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "stripe.percent", value = 101m, effectiveFrom = start })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.PostAsJsonAsync("/api/billing/costs",
            new { key = "sms", value = -1m, effectiveFrom = start.AddDays(5) })).StatusCode);

        var list = await billing.GetFromJsonAsync<JsonElement>("/api/billing/costs");
        var items = list.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        Assert.Equal(1, items.Count(i => i.GetProperty("inForce").GetBoolean()));
        Assert.Equal(5m, items.Single(i => i.GetProperty("inForce").GetBoolean()).GetProperty("value").GetDecimal());
        Assert.Equal(UnitCostKeys.All.Count, list.GetProperty("keys").GetArrayLength());
        Assert.Equal(2, await factory.WithDb(db => db.AuditEvents.CountAsync(e => e.Action == UsageStaffEndpoints.AuditCost)));
    }

    [Fact]
    public async Task Margin_is_for_billing_staff_who_can_see_revenue()
    {
        using var factory = Factory();
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/billing/margin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/billing/margin.csv")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/billing/costs")).StatusCode);

        // Sales can see revenue but can't change billing: they can look, not add costs.
        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/billing/margin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/billing/costs",
            new { key = "sms", value = 4m, effectiveFrom = Today })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/billing/margin")).StatusCode);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.GetAsync("/api/billing/margin?month=2019-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.GetAsync($"/api/billing/margin?month={Today.AddMonths(2):yyyy-MM}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await billing.GetAsync("/api/billing/margin?month=december")).StatusCode);
    }

    [Fact]
    public async Task The_margin_report_adds_subscription_and_credits_less_costs_with_totals_by_plan_and_csv()
    {
        using var factory = Factory();
        var paying = await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active;
            a.PlanCode = "KAV102";
            a.CreatedUtc = DateTime.UtcNow.AddMonths(-3);
        });
        var trial = await factory.SeedAccount(a => a.PlanCode = "KAV101");
        var stranger = Guid.NewGuid();
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        await factory.WithDb(async db =>
        {
            db.PracticeUsageDays.AddRange(
                new PracticeUsageDay { PracticeId = paying.PracticeId, Date = monthStart, SmsUsed = 200, AiNotes = 100, AiUsed = 100, PhoneMinutes = 10 },
                new PracticeUsageDay { PracticeId = trial.PracticeId, Date = monthStart, SmsUsed = 50 },
                new PracticeUsageDay { PracticeId = stranger, Date = monthStart, Purchases = 1, PurchaseSubtotalCents = 2000, PurchaseTotalCents = 2200 },
                // Last month: not counted.
                new PracticeUsageDay { PracticeId = paying.PracticeId, Date = monthStart.AddDays(-1), SmsUsed = 9999 });
            db.UnitCosts.AddRange(
                new UnitCost { Key = UnitCostKeys.Sms, Value = 5m, EffectiveFrom = monthStart.AddMonths(-6), CreatedUtc = DateTime.UtcNow },
                new UnitCost { Key = UnitCostKeys.AiNotes, Value = 1m, EffectiveFrom = monthStart.AddMonths(-6), CreatedUtc = DateTime.UtcNow },
                new UnitCost { Key = UnitCostKeys.PhoneMinute, Value = 2m, EffectiveFrom = monthStart.AddMonths(-6), CreatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });

        var billing = await factory.SignedInClient(StaffRole.Billing);
        var report = await billing.GetFromJsonAsync<JsonElement>($"/api/billing/margin?month={Today:yyyy-MM}");
        var rows = report.GetProperty("practices").EnumerateArray().ToList();
        Assert.Equal(3, rows.Count);

        var p = rows.Single(r => r.GetProperty("practiceId").GetGuid() == paying.PracticeId);
        Assert.Equal(8500, p.GetProperty("subscriptionRevenueCents").GetInt64());
        Assert.Equal(1000 + 100 + 20, p.GetProperty("costCents").GetInt64());
        Assert.Equal(8500 - 1120, p.GetProperty("marginCents").GetInt64());
        Assert.Equal("Up to 5 practitioners", p.GetProperty("planName").GetString());

        var t = rows.Single(r => r.GetProperty("practiceId").GetGuid() == trial.PracticeId);
        Assert.Equal(0, t.GetProperty("revenueCents").GetInt64());
        Assert.Equal(-250, t.GetProperty("marginCents").GetInt64());

        var s = rows.Single(r => r.GetProperty("practiceId").GetGuid() == stranger);
        Assert.Equal(2000, s.GetProperty("creditRevenueCents").GetInt64());
        Assert.Equal("Practice not in billing yet", s.GetProperty("practiceName").GetString());

        var totals = report.GetProperty("totals");
        Assert.Equal(8500 + 2000, totals.GetProperty("revenueCents").GetInt64());
        Assert.Equal(1120 + 250, totals.GetProperty("costCents").GetInt64());
        Assert.Equal(3, report.GetProperty("byPlan").GetArrayLength());
        // Costs never entered are listed so nobody mistakes them for free.
        Assert.Contains(report.GetProperty("missingCosts").EnumerateArray(), m => m.GetString()!.StartsWith("Amazon Chime"));

        var csv = await billing.GetAsync($"/api/billing/margin.csv?month={Today:yyyy-MM}");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.Contains("Practice,Plan,Status", text);
        Assert.Contains(paying.PracticeName, text);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == UsageStaffEndpoints.AuditExport)));
    }

    /// <summary>A Kavanii that always fails, for the "pull failed" path.</summary>
    private sealed class FailingKavanii : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(request.RequestUri!.AbsolutePath == "/service/token"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new { access_token = "t", token_type = "Bearer", expires_in = 900 }),
                }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }
}
