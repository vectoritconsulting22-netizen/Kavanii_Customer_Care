using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Insights;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 5 Insights: Ask (tool loop with a fake model), health, forecast and follow-ups. No real AI calls.</summary>
public sealed class InsightsTests
{
    private static async Task<BillingAccount> Seed(AiHost host, Action<BillingAccount> change)
    {
        var now = DateTime.UtcNow;
        var a = new BillingAccount
        {
            PracticeId = Guid.NewGuid(), PracticeName = "Practice " + Guid.NewGuid().ToString("N")[..6],
            Status = BillingStatuses.Trial, PlanCode = "KAV102", Places = 5, TrialEndsUtc = now.AddDays(10),
            CreatedUtc = now.AddDays(-60), UpdatedUtc = now,
        };
        change(a);
        await host.WithDb(async db => { db.BillingAccounts.Add(a); return await db.SaveChangesAsync(); });
        return a;
    }

    private static FakeAiProvider Australian() => new(AiOptions.Bedrock, australianHosted: true);

    // ---------- Ask Kavanii Back Office ----------

    [Fact]
    public async Task Ask_runs_the_tool_loop_and_cites_the_figures_used()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        await Seed(host, a => { a.Status = BillingStatuses.Active; a.PlanCode = "KAV101"; a.OrgNumber = 100; });
        model.Script.Enqueue(_ => model.CallTool("get_revenue_summary", new { }));
        model.Script.Enqueue(r =>
        {
            // The tool result went back to the model, redacted, as one tool_result per call.
            var results = r.Messages[^1].ToolResults!;
            Assert.Contains("$40.00", Assert.Single(results).Content);
            Assert.Equal("native-blocks", r.Messages[^2].Native); // the assistant turn is echoed back unchanged
            return model.Text("MRR is $40.00 [get_revenue_summary].");
        });

        var admin = await host.SignedIn(StaffRole.Admin);
        var response = await admin.PostAsJsonAsync("/api/insights/ask", new { question = "What's our MRR?" });
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(body.GetProperty("connected").GetBoolean());
        Assert.True(body.GetProperty("ok").GetBoolean());
        Assert.Contains("[get_revenue_summary]", body.GetProperty("answer").GetString());
        var tool = Assert.Single(body.GetProperty("toolsUsed").EnumerateArray());
        Assert.Equal("get_revenue_summary", tool.GetProperty("name").GetString());
        Assert.Contains(body.GetProperty("figures").EnumerateArray(),
            f => f.GetProperty("label").GetString() == "MRR (ex GST)" && f.GetProperty("value").GetString() == "$40.00");
        // Customer data: sent only to the Australian-hosted provider, with tools and medium effort.
        var first = model.Requests.First();
        Assert.Contains(first.Tools!, t => t.Name == "get_revenue_summary");
        Assert.Equal("medium", first.Effort);
        // Usage logged (one row per model call), no text.
        var rows = await host.WithDb(db => db.Set<AiUsage>().AsNoTracking().Where(u => u.Purpose == AiPurposes.InsightsAsk).ToListAsync());
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public async Task Support_gets_no_money_figures_even_if_the_model_asks_for_them()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        await Seed(host, a => { a.Status = BillingStatuses.Active; a.PlanCode = "KAV107"; a.OrgNumber = 101; });
        model.Script.Enqueue(_ => model.CallTool("get_revenue_summary", new { }));
        model.Script.Enqueue(_ => model.CallTool("get_customer", new { orgNumber = "ORG-000101", name = (string?)null }));
        model.Script.Enqueue(r =>
        {
            var result = Assert.Single(r.Messages[^1].ToolResults!);
            Assert.DoesNotContain("mrr\":\"$", result.Content); // get_customer leaves MRR out
            return model.Text("I can't share revenue figures.");
        });

        var support = await host.SignedIn(StaffRole.Support);
        var body = await (await support.PostAsJsonAsync("/api/insights/ask", new { question = "What's our MRR?" }))
            .Content.ReadFromJsonAsync<JsonElement>();

        Assert.True(body.GetProperty("ok").GetBoolean());
        // Money tools weren't even offered.
        Assert.DoesNotContain(model.Requests.First().Tools!, t => InsightsToolbox.MoneyTools.Contains(t.Name));
        // The call the model made anyway was refused by the loop (it wasn't offered), so no figure went back.
        var calls = body.GetProperty("toolsUsed").EnumerateArray().ToList();
        Assert.False(calls[0].GetProperty("ok").GetBoolean());
        var refusal = model.Requests.ElementAt(1).Messages[^1].ToolResults!.Single();
        Assert.True(refusal.IsError);
        Assert.DoesNotContain("$", refusal.Content);
        // And the toolbox itself refuses money tools for this role, whoever calls them.
        var direct = await host.WithDb(db => new InsightsToolbox(db, DateTime.UtcNow, seesMoney: false).ExecuteAsync(
            new AiToolCall("x", "list_failed_payments", JsonSerializer.SerializeToElement(new { })), CancellationToken.None));
        Assert.True(direct.IsError);
        Assert.Equal(InsightsToolbox.NotForRole, direct.Content);
        // No money among the figures.
        Assert.DoesNotContain(body.GetProperty("figures").EnumerateArray(), f => f.GetProperty("value").GetString()!.Contains('$'));
        Assert.DoesNotContain(body.GetProperty("figures").EnumerateArray(), f => f.GetProperty("label").GetString()!.Contains("MRR"));
    }

    [Fact]
    public async Task Technical_staff_cant_use_Insights()
    {
        using var host = new AiHost(null, Australian());
        var technical = await host.SignedIn(StaffRole.Technical);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await technical.PostAsJsonAsync("/api/insights/ask", new { question = "MRR?" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/insights/health")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await technical.GetAsync("/api/insights/forecast")).StatusCode);
    }

    [Fact]
    public async Task Ask_without_Australian_hosted_AI_says_so_and_sends_nothing()
    {
        var us = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        using var host = new AiHost(null, us);
        var admin = await host.SignedIn(StaffRole.Admin);
        var body = await (await admin.PostAsJsonAsync("/api/insights/ask", new { question = "What's our MRR?" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("connected").GetBoolean());
        Assert.Empty(us.Requests);
    }

    [Fact]
    public async Task The_tool_loop_stops_after_the_turn_limit_and_rejects_bad_input()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        for (var i = 0; i < 10; i++) model.Script.Enqueue(_ => model.CallTool("list_trials", new { lane = "sideways", limit = 5 }));
        var admin = await host.SignedIn(StaffRole.Admin);
        var body = await (await admin.PostAsJsonAsync("/api/insights/ask", new { question = "Trials?" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Equal(6, model.Requests.Count); // MaxTurns
        var result = model.Requests.ElementAt(1).Messages[^1].ToolResults!.Single();
        Assert.True(result.IsError);
        Assert.Contains("lane must be one of", result.Content);
    }

    // ---------- Customer health ----------

    [Fact]
    public void Health_score_lists_its_reasons()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var healthy = HealthRules.Score(new HealthSignals(BillingStatuses.Active, false, now.AddDays(20), 1, 0, 4.8, 3, null,
            now.AddDays(-1), null, null), now);
        Assert.Equal(100, healthy.Score);
        Assert.Equal(HealthBands.Healthy, healthy.Band);
        Assert.Equal("No warning signs", Assert.Single(healthy.Reasons).Label);

        var risky = HealthRules.Score(new HealthSignals(BillingStatuses.PastDue, true, now.AddDays(10), 7, 2, 2.0, 2, null,
            now.AddDays(-20), null, now.AddDays(30)), now);
        // 100 - 40 cancel - 30 past due - 15 tickets - 16 severe - 15 CSAT - 25 quiet - 10 legacy = clamped to 0
        Assert.Equal(0, risky.Score);
        Assert.Equal(HealthBands.AtRisk, risky.Band);
        var labels = risky.Reasons.Select(r => r.Label).ToList();
        Assert.Contains(labels, l => l.StartsWith("Cancellation scheduled"));
        Assert.Contains("A payment failed (past due)", labels);
        Assert.Contains("7 support tickets in 90 days", labels);
        Assert.Contains("2 high-severity (S1 or S2) tickets in 90 days", labels);
        Assert.Contains(labels, l => l.StartsWith("Satisfaction averages 2.0"));
        Assert.Contains("Hasn't used Kavanii for 20 days", labels);
        Assert.Contains(labels, l => l.StartsWith("Legacy price ends"));
        Assert.NotEmpty(risky.Actions);

        var trial = HealthRules.Score(new HealthSignals(BillingStatuses.Trial, false, null, 0, 0, null, 0, 20,
            now.AddDays(-9), now.AddDays(3), null), now);
        // 100 - 20 onboarding - 10 trial ending - 10 quiet a week = 60
        Assert.Equal(60, trial.Score);
        Assert.Equal(HealthBands.Watch, trial.Band);
        Assert.Contains(trial.Reasons, r => r.Label == "Onboarding only 20% done" && r.Points == -20);
        Assert.Contains(trial.Reasons, r => r.Label == "Trial ends in 3 days" && r.Points == -10);
    }

    [Fact]
    public async Task Health_list_and_nightly_job_use_tickets_and_billing_signals()
    {
        using var host = new AiHost(null);
        var bad = await Seed(host, a => { a.Status = BillingStatuses.PastDue; a.CancelAtPeriodEnd = true; a.CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(5); });
        var good = await Seed(host, a => a.Status = BillingStatuses.Active);
        await Seed(host, a => a.Status = BillingStatuses.Cancelled); // not active: no score
        await host.WithDb(async db =>
        {
            for (var i = 0; i < 3; i++)
                db.SupportTickets.Add(new SupportTicket
                {
                    Number = 50000 + i, Subject = "Down", Severity = TicketSeverities.S1, PracticeId = bad.PracticeId,
                    CreatedUtc = DateTime.UtcNow.AddDays(-2), UpdatedUtc = DateTime.UtcNow,
                });
            return await db.SaveChangesAsync();
        });

        var support = await host.SignedIn(StaffRole.Support);
        var list = await support.GetFromJsonAsync<JsonElement>("/api/insights/health");
        var customers = list.GetProperty("customers").EnumerateArray().ToList();
        Assert.Equal(2, customers.Count);
        Assert.Equal(bad.Id, customers[0].GetProperty("accountId").GetGuid()); // worst first
        Assert.Equal("at-risk", customers[0].GetProperty("band").GetString());
        Assert.Contains(customers[0].GetProperty("reasons").EnumerateArray(),
            r => r.GetProperty("label").GetString() == "3 high-severity (S1 or S2) tickets in 90 days");
        Assert.Equal(100, customers.Single(c => c.GetProperty("accountId").GetGuid() == good.Id).GetProperty("score").GetInt32());

        Assert.Equal(2, await InsightsJobs.RunNightlyAsync(host.App.Services, CancellationToken.None));
        var snapshots = await host.WithDb(db => db.Set<CustomerHealthSnapshot>().AsNoTracking().ToListAsync());
        Assert.Equal(2, snapshots.Count);
        Assert.Contains("high-severity", snapshots.Single(s => s.AccountId == bad.Id).Reasons);
        Assert.Equal(2, await InsightsJobs.RunNightlyAsync(host.App.Services, CancellationToken.None)); // runs again safely

        // The AI explanation is customer-sensitive: without Australian-hosted AI it says so.
        var explain = await (await support.PostAsync($"/api/insights/health/{bad.Id}/explain", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(explain.GetProperty("connected").GetBoolean());
    }

    // ---------- Forecast ----------

    [Fact]
    public void Forecast_arithmetic_is_transparent()
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var months = ForecastModel.Project(new ForecastInputs(
            CurrentMrrCents: 100_000, MonthlyChurnPercent: 2, TrialConversionPercent: 50, NewTrialsPerMonth: 4,
            AverageNewMrrCents: 10_000, PriceChangePercent: 10, PriceChangeMonth: 3,
            ScheduledCancellations: [new ForecastEvent(1, 5_000)],
            LegacyPriceEndings: [new ForecastEvent(2, 1_000)],
            TrialsEnding: [new ForecastEvent(1, 8_500), new ForecastEvent(1, 4_000)]), now);

        // Month 1: 100000 - 2000 churn - 5000 cancelled + 50% x 12500 trials = 99250.
        Assert.Equal(new ForecastMonth(1, "Jan 2027", 100_000, 2_000, 5_000, 0, 6_250, 0, 0, 99_250), months[0]);
        // Month 2: 99250 - 1985 + 1000 legacy + 50% x 4 x 10000 new trials = 118265.
        Assert.Equal(new ForecastMonth(2, "Feb 2027", 99_250, 1_985, 0, 1_000, 0, 20_000, 0, 118_265), months[1]);
        // Month 3: churn 2365.3; price change 10% x (118265 - 2365.3) = 11589.97; + 20000 new = 147489.67.
        Assert.Equal(2_365, months[2].ChurnCents);
        Assert.Equal(11_590, months[2].PriceChangeCents);
        Assert.Equal(147_490, months[2].EndMrrCents);
        Assert.Equal(12, months.Count);
        Assert.Equal(1, ForecastModel.MonthOf(now.AddDays(-3), now));
        Assert.Equal(2, ForecastModel.MonthOf(now.AddMonths(1).AddDays(1), now));
        Assert.Equal(13, ForecastModel.MonthOf(now.AddMonths(13), now));
    }

    [Fact]
    public async Task Forecast_is_for_money_roles_and_its_assumptions_are_editable()
    {
        using var host = new AiHost(null);
        await Seed(host, a => { a.Status = BillingStatuses.Active; a.PlanCode = "KAV101"; });
        var support = await host.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/insights/forecast")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsJsonAsync("/api/insights/forecast/assumptions", new { })).StatusCode);

        var billing = await host.SignedIn(StaffRole.Billing);
        var forecast = await billing.GetFromJsonAsync<JsonElement>("/api/insights/forecast");
        Assert.Equal(4000, forecast.GetProperty("currentMrrCents").GetInt64());
        Assert.Equal(12, forecast.GetProperty("months").GetArrayLength());
        Assert.Equal(3, forecast.GetProperty("summary").GetArrayLength());

        var bad = await billing.PutAsJsonAsync("/api/insights/forecast/assumptions", new { monthlyChurnPercent = 150 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var saved = await (await billing.PutAsJsonAsync("/api/insights/forecast/assumptions",
            new { monthlyChurnPercent = 0, trialConversionPercent = 0, newTrialsPerMonth = 0 })).Content.ReadFromJsonAsync<JsonElement>();
        var churn = saved.GetProperty("assumptions").EnumerateArray().Single(a => a.GetProperty("key").GetString() == "monthlyChurnPercent");
        Assert.Equal("edited", churn.GetProperty("source").GetString());
        // No churn, no conversions: MRR stays flat for 12 months.
        Assert.Equal(4000, saved.GetProperty("summary")[2].GetProperty("mrrCents").GetInt64());
        Assert.Equal("Test Billing", saved.GetProperty("updatedBy").GetString());
    }

    // ---------- Follow-ups ----------

    [Fact]
    public async Task Follow_up_drafts_are_saved_for_a_person_and_never_sent()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        var trial = await Seed(host, a => { a.TrialEndsUtc = DateTime.UtcNow.AddDays(3); a.OnboardingPercent = 10; });
        await host.WithDb(async db =>
        {
            db.Set<Kavanii.BackOffice.Api.Customers.CustomerContact>().Add(new Kavanii.BackOffice.Api.Customers.CustomerContact
            {
                AccountId = trial.Id, Name = "Priya Shah", Email = "priya@example.com", IsPrimary = true,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        model.Script.Enqueue(r =>
        {
            Assert.DoesNotContain("priya@example.com", r.Messages[0].Text); // the email address is never given to the model
            return model.Text("""{"subject":"Your Kavanii trial","body":"Hi Priya, how is the trial going?"}""");
        });

        var sales = await host.SignedIn(StaffRole.Sales);
        var list = await sales.GetFromJsonAsync<JsonElement>("/api/insights/follow-ups");
        var suggestion = list.GetProperty("suggestions").EnumerateArray().Single(s => s.GetProperty("accountId").GetGuid() == trial.Id);
        Assert.Equal("trial", suggestion.GetProperty("kind").GetString());

        var draft = await (await sales.PostAsJsonAsync("/api/insights/follow-ups/drafts", new { kind = "trial", accountId = trial.Id }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ai", draft.GetProperty("source").GetString());
        Assert.Equal("draft", draft.GetProperty("status").GetString());
        Assert.Equal("Priya Shah", draft.GetProperty("contactName").GetString());
        var id = draft.GetProperty("id").GetGuid();

        var edited = await (await sales.PutAsJsonAsync($"/api/insights/follow-ups/drafts/{id}",
            new { body = "Hi Priya, edited by me.", status = "done" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("done", edited.GetProperty("status").GetString());

        // Nothing went out: no email, nothing queued, and there's no send action.
        Assert.Empty(host.Get<LoggingEmailSender>().Sent);
        Assert.Equal(0, await host.WithDb(db => db.SupportOutbox.CountAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await sales.PostAsync($"/api/insights/follow-ups/drafts/{id}/send", null)).StatusCode);

        // Without AI a template draft is made instead. Support can't use follow-ups.
        using var plain = new AiHost(null);
        var acct = await Seed(plain, a => a.TrialEndsUtc = DateTime.UtcNow.AddDays(2));
        var sales2 = await plain.SignedIn(StaffRole.Sales);
        var template = await (await sales2.PostAsJsonAsync("/api/insights/follow-ups/drafts", new { kind = "trial", accountId = acct.Id }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("template", template.GetProperty("source").GetString());
        var support = await plain.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/insights/follow-ups")).StatusCode);
    }
}
