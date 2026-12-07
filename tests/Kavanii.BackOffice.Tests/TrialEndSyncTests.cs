using System.Net;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The Back Office owns the trial end (decision 2026-12-07): the practice sync gives every trial an end date and sends it
/// to Kavanii, so Kavanii's Plan and licences page and the Back Office show the same days left.
/// </summary>
public class TrialEndSyncTests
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

    private static Task<List<KavaniiSubscriptionUpdate>> Queued(BackOfficeFactory factory, Guid practiceId) =>
        factory.WithDb(async db => (await db.KavaniiOutbox.AsNoTracking().Where(o => o.PracticeId == practiceId).ToListAsync())
            .Select(o => JsonSerializer.Deserialize<KavaniiSubscriptionUpdate>(o.PayloadJson, BillingService.PayloadJson)!).ToList());

    [Fact]
    public async Task A_trial_without_an_end_gets_its_start_plus_the_trial_length_and_kavanii_is_told()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var registered = DateTime.UtcNow.AddDays(-2);
        var account = await factory.SeedAccount(a => { a.TrialEndsUtc = null; a.TrialStartedUtc = registered; a.PlanCode = null; });
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "trial"));

        await Sync(factory);

        var ends = (await factory.Account(account.PracticeId)).TrialEndsUtc;
        Assert.NotNull(ends);
        Assert.True(Math.Abs((ends!.Value - registered.AddDays(14)).TotalMinutes) < 1, $"Expected about {registered.AddDays(14):u}, got {ends:u}");
        var sent = Assert.Single(await Queued(factory, account.PracticeId));
        Assert.Equal("trial", sent.Status);
        Assert.Equal(ends.Value, sent.TrialEndsAt!.Value, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Kavanii_s_own_trial_end_is_used_when_it_has_one()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var kavaniiEnd = new DateTime(2027, 1, 20, 13, 0, 0, DateTimeKind.Utc);
        var account = await factory.SeedAccount(a => { a.TrialEndsUtc = null; a.PlanCode = null; });
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "trial", TrialEndsAt: kavaniiEnd));

        await Sync(factory);

        Assert.Equal(kavaniiEnd, (await factory.Account(account.PracticeId)).TrialEndsUtc);
    }

    [Fact]
    public async Task An_old_trial_is_never_given_an_end_sooner_than_a_week_away()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var account = await factory.SeedAccount(a => { a.TrialEndsUtc = null; a.RegisteredUtc = DateTime.UtcNow.AddDays(-90); a.PlanCode = null; });
        kavanii.Practices.Add(new StubKavanii.Practice(account.PracticeId, account.PracticeName, "trial"));

        await Sync(factory);

        var ends = (await factory.Account(account.PracticeId)).TrialEndsUtc!.Value;
        Assert.True(ends >= DateTime.UtcNow.AddDays(KavaniiPracticeSync.MinimumDaysWhenFilled).AddMinutes(-1), $"Ended too soon: {ends:u}");
        Assert.True(ends <= DateTime.UtcNow.AddDays(KavaniiPracticeSync.MinimumDaysWhenFilled).AddMinutes(1), $"Ended too late: {ends:u}");
    }

    [Fact]
    public async Task A_trial_kavanii_never_heard_about_is_sent_once_and_paying_practices_are_left_alone()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var trial = await factory.SeedAccount();
        var paying = await factory.SeedAccount(a => { a.Status = BillingStatuses.Active; a.TrialEndsUtc = null; });
        kavanii.Practices.Add(new StubKavanii.Practice(trial.PracticeId, trial.PracticeName, "trial"));
        kavanii.Practices.Add(new StubKavanii.Practice(paying.PracticeId, paying.PracticeName, "active"));

        await Sync(factory);
        await Sync(factory);

        var sent = Assert.Single(await Queued(factory, trial.PracticeId));
        Assert.Equal(trial.TrialEndsUtc!.Value, sent.TrialEndsAt!.Value, TimeSpan.FromSeconds(1));
        Assert.Empty(await Queued(factory, paying.PracticeId));
        Assert.Null((await factory.Account(paying.PracticeId)).TrialEndsUtc);
    }

    [Fact]
    public async Task A_new_trial_found_in_kavanii_gets_an_end_and_is_sent_back()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        kavanii.Practices.Add(new StubKavanii.Practice(practice, "New Trial Practice", "trial"));

        await Sync(factory);

        var account = await factory.Account(practice);
        Assert.NotNull(account.TrialEndsUtc);
        var sent = Assert.Single(await Queued(factory, practice));
        Assert.Equal(account.TrialEndsUtc!.Value, sent.TrialEndsAt!.Value, TimeSpan.FromSeconds(1));
    }
}
