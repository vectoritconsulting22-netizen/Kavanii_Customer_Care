using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Native trial management: lanes, the likelihood score and its task, and the sales actions.</summary>
public sealed class TrialsTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static DateTime Now => DateTime.UtcNow;

    /// <summary>The card for an account on the board, and the lane it's in ("expired" for recently expired).</summary>
    private static (string Lane, JsonElement Card)? Find(JsonElement board, Guid accountId)
    {
        foreach (var lane in board.GetProperty("lanes").EnumerateArray().Append(board.GetProperty("recentlyExpired")))
            foreach (var card in lane.GetProperty("items").EnumerateArray())
                if (card.GetProperty("accountId").GetGuid() == accountId)
                    return (lane.GetProperty("id").GetString()!, card);
        return null;
    }

    private Task<BillingAccount> Trial(Action<BillingAccount> change) => factory.SeedAccount(a =>
    {
        a.TrialStartedUtc = Now.AddDays(-10);
        a.TrialEndsUtc = Now.AddDays(20);
        change(a);
    });

    [Fact]
    public async Task Trials_sit_in_the_right_lane()
    {
        var starting = await Trial(a => { a.TrialStartedUtc = Now.AddDays(-2); a.TrialEndsUtc = Now.AddDays(28); });
        var startingFromCreated = await Trial(a => { a.TrialStartedUtc = null; a.CreatedUtc = Now.AddDays(-1); });
        var engaged = await Trial(a => a.OnboardingPercent = 60);
        var engagedActive = await Trial(a => { a.OnboardingPercent = 35; a.LastActiveUtc = Now.AddDays(-1); });
        var quiet = await Trial(a => { a.OnboardingPercent = 80; a.LastActiveUtc = Now.AddDays(-6); });
        var lowOnboarding = await Trial(a => { a.OnboardingPercent = 10; a.LastActiveUtc = Now.AddHours(-3); });
        var ending = await Trial(a => { a.TrialStartedUtc = Now.AddDays(-25); a.TrialEndsUtc = Now.AddDays(3); a.OnboardingPercent = 90; });
        var endingAndNew = await Trial(a => { a.TrialStartedUtc = Now.AddDays(-1); a.TrialEndsUtc = Now.AddDays(5); });
        var expired = await Trial(a => { a.Status = BillingStatuses.TrialExpired; a.TrialEndsUtc = Now.AddDays(-5); });
        var longExpired = await Trial(a => { a.Status = BillingStatuses.TrialExpired; a.TrialEndsUtc = Now.AddDays(-40); });
        var paying = await Trial(a => a.Status = BillingStatuses.Active);

        var support = await factory.SignedInClient(StaffRole.Support);
        var response = await support.GetAsync("/api/trials");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var board = await Json(response);

        Assert.Equal(TrialLanes.Starting, Find(board, starting.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Starting, Find(board, startingFromCreated.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Engaged, Find(board, engaged.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Engaged, Find(board, engagedActive.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.AtRisk, Find(board, quiet.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.AtRisk, Find(board, lowOnboarding.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Ending, Find(board, ending.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Ending, Find(board, endingAndNew.Id)!.Value.Lane);
        Assert.Equal(TrialLanes.Expired, Find(board, expired.Id)!.Value.Lane);
        Assert.Null(Find(board, longExpired.Id));
        Assert.Null(Find(board, paying.Id));

        foreach (var lane in board.GetProperty("lanes").EnumerateArray())
            Assert.Equal(lane.GetProperty("items").GetArrayLength(), lane.GetProperty("count").GetInt32());

        var card = Find(board, starting.Id)!.Value.Card;
        Assert.Equal(3, card.GetProperty("day").GetInt32());
        Assert.Equal(30, card.GetProperty("lengthDays").GetInt32());
        Assert.Equal(14, board.GetProperty("defaultTrialDays").GetInt32()); // D2
    }

    [Fact]
    public async Task A_likely_trial_gets_one_task_for_its_rep()
    {
        var rep = await factory.SeedStaff(StaffRole.Sales);
        var likely = await Trial(a =>
        {
            a.PracticeName = "Harbour Chiro " + Guid.NewGuid().ToString("N")[..4];
            a.OnboardingPercent = 100;
            a.LastActiveUtc = Now.AddHours(-5);
            a.SalesRepId = rep.Id;
        });
        var unlikely = await Trial(a => a.OnboardingPercent = 20);

        var client = await factory.SignedInClient(StaffRole.Sales);
        var board = await Json(await client.GetAsync("/api/trials"));
        var card = Find(board, likely.Id)!.Value.Card;
        Assert.Equal(100, card.GetProperty("likelihood").GetInt32());
        Assert.True(card.GetProperty("likely").GetBoolean());
        Assert.True(card.GetProperty("taskMade").GetBoolean());
        Assert.Equal("Test Sales", card.GetProperty("repName").GetString());
        var reasons = card.GetProperty("reasons").EnumerateArray().ToList();
        Assert.Equal(100, reasons.Sum(r => r.GetProperty("points").GetInt32()));
        Assert.Contains(reasons, r => r.GetProperty("label").GetString() == "A sales rep is working it");

        var low = Find(board, unlikely.Id)!.Value.Card;
        Assert.True(low.GetProperty("likelihood").GetInt32() < TrialRules.LikelyThreshold);
        Assert.False(low.GetProperty("taskMade").GetBoolean());

        // Loading again and the scheduled check make no second task.
        await client.GetAsync("/api/trials");
        await factory.WithDb(db => TrialTasks.RunAsync(db, TimeProvider.System, CancellationToken.None));
        var tasks = await factory.WithDb(db => db.Set<SalesTask>().Where(t => t.AccountId == likely.Id).ToListAsync());
        var task = Assert.Single(tasks);
        Assert.Equal(rep.Id, task.AssigneeId);
        Assert.Equal($"Likely to convert: call {likely.PracticeName}", task.Title);
        Assert.Equal("system", task.CreatedBy);
        Assert.Empty(await factory.WithDb(db => db.Set<SalesTask>().Where(t => t.AccountId == unlikely.Id).ToListAsync()));

        // Done once, it stays done: no new task.
        var done = await client.PostAsync($"/api/trials/tasks/{task.Id}/done", null);
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/trials/tasks/{task.Id}/done", null)).StatusCode);
        await factory.WithDb(db => TrialTasks.RunAsync(db, TimeProvider.System, CancellationToken.None));
        Assert.Single(await factory.WithDb(db => db.Set<SalesTask>().Where(t => t.AccountId == likely.Id).ToListAsync()));
    }

    [Fact]
    public async Task The_scheduled_check_makes_a_task_on_its_own()
    {
        var likely = await Trial(a => { a.OnboardingPercent = 90; a.LastActiveUtc = Now.AddDays(-1); });
        var made = await factory.WithDb(db => TrialTasks.RunAsync(db, TimeProvider.System, CancellationToken.None));
        Assert.True(made >= 1);
        var task = await factory.WithDb(db => db.Set<SalesTask>().SingleAsync(t => t.AccountId == likely.Id));
        Assert.Null(task.AssigneeId);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e =>
            e.Action == TrialTasks.AuditAction && e.Target!.Contains(likely.Id.ToString()))));
    }

    [Fact]
    public async Task Extending_needs_a_reason_and_tells_kavanii()
    {
        var trial = await Trial(_ => { });
        var oldEnd = trial.TrialEndsUtc!.Value;
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var url = $"/api/trials/{trial.Id}/extend";

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(url, new { days = 7 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(url, new { days = 7, reason = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(url, new { days = 7, reason = new string('x', 501) })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(url, new { days = 31, reason = "Busy month" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(url, new { days = 0, reason = "Busy month" })).StatusCode);
        Assert.Empty(await factory.WithDb(db => db.KavaniiOutbox.Where(o => o.PracticeId == trial.PracticeId).ToListAsync()));

        var response = await sales.PostAsJsonAsync(url, new { days = 7, reason = "Owner on leave until next week" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await Json(response);
        Assert.Single(detail.GetProperty("extensions").EnumerateArray());

        var saved = await factory.Account(trial.PracticeId);
        Assert.Equal(oldEnd.AddDays(7), saved.TrialEndsUtc!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(BillingStatuses.TrialExtended, saved.Status);

        var extension = await factory.WithDb(db => db.Set<TrialExtension>().SingleAsync(x => x.AccountId == trial.Id));
        Assert.Equal(7, extension.Days);
        Assert.Equal("Owner on leave until next week", extension.Reason);
        Assert.Equal("Test Sales", extension.StaffName);

        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == trial.PracticeId));
        Assert.Null(push.SentUtc);
        Assert.Contains("\"status\":\"trial_extended\"", push.PayloadJson);
        Assert.Contains($"\"trialEndsAt\":\"{saved.TrialEndsUtc:yyyy-MM-dd}", push.PayloadJson);

        var audit = await factory.WithDb(db => db.AuditEvents.SingleAsync(e =>
            e.Action == TrialAuditActions.Extend && e.Target!.Contains(trial.Id.ToString())));
        Assert.Contains("Owner on leave", audit.Detail);
    }

    [Fact]
    public async Task An_expired_trial_can_be_reactivated()
    {
        var trial = await Trial(a => { a.Status = BillingStatuses.TrialExpired; a.TrialEndsUtc = Now.AddDays(-3); });
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var response = await admin.PostAsJsonAsync($"/api/trials/{trial.Id}/extend", new { days = 14, reason = "Wants to try the new SMS reminders" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var saved = await factory.Account(trial.PracticeId);
        Assert.Equal(BillingStatuses.TrialExtended, saved.Status);
        Assert.Equal(Now.AddDays(14), saved.TrialEndsUtc!.Value, TimeSpan.FromMinutes(1));
        var push = await factory.WithDb(db => db.KavaniiOutbox.SingleAsync(o => o.PracticeId == trial.PracticeId));
        Assert.Contains("\"status\":\"trial_extended\"", push.PayloadJson);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e =>
            e.Action == TrialAuditActions.Reactivate && e.Target!.Contains(trial.Id.ToString()))));

        var detail = await Json(await admin.GetAsync($"/api/trials/{trial.Id}"));
        Assert.Equal("trial_extended", detail.GetProperty("trial").GetProperty("status").GetString());
        Assert.Contains(detail.GetProperty("history").EnumerateArray(),
            h => h.GetProperty("action").GetString() == TrialAuditActions.Reactivate);
    }

    [Fact]
    public async Task Support_can_look_but_not_act_and_technical_cannot_look()
    {
        var trial = await Trial(_ => { });
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"/api/trials/{trial.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/trials/tasks?mine=true")).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/trials/{trial.Id}/extend", new { days = 5, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/trials/{trial.Id}/rep", new { staffId = (Guid?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/trials/{trial.Id}/progress", new { onboardingPercent = 50 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"/api/trials/{trial.Id}/subscribe-link", new { planCode = "KAV101", interval = "month" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsync($"/api/trials/tasks/{Guid.NewGuid()}/done", null)).StatusCode);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.PostAsJsonAsync($"/api/trials/{trial.Id}/extend", new { days = 5, reason = "x" })).StatusCode);

        var technical = await factory.SignedInClient(StaffRole.Technical);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/trials")).StatusCode);
        Assert.Equal(trial.TrialEndsUtc!.Value, (await factory.Account(trial.PracticeId)).TrialEndsUtc!.Value, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task The_subscribe_link_is_a_stripe_checkout_and_charges_nothing()
    {
        await factory.SeedPlanPrices();
        var trial = await Trial(_ => { });
        var sales = await factory.SignedInClient(StaffRole.Sales);

        var response = await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/subscribe-link", new { planCode = "KAV102", interval = "month" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty((await Json(response)).GetProperty("url").GetString()));

        var session = Assert.Single(factory.Stripe.Sessions, s => s.PracticeId == trial.PracticeId);
        Assert.Equal("price_KAV102_month", session.PriceId);
        // Still on its trial, so Stripe's trial runs to the same day: the first charge is when the trial ends.
        Assert.Equal(trial.TrialEndsUtc!.Value, session.TrialEnd!.Value, TimeSpan.FromSeconds(1));

        var saved = await factory.Account(trial.PracticeId);
        Assert.Equal(BillingStatuses.Trial, saved.Status);
        Assert.Null(saved.StripeSubscriptionId);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e =>
            e.Action == TrialAuditActions.SubscribeLink && e.Target!.Contains(trial.Id.ToString()))));

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/subscribe-link", new { planCode = "NOPE", interval = "month" })).StatusCode);
    }

    [Fact]
    public async Task A_rep_can_be_assigned_and_sees_their_tasks()
    {
        var trial = await Trial(a => { a.OnboardingPercent = 100; a.LastActiveUtc = Now.AddHours(-1); });
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var me = (await Json(await sales.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        var billingStaff = await factory.SeedStaff(StaffRole.Billing);

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/rep", new { staffId = billingStaff.Id })).StatusCode);

        // The board makes the (unassigned) task; assigning the rep hands it over.
        await sales.GetAsync("/api/trials");
        var response = await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/rep", new { staffId = me });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(me, (await factory.Account(trial.PracticeId)).SalesRepId);

        var mine = await Json(await sales.GetAsync("/api/trials/tasks?mine=true"));
        Assert.Contains(mine.GetProperty("items").EnumerateArray(), t => t.GetProperty("accountId").GetGuid() == trial.Id);

        var reps = await Json(await sales.GetAsync("/api/trials/reps"));
        Assert.Contains(reps.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == me);
        Assert.DoesNotContain(reps.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == billingStaff.Id);

        var progress = await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/progress", new { onboardingPercent = 45 });
        Assert.Equal(HttpStatusCode.OK, progress.StatusCode);
        Assert.Equal(45, (await factory.Account(trial.PracticeId)).OnboardingPercent);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/trials/{trial.Id}/progress", new { onboardingPercent = 120 })).StatusCode);
    }
}
