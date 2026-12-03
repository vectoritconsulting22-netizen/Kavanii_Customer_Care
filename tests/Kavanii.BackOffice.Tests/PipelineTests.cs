using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Pipeline stages and opportunities: demos, value and close date, lost reasons, trial sync and the daily list.</summary>
public sealed class PipelineTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<Guid> NewLead(HttpClient client, string name) =>
        (await Json(await client.PostAsJsonAsync("/api/marketing/leads", new { practiceName = name + " " + Guid.NewGuid().ToString("N")[..6] })))
            .GetProperty("id").GetGuid();

    [Fact]
    public void The_kavanii_account_decides_the_trial_stage()
    {
        var now = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc);
        var a = new BillingAccount { Status = BillingStatuses.Trial };
        Assert.Equal(LeadStatuses.Trial, PipelineRules.StageFromAccount(a, now.AddDays(3), now));
        Assert.Equal(LeadStatuses.TrialExpired, PipelineRules.StageFromAccount(a, now.AddDays(-1), now));
        a.Status = BillingStatuses.Active;
        Assert.Equal(LeadStatuses.Won, PipelineRules.StageFromAccount(a, now.AddDays(-1), now));
        a.Status = BillingStatuses.Cancelled;
        Assert.Equal(LeadStatuses.TrialExpired, PipelineRules.StageFromAccount(a, now.AddDays(3), now));
        // Every stage from a booked demo on counts toward the forecast's demos.
        Assert.Contains(LeadStatuses.Proposal, PipelineRules.DemoOrLater);
        Assert.Contains(LeadStatuses.TrialExpired, ResultsRules.QualifiedStatuses);
        Assert.DoesNotContain(LeadStatuses.Interested, PipelineRules.DemoOrLater);
    }

    [Fact]
    public async Task A_demo_is_booked_then_completed_and_the_follow_up_shows_on_my_list()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var id = await NewLead(sales, "Demo Physio");

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo", new { at = DateTime.UtcNow.AddDays(-2) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo/outcome", new { outcome = "completed" })).StatusCode);

        var at = DateTime.UtcNow.AddDays(2);
        var booked = await Json(await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo", new { at, note = "Practice manager" }));
        Assert.Equal("demo-booked", booked.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, booked.GetProperty("ownerId").ValueKind);
        var pipeline = booked.GetProperty("pipeline");
        Assert.Equal(at, pipeline.GetProperty("demoAtUtc").GetDateTime().ToUniversalTime(), TimeSpan.FromSeconds(1));
        Assert.Contains("Practice manager", pipeline.GetProperty("nextAction").GetString());

        // It happened; the follow-up is set for yesterday so it's overdue now.
        var done = await Json(await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo/outcome",
            new { outcome = "completed", note = "Send the proposal", followUpAt = DateTime.UtcNow.AddDays(-1) }));
        Assert.Equal("demo-completed", done.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, done.GetProperty("pipeline").GetProperty("demoCompletedUtc").ValueKind);

        var events = await factory.WithDb(db => db.Set<LeadEvent>().AsNoTracking()
            .Where(e => e.LeadId == id && e.Kind == LeadEventKinds.Status).Select(e => e.Code).ToListAsync());
        Assert.Contains(LeadStatuses.DemoBooked, events);
        Assert.Contains(LeadStatuses.DemoCompleted, events);

        var mine = await Json(await sales.GetAsync("/api/marketing/today"));
        var item = mine.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("leadId").GetGuid() == id);
        Assert.Equal("overdue", item.GetProperty("kind").GetString());
        Assert.Equal("Send the proposal", item.GetProperty("what").GetString());
        var all = await Json(await sales.GetAsync("/api/marketing/today?owner=all"));
        Assert.Contains(all.GetProperty("items").EnumerateArray(), i => i.GetProperty("leadId").GetGuid() == id);
        Assert.True(all.GetProperty("byOwner").GetArrayLength() >= 1);

        // Someone else's list doesn't show it.
        var other = await Json(await sales.GetAsync($"/api/marketing/today?owner={Guid.NewGuid()}"));
        Assert.DoesNotContain(other.GetProperty("items").EnumerateArray(), i => i.GetProperty("leadId").GetGuid() == id);
    }

    [Fact]
    public async Task A_no_show_moves_the_lead_to_follow_up()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var id = await NewLead(sales, "No Show Chiro");
        await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo", new { at = DateTime.UtcNow.AddHours(3) });
        var r = await Json(await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo/outcome", new { outcome = "no-show" }));
        Assert.Equal("follow-up", r.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("pipeline").GetProperty("demoCompletedUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, r.GetProperty("pipeline").GetProperty("demoAtUtc").ValueKind);
        var all = await Json(await sales.GetAsync("/api/marketing/today?owner=all"));
        Assert.DoesNotContain(all.GetProperty("items").EnumerateArray(), i => i.GetProperty("leadId").GetGuid() == id && i.GetProperty("kind").GetString() == "demo");
        await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo", new { at = DateTime.UtcNow.AddHours(3) });
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo/outcome", new { outcome = "maybe" })).StatusCode);
    }

    [Fact]
    public async Task Lost_needs_a_reason_and_reopening_clears_it()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var id = await NewLead(sales, "Lost Podiatry");
        var path = $"/api/marketing/leads/{id}/status";

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(path, new { status = "lost" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync(path, new { status = "lost", lostReason = "vibes" })).StatusCode);
        var lost = await Json(await sales.PostAsJsonAsync(path, new { status = "lost", lostReason = "competitor", lostNote = "Went with another system" }));
        Assert.Equal("lost", lost.GetProperty("status").GetString());
        Assert.Equal("competitor", lost.GetProperty("pipeline").GetProperty("lostReason").GetString());

        // A closed lead can't have a demo booked until it's reopened.
        Assert.Equal(HttpStatusCode.Conflict, (await sales.PostAsJsonAsync($"/api/marketing/leads/{id}/demo", new { at = DateTime.UtcNow.AddDays(1) })).StatusCode);

        // Not interested doesn't need a reason.
        Assert.Equal(HttpStatusCode.OK, (await sales.PostAsJsonAsync(path, new { status = "not-interested" })).StatusCode);
        var reopened = await Json(await sales.PostAsJsonAsync(path, new { status = "interested" }));
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("pipeline").GetProperty("lostReason").ValueKind);
        Assert.Equal(1, await factory.WithDb(db => db.Set<LeadEvent>().CountAsync(e => e.LeadId == id && e.Code == LeadStatuses.Lost && e.Detail!.Contains("competitor"))));
    }

    [Fact]
    public async Task The_opportunity_value_and_close_date_are_saved()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var id = await NewLead(sales, "Value Dental");
        var close = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        var r = await Json(await sales.PutAsJsonAsync($"/api/marketing/leads/{id}/opportunity", new { monthlyValue = 199.5m, expectedClose = close }));
        Assert.Equal(19950, r.GetProperty("pipeline").GetProperty("opportunityValueCents").GetInt64());
        Assert.Equal(close.ToString("yyyy-MM-dd"), r.GetProperty("pipeline").GetProperty("expectedCloseDate").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PutAsJsonAsync($"/api/marketing/leads/{id}/opportunity", new { monthlyValue = -5m })).StatusCode);

        // Past its close date it shows on the daily list.
        await factory.WithDb(async db =>
        {
            var l = await db.Set<Lead>().FirstAsync(x => x.Id == id);
            l.ExpectedCloseDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-3));
            return await db.SaveChangesAsync();
        });
        var all = await Json(await sales.GetAsync("/api/marketing/today?owner=all"));
        Assert.Contains(all.GetProperty("items").EnumerateArray(), i => i.GetProperty("leadId").GetGuid() == id && i.GetProperty("kind").GetString() == "close-date");
    }

    [Fact]
    public async Task Leads_follow_the_practice_account_from_trial_to_expired_to_won()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        var name = "Sync Physio " + Guid.NewGuid().ToString("N")[..6];
        var id = (await Json(await sales.PostAsJsonAsync("/api/marketing/leads", new { practiceName = name, status = "interested" }))).GetProperty("id").GetGuid();
        var now = DateTime.UtcNow;
        var account = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = name, Status = BillingStatuses.Trial, PlanCode = "starter",
            TrialStartedUtc = now.AddDays(-1), CreatedUtc = now, UpdatedUtc = now,
        };
        await factory.WithDb(async db => { db.BillingAccounts.Add(account); return await db.SaveChangesAsync(); });

        async Task<string?> Sync()
        {
            Assert.Equal(HttpStatusCode.OK, (await sales.PostAsync("/api/marketing/leads/sync-trials", null)).StatusCode);
            return await factory.WithDb(db => db.Set<Lead>().AsNoTracking().Where(l => l.Id == id).Select(l => l.Status).FirstAsync());
        }

        Assert.Equal(LeadStatuses.Trial, await Sync());
        Assert.Equal(account.Id, await factory.WithDb(db => db.Set<Lead>().AsNoTracking().Where(l => l.Id == id).Select(l => l.LinkedAccountId).FirstAsync()));

        // The trial runs out unpaid.
        await factory.WithDb(async db =>
        {
            var a = await db.BillingAccounts.FirstAsync(x => x.Id == account.Id);
            a.TrialStartedUtc = now.AddDays(-200);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(LeadStatuses.TrialExpired, await Sync());
        var today = await Json(await sales.GetAsync("/api/marketing/today?owner=all"));
        Assert.Contains(today.GetProperty("items").EnumerateArray(), i => i.GetProperty("leadId").GetGuid() == id && i.GetProperty("kind").GetString() == "trial-expired");

        // Then they pay.
        await factory.WithDb(async db =>
        {
            var a = await db.BillingAccounts.FirstAsync(x => x.Id == account.Id);
            a.Status = BillingStatuses.Active;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(LeadStatuses.Won, await Sync());
        var codes = await factory.WithDb(db => db.Set<LeadEvent>().AsNoTracking()
            .Where(e => e.LeadId == id && e.Kind == LeadEventKinds.Status).OrderBy(e => e.OccurredUtc).Select(e => e.Code).ToListAsync());
        Assert.Equal([LeadStatuses.Trial, LeadStatuses.TrialExpired, LeadStatuses.Won], codes.Where(c => c != LeadStatuses.Interested).ToList());
    }
}
