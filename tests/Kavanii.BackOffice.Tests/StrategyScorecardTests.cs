using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Strategy tracking in Growth (approved 13 Dec 2026, D1 to D6): scorecard, ledger, gates, NPS, partners, migrations.</summary>
public sealed class StrategyScorecardTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    // ---------- Rules ----------

    [Theory]
    [InlineData("up", 60, 60, "met")]
    [InlineData("up", 50, 60, "close")]
    [InlineData("up", 40, 60, "off")]
    [InlineData("down", 300, 300, "met")]
    [InlineData("down", 350, 300, "close")]
    [InlineData("down", 400, 300, "off")]
    public void Status_is_judged_in_the_kpis_direction(string direction, double actual, double target, string expected) =>
        Assert.Equal(expected, ScorecardRules.Status(direction, (decimal)actual, (decimal)target));

    [Fact]
    public void Missing_numbers_are_no_data_and_payback_needs_revenue()
    {
        Assert.Equal("no-data", ScorecardRules.Status("up", null, 10));
        Assert.Equal("no-data", ScorecardRules.Status("up", 10, null));
        Assert.Null(ScorecardRules.Percent(3, 0));
        Assert.Equal(25m, ScorecardRules.Percent(1, 4));
        Assert.Equal(4m, ScorecardRules.Payback(400, 100));
        Assert.Null(ScorecardRules.Payback(400, 0));
        Assert.Null(ScorecardRules.Payback(null, 100));
    }

    [Fact]
    public void Activation_counts_only_within_seven_days()
    {
        var start = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(ScorecardRules.ActivatedInTime(start, start.AddDays(7), 7));
        Assert.False(ScorecardRules.ActivatedInTime(start, start.AddDays(8), 7));
        Assert.False(ScorecardRules.ActivatedInTime(start, null, 7));
    }

    [Fact]
    public void A_gate_is_missed_after_its_date_unless_met_or_decided()
    {
        var gate = new StrategyGate { Kpi = ScorecardKpis.Activation, Threshold = 60, CheckDate = new DateOnly(2027, 3, 31) };
        Assert.Equal("watch", ScorecardRules.GateStatus(gate, 40, new DateOnly(2027, 3, 1)));
        Assert.Equal("met", ScorecardRules.GateStatus(gate, 65, new DateOnly(2027, 4, 2)));
        Assert.Equal("missed", ScorecardRules.GateStatus(gate, 40, new DateOnly(2027, 4, 2)));
        gate.Decision = "go";
        Assert.Equal("passed", ScorecardRules.GateStatus(gate, 40, new DateOnly(2027, 4, 2)));
        gate.Decision = "hold";
        Assert.Equal("held", ScorecardRules.GateStatus(gate, 65, new DateOnly(2027, 3, 1)));

        var cac = new StrategyGate { Kpi = ScorecardKpis.Cac, Threshold = 1500, CheckDate = new DateOnly(2027, 6, 30) };
        Assert.Equal("met", ScorecardRules.GateStatus(cac, 1200, new DateOnly(2027, 7, 1)));
        Assert.Equal("missed", ScorecardRules.GateStatus(cac, 1800, new DateOnly(2027, 7, 1)));
    }

    // ---------- Scorecard ----------

    [Fact]
    public async Task Sales_sees_the_scorecard_but_only_Marketing_changes_targets()
    {
        using var f = new BackOfficeFactory();
        var sales = await f.SignedInClient(StaffRole.Sales);
        var marketing = await f.SignedInClient(StaffRole.Marketing);

        var card = await Json(await sales.GetAsync("/api/marketing/scorecard"));
        Assert.Equal(GrowthTargetRules.DefaultCustomers, card.GetProperty("targetCustomers").GetInt32());
        Assert.False(card.GetProperty("targets").GetProperty("saved").GetBoolean());
        var keys = card.GetProperty("kpis").EnumerateArray().Select(k => k.GetProperty("key").GetString()).ToList();
        Assert.Contains(ScorecardKpis.Activation, keys);
        Assert.Contains(ScorecardKpis.Cac, keys);
        Assert.False(card.GetProperty("hold").GetProperty("holding").GetBoolean());

        var summary = await Json(await sales.GetAsync("/api/marketing/scorecard/summary"));
        Assert.Equal(GrowthTargetRules.DefaultCustomers, summary.GetProperty("targetCustomers").GetInt32());

        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.PutAsJsonAsync("/api/marketing/scorecard/targets", new { activationPercent = 50 })).StatusCode);
        var saved = await Json(await marketing.PutAsJsonAsync("/api/marketing/scorecard/targets", new { activationPercent = 50 }));
        Assert.Equal(50m, saved.GetProperty("activationPercent").GetDecimal());
        Assert.True(saved.GetProperty("saved").GetBoolean());
    }

    [Fact]
    public async Task Costs_go_into_the_ledger_and_can_be_removed()
    {
        using var f = new BackOfficeFactory();
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var month = DateTime.UtcNow.ToString("yyyy-MM");
        var ledger = await Json(await marketing.GetAsync("/api/marketing/scorecard/costs"));
        var channel = ledger.GetProperty("channels")[0].GetProperty("key").GetString();

        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync("/api/marketing/scorecard/costs",
            new { month, channel, kind = MarketingCostKinds.Agency, amount = -5 })).StatusCode);
        var added = await Json(await marketing.PostAsJsonAsync("/api/marketing/scorecard/costs",
            new { month, channel, kind = MarketingCostKinds.Agency, amount = 1250.50, note = "December retainer" }));
        var id = added.GetProperty("id").GetGuid();

        ledger = await Json(await marketing.GetAsync("/api/marketing/scorecard/costs"));
        var row = Assert.Single(ledger.GetProperty("items").EnumerateArray());
        Assert.Equal(1250.50m, row.GetProperty("amount").GetDecimal());
        var thisMonth = ledger.GetProperty("months").EnumerateArray().Single(m => m.GetProperty("month").GetString() == month);
        Assert.Equal(1250.50m, thisMonth.GetProperty("ledger").GetDecimal());

        var sales = await f.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.DeleteAsync($"/api/marketing/scorecard/costs/{id}")).StatusCode);
        await Json(await marketing.DeleteAsync($"/api/marketing/scorecard/costs/{id}"));
        ledger = await Json(await marketing.GetAsync("/api/marketing/scorecard/costs"));
        Assert.Empty(ledger.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task The_channel_plan_must_add_up_to_100()
    {
        using var f = new BackOfficeFactory();
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var bad = await marketing.PutAsJsonAsync("/api/marketing/scorecard/channels", new
        {
            channels = new[] { new { label = "Search", sharePercent = 60m, monthlyBudgetDollars = (decimal?)null } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        await Json(await marketing.PutAsJsonAsync("/api/marketing/scorecard/channels", new
        {
            channels = new[]
            {
                new { label = "Search", sharePercent = 60m, monthlyBudgetDollars = (decimal?)3000 },
                new { label = "Partners", sharePercent = 40m, monthlyBudgetDollars = (decimal?)null },
            },
        }));
        var card = await Json(await marketing.GetAsync("/api/marketing/scorecard"));
        Assert.True(card.GetProperty("channelPlanSaved").GetBoolean());
        Assert.Equal(["Search", "Partners"], card.GetProperty("channels").EnumerateArray().Select(c => c.GetProperty("label").GetString()));
    }

    [Fact]
    public async Task Seeding_loads_the_roadmap_once_and_a_held_gate_holds_spend()
    {
        using var f = new BackOfficeFactory();
        var marketing = await f.SignedInClient(StaffRole.Marketing);

        var seeded = await Json(await marketing.PostAsync("/api/marketing/scorecard/seed", null));
        Assert.True(seeded.GetProperty("items").GetInt32() > 0);
        Assert.True(seeded.GetProperty("gates").GetInt32() > 0);
        var again = await Json(await marketing.PostAsync("/api/marketing/scorecard/seed", null));
        Assert.Equal(0, again.GetProperty("items").GetInt32());
        Assert.Equal(0, again.GetProperty("gates").GetInt32());

        var card = await Json(await marketing.GetAsync("/api/marketing/scorecard"));
        var item = card.GetProperty("roadmap")[0];
        var updated = await Json(await marketing.PutAsJsonAsync($"/api/marketing/scorecard/roadmap/{item.GetProperty("id").GetGuid()}",
            new { status = "done", owner = "Marketing lead" }));
        Assert.Equal("done", updated.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await marketing.PostAsJsonAsync("/api/marketing/scorecard/roadmap", new { phase = 9, title = "Nope" })).StatusCode);

        var gate = card.GetProperty("gates")[0];
        await Json(await marketing.PutAsJsonAsync($"/api/marketing/scorecard/gates/{gate.GetProperty("id").GetGuid()}",
            new { decision = "hold", note = "Activation too low" }));
        card = await Json(await marketing.GetAsync("/api/marketing/scorecard"));
        var hold = card.GetProperty("hold");
        Assert.True(hold.GetProperty("holding").GetBoolean());
        Assert.Contains(gate.GetProperty("name").GetString(), hold.GetProperty("gates").EnumerateArray().Select(g => g.GetString()));
        var held = card.GetProperty("gates").EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == gate.GetProperty("id").GetGuid());
        Assert.Equal("held", held.GetProperty("status").GetString());

        // The strategy planner stops suggesting extra budget while a check holds spend.
        var strategy = await Json(await marketing.GetAsync("/api/marketing/strategy"));
        Assert.Contains(strategy.GetProperty("suggestions").EnumerateArray(), s => s.GetProperty("key").GetString() == "hold");

        await Json(await marketing.PutAsJsonAsync($"/api/marketing/scorecard/gates/{gate.GetProperty("id").GetGuid()}",
            new { clearDecision = true }));
        card = await Json(await marketing.GetAsync("/api/marketing/scorecard"));
        var cleared = card.GetProperty("gates").EnumerateArray().Single(g => g.GetProperty("id").GetGuid() == gate.GetProperty("id").GetGuid());
        Assert.NotEqual("held", cleared.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("decision").ValueKind);
    }

    // ---------- Satisfaction ----------

    [Fact]
    public async Task Kavanii_sends_ratings_once_and_they_make_the_nps()
    {
        using var f = new BackOfficeFactory();
        var account = await f.SeedAccount(a => a.Status = BillingStatuses.Active);
        var kavanii = await f.BillingServiceClient();
        var url = $"/api/v1/practices/{account.PracticeId}/satisfaction";

        Assert.Equal(HttpStatusCode.BadRequest, (await kavanii.PostAsJsonAsync(url, new { score = 11 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await kavanii.PostAsJsonAsync($"/api/v1/practices/{Guid.NewGuid()}/satisfaction", new { score = 9 })).StatusCode);

        var first = await Json(await kavanii.PostAsJsonAsync(url, new { score = 10, ratingId = "r-1", comment = "Love it", role = "owner" }));
        Assert.Equal("promoter", first.GetProperty("band").GetString());
        var dup = await Json(await kavanii.PostAsJsonAsync(url, new { score = 10, ratingId = "r-1" }));
        Assert.True(dup.GetProperty("duplicate").GetBoolean());
        var other = await f.SeedAccount(a => a.Status = BillingStatuses.Active);
        var otherUrl = $"/api/v1/practices/{other.PracticeId}/satisfaction";
        await Json(await kavanii.PostAsJsonAsync(otherUrl, new { score = 9, ratingId = "r-2", ratedUtc = DateTime.UtcNow.AddDays(-2) }));
        await Json(await kavanii.PostAsJsonAsync(otherUrl, new { score = 3, ratingId = "r-3", ratedUtc = DateTime.UtcNow.AddDays(-1) }));

        // Each practice counts once, with its latest rating: one promoter, one detractor.
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var view = await Json(await marketing.GetAsync("/api/marketing/satisfaction?days=90"));
        var nps = view.GetProperty("nps");
        Assert.Equal(2, nps.GetProperty("responses").GetInt32());
        Assert.Equal(1, nps.GetProperty("promoters").GetInt32());
        Assert.Equal(1, nps.GetProperty("detractors").GetInt32());
        Assert.Equal(0m, nps.GetProperty("score").GetDecimal());

        // A staff session can't post ratings, and a read-only service client can't either.
        Assert.False((await marketing.PostAsJsonAsync(url, new { score = 9 })).IsSuccessStatusCode);
        var readOnly = await f.ReadOnlyServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsJsonAsync(url, new { score = 9 })).StatusCode);
    }

    // ---------- Partners ----------

    [Fact]
    public async Task Partners_get_a_unique_tracking_code_and_only_Marketing_edits_them()
    {
        using var f = new BackOfficeFactory();
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var sales = await f.SignedInClient(StaffRole.Sales);

        var created = await Json(await marketing.PostAsJsonAsync("/api/marketing/partners",
            new { name = "Physio Business Network", kind = "association", status = "active", payoutPerCustomer = 100 }));
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync("/api/marketing/partners",
            new { name = "Copycat", code = "physio-business-network" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await marketing.PostAsJsonAsync("/api/marketing/partners", new { name = "Bad code", code = "Has Spaces" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await sales.PostAsJsonAsync("/api/marketing/partners", new { name = "Sales partner" })).StatusCode);

        var view = await Json(await sales.GetAsync("/api/marketing/partners"));
        Assert.False(view.GetProperty("canEdit").GetBoolean());
        var p = Assert.Single(view.GetProperty("partners").EnumerateArray());
        Assert.Equal("physio-business-network", p.GetProperty("code").GetString());
        Assert.Contains("utm_source=physio-business-network", p.GetProperty("trackedLinkExample").GetString());
        Assert.Equal(100m, p.GetProperty("payoutPerCustomer").GetDecimal());

        await Json(await marketing.PutAsJsonAsync($"/api/marketing/partners/{id}", new { status = "paused", payoutPerCustomer = 0 }));
        view = await Json(await marketing.GetAsync("/api/marketing/partners"));
        p = view.GetProperty("partners")[0];
        Assert.Equal("paused", p.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, p.GetProperty("payoutPerCustomer").ValueKind);
        Assert.True(view.GetProperty("canEdit").GetBoolean());

        await Json(await marketing.DeleteAsync($"/api/marketing/partners/{id}"));
        view = await Json(await marketing.GetAsync("/api/marketing/partners"));
        Assert.Empty(view.GetProperty("partners").EnumerateArray());
    }

    // ---------- Migrations ----------

    [Fact]
    public async Task Sales_runs_a_migration_to_live_and_only_Marketing_deletes_it()
    {
        using var f = new BackOfficeFactory();
        var sales = await f.SignedInClient(StaffRole.Sales);
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var view = await Json(await sales.GetAsync("/api/marketing/migrations"));
        var system = view.GetProperty("systems")[0].GetProperty("key").GetString();
        var checklist = view.GetProperty("checklist").EnumerateArray().Select(c => c.GetProperty("key").GetString()!).ToList();

        Assert.Equal(HttpStatusCode.BadRequest, (await sales.PostAsJsonAsync("/api/marketing/migrations", new { fromSystem = system })).StatusCode);
        var m = await Json(await sales.PostAsJsonAsync("/api/marketing/migrations",
            new { practiceName = "Bayside Physio", fromSystem = system, practitioners = 4 }));
        var id = m.GetProperty("id").GetGuid();
        Assert.Equal(MigrationStages.Requested, m.GetProperty("stage").GetString());
        Assert.Equal(0, m.GetProperty("percentDone").GetInt32());

        m = await Json(await sales.PutAsJsonAsync($"/api/marketing/migrations/{id}", new { done = checklist.Take(1).ToArray() }));
        Assert.True(m.GetProperty("percentDone").GetInt32() > 0);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await sales.PutAsJsonAsync($"/api/marketing/migrations/{id}", new { done = new[] { "made-up" } })).StatusCode);

        m = await Json(await sales.PutAsJsonAsync($"/api/marketing/migrations/{id}", new { stage = MigrationStages.Live }));
        Assert.Equal(JsonValueKind.String, m.GetProperty("liveUtc").ValueKind);
        Assert.Equal(0, m.GetProperty("daysToLive").GetInt32());

        Assert.Equal(HttpStatusCode.Forbidden, (await sales.DeleteAsync($"/api/marketing/migrations/{id}")).StatusCode);
        await Json(await marketing.DeleteAsync($"/api/marketing/migrations/{id}"));
        Assert.Equal(0, await f.WithDb(db => db.Set<PracticeMigration>().CountAsync()));
    }

    // ---------- Conversion feedback ----------

    [Fact]
    public async Task Conversions_are_simulated_until_a_platform_is_set_up()
    {
        using var f = new BackOfficeFactory();
        var marketing = await f.SignedInClient(StaffRole.Marketing);
        var view = await Json(await marketing.GetAsync("/api/marketing/conversions"));
        Assert.All(view.GetProperty("platforms").EnumerateArray(), p => Assert.False(p.GetProperty("ready").GetBoolean()));

        var run = await Json(await marketing.PostAsync("/api/marketing/conversions/run", null));
        Assert.Equal(0, run.GetProperty("sent").GetInt32());
        var sales = await f.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync("/api/marketing/conversions/run", null)).StatusCode);
    }
}
