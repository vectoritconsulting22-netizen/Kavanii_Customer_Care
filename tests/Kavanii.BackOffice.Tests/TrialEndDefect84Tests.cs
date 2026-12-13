using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Defect 84: practices were paused while still on their free trial. Kavanii's trial end was a last-day date ("to the end of
/// that day"); the Back Office read it as midnight UTC (11 am in Sydney on the last day) and sent that back to Kavanii as the
/// exact end. A picked "extend to" date did the same. These tests keep a last day to the end of that day in Sydney.
/// </summary>
public class TrialEndDefect84RuleTests
{
    private static DateTime Utc(int y, int m, int d, int h = 0) => new(y, m, d, h, 0, 0, DateTimeKind.Utc);

    [Theory]
    // Summer (UTC+11) and winter (UTC+10).
    [InlineData(2026, 12, 26, 13)]
    [InlineData(2027, 6, 15, 14)]
    // Daylight time ends at 03:00 on 4 April 2027; it starts at 02:00 on 3 October 2027.
    [InlineData(2027, 4, 3, 13)]
    [InlineData(2027, 4, 4, 14)]
    [InlineData(2027, 10, 2, 14)]
    [InlineData(2027, 10, 3, 13)]
    public void A_last_day_from_kavanii_runs_to_midnight_in_Sydney(int y, int m, int d, int expectedHour)
    {
        var lastDay = new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Unspecified);
        var end = TrialDates.FromKavanii(lastDay);
        Assert.Equal(Utc(y, m, d, expectedHour), end);
        Assert.Equal(DateTimeKind.Utc, end.Kind);
        Assert.Equal(end, TrialDates.EndOfDay(lastDay));
    }

    [Fact]
    public void An_exact_moment_from_kavanii_is_kept()
    {
        var exact = Utc(2026, 12, 26, 13);
        Assert.Equal(exact, TrialDates.FromKavanii(exact));
        // An unmarked time other than midnight is a moment, not a date.
        Assert.Equal(exact, TrialDates.FromKavanii(DateTime.SpecifyKind(exact, DateTimeKind.Unspecified)));
        var local = new DateTime(2026, 12, 26, 9, 0, 0, DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime(), TrialDates.FromKavanii(local));
    }

    [Fact]
    public void A_picked_date_keeps_access_to_the_end_of_that_day()
    {
        // The page sends "2026-12-31T00:00:00Z" for 31 December.
        Assert.Equal(Utc(2026, 12, 31, 13), TrialDates.FromStaffChoice(Utc(2026, 12, 31)));
        var exact = new DateTime(2026, 12, 31, 5, 30, 0, DateTimeKind.Utc);
        Assert.Equal(exact, TrialDates.FromStaffChoice(exact));
    }

    [Fact]
    public void The_filled_trial_end_uses_the_end_of_kavanii_s_last_day()
    {
        var now = Utc(2026, 12, 13, 1);
        var account = new BillingAccount { PracticeName = "Rule Physio", Status = BillingStatuses.Trial, CreatedUtc = now };
        var lastDay = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(Utc(2026, 12, 26, 13), KavaniiPracticeSync.FilledTrialEnd(account, lastDay, 14, now));
        Assert.Equal(Utc(2026, 12, 26, 13), KavaniiPracticeSync.FilledTrialEnd(account, Utc(2026, 12, 26, 13), 14, now));
    }

    [Fact]
    public void The_status_check_ends_a_trial_at_its_end_not_before()
    {
        var end = Utc(2026, 12, 26, 13);
        BillingAccount Trial() => new()
        {
            PracticeName = "Rule Physio", Status = BillingStatuses.Trial, TrialEndsUtc = end, StatusChangedUtc = end.AddDays(-14),
            UpdatedUtc = end.AddDays(-14),
        };
        Assert.Null(SubscriptionLifecycleJob.Next(Trial(), end.AddSeconds(-1), 7, 14));
        Assert.Equal(BillingStatuses.TrialExpired, SubscriptionLifecycleJob.Next(Trial(), end, 7, 14)?.Status);
        Assert.Equal(BillingStatuses.TrialExpired, SubscriptionLifecycleJob.Next(Trial(), end.AddSeconds(1), 7, 14)?.Status);
        // The old reading of the last day (11 am in Sydney, 00:00 UTC) is still inside the trial.
        Assert.Null(SubscriptionLifecycleJob.Next(Trial(), Utc(2026, 12, 26, 0), 7, 14));
        // A trial that chose a plan carries on into it.
        var paid = Trial();
        paid.StripeSubscriptionId = "sub_test";
        Assert.Null(SubscriptionLifecycleJob.Next(paid, end.AddDays(1), 7, 14));
    }

    [Fact]
    public void The_audit_detail_names_the_end_and_the_last_day()
    {
        var detail = KavaniiPracticeSync.TrialEndDetail(Utc(2026, 12, 26, 13), new DateTime(2026, 12, 26));
        Assert.Contains("2026-12-26 13:00 UTC", detail);
        Assert.Contains("last day 26 Dec 2026 in Sydney", detail);
        Assert.Contains("Kavanii sent 2026-12-26 00:00", detail);
    }
}

public class TrialEndDefect84Tests
{
    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static async Task Sync(BackOfficeFactory factory)
    {
        var staff = await factory.SignedInClient(StaffRole.Admin);
        var response = await staff.PostAsync("/api/billing/sync-kavanii", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_new_trial_with_kavanii_s_last_day_gets_the_end_of_that_day_and_kavanii_is_told_that()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        // Kavanii (before defect 84) sent the last day with no time zone: "2027-01-20T00:00:00".
        var lastDay = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(10), DateTimeKind.Unspecified);
        kavanii.Practices.Add(new StubKavanii.Practice(practice, "Last Day Physio", "trial", TrialEndsAt: lastDay));

        await Sync(factory);

        var expected = TrialDates.EndOfDay(lastDay);
        var account = await factory.Account(practice);
        Assert.Equal(expected, account.TrialEndsUtc);
        Assert.NotEqual(TimeSpan.Zero, account.TrialEndsUtc!.Value.TimeOfDay);
        var row = await factory.WithDb(db => db.KavaniiOutbox.AsNoTracking().SingleAsync(o => o.PracticeId == practice));
        var sent = JsonSerializer.Deserialize<KavaniiSubscriptionUpdate>(row.PayloadJson, BillingService.PayloadJson)!;
        Assert.Equal(expected, sent.TrialEndsAt!.Value, TimeSpan.FromSeconds(1));

        // The trial end is in the audit log.
        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking()
            .SingleAsync(e => e.Action == BillingAuditActions.TrialEnd && e.Target!.Contains(practice.ToString())));
        Assert.Equal("system", audit.ActorType);
        Assert.Contains("Trial end set to", audit.Detail);
    }

    [Fact]
    public async Task Extending_to_a_date_keeps_access_to_the_end_of_that_day_and_is_audited()
    {
        using var factory = new BackOfficeFactory();
        var account = await factory.SeedAccount();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        var picked = DateTime.UtcNow.Date.AddDays(20);

        var response = await billing.PostAsJsonAsync($"/api/billing/accounts/{account.Id}/extend-trial",
            new { trialEndsUtc = $"{picked:yyyy-MM-dd}T00:00:00Z" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var expected = TrialDates.EndOfDay(picked);
        var stored = await factory.Account(account.PracticeId);
        Assert.Equal(expected, stored.TrialEndsUtc);
        Assert.Equal(BillingStatuses.TrialExtended, stored.Status);
        var push = await factory.WithDb(db => db.KavaniiOutbox.AsNoTracking().SingleAsync(o => o.PracticeId == account.PracticeId));
        Assert.Contains($"\"trialEndsAt\":\"{expected:yyyy-MM-ddTHH:mm:ss}Z\"", push.PayloadJson);

        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking().SingleAsync(e =>
            e.Action == BillingAuditActions.ExtendTrial && e.Target!.Contains(account.PracticeId.ToString())));
        Assert.Equal("staff", audit.ActorType);
        var history = await factory.WithDb(db => db.SubscriptionChanges.AsNoTracking()
            .Where(c => c.AccountId == account.Id && c.Field == SubscriptionChangeFields.Status).OrderByDescending(c => c.Id).FirstAsync());
        Assert.Equal(BillingStatuses.TrialExtended, history.NewValue);
    }
}
