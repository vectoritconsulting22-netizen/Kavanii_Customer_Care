using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 2: Google Ads changes, ad spend APIs, landing page A/B tests and the strategy planner.</summary>
public sealed class AdsStrategyAbTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    // ---------- Rules ----------

    [Fact]
    public void ZTest_matches_the_textbook_value()
    {
        var r = AbStats.ZTest(100, 1000, 140, 1000)!.Value;
        Assert.InRange(r.Z, 2.74, 2.76);
        Assert.InRange(r.P, 0.005, 0.007);
        Assert.InRange(AbStats.NormalCdf(1.96), 0.9749, 0.9751);
        Assert.Null(AbStats.ZTest(1, 0, 1, 10));
    }

    [Fact]
    public void Ab_winner_needs_the_minimum_sample_and_significance()
    {
        // A big difference on a tiny sample: no verdict.
        var small = AbStats.Evaluate([("a", 50, 10, 2), ("b", 50, 20, 10)]);
        Assert.Null(small.WinnerKey);
        Assert.False(small.EnoughData);

        var clear = AbStats.Evaluate([("a", 1000, 300, 100), ("b", 1000, 400, 140)]);
        Assert.Equal("b", clear.WinnerKey);
        Assert.True(clear.Variants.First(v => v.Key == "b").Significant);

        var same = AbStats.Evaluate([("a", 1000, 300, 100), ("b", 1000, 300, 104)]);
        Assert.Null(same.WinnerKey);
        Assert.Equal("No clear difference yet", same.Variants.First(v => v.Key == "b").Verdict);

        // With three challengers the threshold is split: p of about 0.03 isn't enough.
        var many = AbStats.Evaluate([("a", 1000, 0, 100), ("b", 1000, 0, 130), ("c", 1000, 0, 100), ("d", 1000, 0, 100)]);
        Assert.Null(many.WinnerKey);
    }

    [Fact]
    public void Budget_cap_allows_cuts_and_refuses_increases_over_the_cap()
    {
        Assert.Null(AdsRules.CapProblem(null, 100, -20));
        Assert.Contains("Set a monthly ad budget cap", AdsRules.CapProblem(null, 100, 10));
        Assert.Contains("over the $3,000 cap", AdsRules.CapProblem(3000, 90, 10));
        Assert.Null(AdsRules.CapProblem(3500, 90, 10));
    }

    [Fact]
    public void Budget_rules_follow_cost_per_lead()
    {
        AdsCampaignBudget B(string id) => new(id, "C" + id, "ENABLED", $"customers/1/campaignBudgets/{id}", 50, false);
        var list = AdsRules.Budgets([
            new("1", "Cheap", 300, 10, 0, "attribution", B("1")),   // $30 a lead
            new("2", "Average", 800, 10, 0, "attribution", B("2")), // $80, near the $96 average
            new("3", "Dear", 900, 5, 0, "attribution", B("3")),     // $180
            new("4", "Nothing", 400, 0, 0, "attribution", B("4")),
            new("5", "Tiny", 50, 0, 0, "attribution", B("5")),      // under the minimum spend
        ]);
        Assert.Equal(60m, list.Single(s => s.CampaignId == "1").NewDaily);
        Assert.Equal(40m, list.Single(s => s.CampaignId == "3").NewDaily);
        Assert.Equal(AdChangeKinds.Pause, list.Single(s => s.CampaignId == "4").Kind);
        Assert.DoesNotContain(list, s => s.CampaignId is "2" or "5");
    }

    [Fact]
    public void Strategy_suggests_moving_budget_and_fixing_attribution()
    {
        var cheap = Guid.NewGuid();
        var dear = Guid.NewGuid();
        var report = new AttributionReport(new DateOnly(2026, 9, 1), new DateOnly(2026, 11, 29), "first",
            new AttributionTotals(10, 100_000, 3000, 300, 300, 5, 50_000, 0),
            [
                new("paid", "Paid ads", null, 40, 10, 5, 50_000, 3000, 600, 100),
                new("organic", "Organic search", null, 30, 5, 0, 0, 0, null, null),
                new("unattributed", "Unattributed", null, 0, 0, 5, 50_000, 0, null, null),
            ],
            [
                new(cheap.ToString(), "Cheap campaign", cheap, 20, 5, 4, 40_000, 1000, 250, 380),
                new(dear.ToString(), "Dear campaign", dear, 20, 5, 1, 10_000, 2000, 2000, -40),
            ],
            []);
        var list = StrategyRules.Suggestions(report, 90, 6, 3);
        var shift = list.Single(s => s.Key.StartsWith("shift:"));
        Assert.Contains("from Dear campaign to Cheap campaign", shift.Title);
        Assert.Equal(Math.Round(2000m * 30.4m / 90 * 0.2m, 0), shift.MonthlyAmount);
        Assert.Contains(list, s => s.Key == "fix-attribution");
        Assert.Contains(list, s => s.Key == "target-gap" && s.MonthlyAmount == 1800);
    }

    [Fact]
    public void Microsoft_report_csv_is_read()
    {
        var rows = AdSpendApis.ParseMicrosoftCsv(
            "\"TimePeriod\",\"CampaignName\",\"Spend\",\"Impressions\",\"Clicks\",\"CurrencyCode\"\n" +
            "\"2026-11-01\",\"Brand AU\",\"12.50\",\"1,000\",\"20\",\"AUD\"\n" +
            "\"2026-11-02\",\"Brand AU\",\"7.25\",\"500\",\"9\",\"AUD\"\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal(12.50m, rows[0].Spend);
        Assert.Equal(1000, rows[0].Impressions);
        Assert.Throws<AdSpendApiException>(() => AdSpendApis.ParseMicrosoftCsv(
            "TimePeriod,CampaignName,Spend,Impressions,Clicks,CurrencyCode\n2026-11-01,X,1.00,1,1,USD\n"));
    }

    // ---------- Google Ads changes ----------

    private const string Customer = "1234567890";

    private static (HttpStatusCode, string) AdsAnswer(string url, string body)
    {
        if (url.Contains("campaignCriteria:mutate"))
            return (HttpStatusCode.OK, $$"""{"results":[{"resourceName":"customers/{{Customer}}/campaignCriteria/111~555"}]}""");
        if (url.Contains("campaignBudgets:mutate"))
            return (HttpStatusCode.OK, $$"""{"results":[{"resourceName":"customers/{{Customer}}/campaignBudgets/9"}]}""");
        if (url.Contains("campaigns:mutate"))
            return (HttpStatusCode.OK, $$"""{"results":[{"resourceName":"customers/{{Customer}}/campaigns/111"}]}""");
        if (!url.Contains("googleAds:search")) return (HttpStatusCode.NotFound, "{}");
        if (body.Contains("search_term_view"))
            return (HttpStatusCode.OK, """
                {"results":[
                  {"searchTermView":{"searchTerm":"free dental software"},"campaign":{"id":"111","name":"Search AU"},"metrics":{"costMicros":"30000000","clicks":"6","conversions":0}},
                  {"searchTermView":{"searchTerm":"free dental software"},"campaign":{"id":"111","name":"Search AU"},"metrics":{"costMicros":"15000000","clicks":"3","conversions":0}},
                  {"searchTermView":{"searchTerm":"kavanii login"},"campaign":{"id":"111","name":"Search AU"},"metrics":{"costMicros":"2000000","clicks":"1","conversions":0}}
                ]}
                """);
        if (body.Contains("campaign_budget"))
            return (HttpStatusCode.OK, $$$"""
                {"results":[{"campaign":{"id":"111","name":"Search AU","status":"ENABLED"},
                  "campaignBudget":{"resourceName":"customers/{{{Customer}}}/campaignBudgets/9","amountMicros":"50000000","explicitlyShared":false}}]}
                """);
        return (HttpStatusCode.OK, """
            {"results":[{"campaign":{"id":"111","name":"Search AU","status":"ENABLED"},
              "metrics":{"costMicros":"500000000","clicks":"100","impressions":"1000","conversions":10}}]}
            """);
    }

    private static Dictionary<string, string?> AdsSettings() => new()
    {
        ["GoogleAds:DeveloperToken"] = "dev-token", ["GoogleAds:CustomerId"] = "123-456-7890",
        ["GoogleAds:ClientId"] = "client", ["GoogleAds:ClientSecret"] = "secret", ["GoogleAds:RefreshToken"] = "refresh",
    };

    [Fact]
    public async Task Ads_changes_need_approval_respect_the_cap_mode_and_stop_and_are_audited()
    {
        var google = new FakeGoogle { Respond = AdsAnswer };
        var app = Host(AdsSettings(), google);
        var client = await SignIn(app, StaffRole.Marketing);
        await SetAutomation(app, a => { a.AdsMode = AutomationModes.Approval; a.StopAds = false; });
        await WithDb(app, async db =>
        {
            db.Set<AdChange>().RemoveRange(db.Set<AdChange>());
            return await db.SaveChangesAsync();
        });

        var refresh = await client.PostAsync("/api/marketing/ads/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal(0, (await Json(refresh)).GetProperty("autoApplied").GetInt32());
        // Nothing has been changed in Google Ads yet.
        Assert.DoesNotContain(google.Requests, r => r.Url.Contains(":mutate"));

        var view = await Json(await client.GetAsync("/api/marketing/ads/manager"));
        var changes = view.GetProperty("changes").EnumerateArray().ToList();
        var negative = changes.Single(c => c.GetProperty("kind").GetString() == AdChangeKinds.NegativeKeyword);
        Assert.Equal("free dental software", negative.GetProperty("target").GetString()); // summed over ad groups: $45, 9 clicks
        Assert.DoesNotContain(changes, c => c.GetProperty("target").GetString() == "kavanii login"); // under the thresholds

        // A second refresh doesn't propose the same thing again.
        Assert.Equal(0, (await Json(await client.PostAsync("/api/marketing/ads/refresh", null))).GetProperty("proposed").GetInt32());

        var id = negative.GetProperty("id").GetGuid();
        var approve = await client.PostAsync($"/api/marketing/ads/changes/{id}/approve", null);
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        var mutate = google.Requests.Single(r => r.Url.Contains("campaignCriteria:mutate"));
        Assert.Contains($"customers/{Customer}/campaignCriteria:mutate", mutate.Url);
        Assert.Contains("\"negative\":true", mutate.Body);
        Assert.Contains("\"text\":\"free dental software\"", mutate.Body);
        Assert.Contains("EXACT", mutate.Body);
        Assert.Equal("dev-token", mutate.Headers["developer-token"]);
        var again = await client.PostAsync($"/api/marketing/ads/changes/{id}/reject?reason=x", null);
        Assert.True(again.StatusCode == HttpStatusCode.BadRequest, again.StatusCode + await again.Content.ReadAsStringAsync());

        await WithDb(app, async db =>
        {
            var c = await db.Set<AdChange>().SingleAsync(x => x.Id == id);
            Assert.Equal(AdChangeStatuses.Applied, c.Status);
            Assert.Equal("none", c.Before);
            Assert.NotNull(c.DecidedBy);
            Assert.Contains(await db.AuditEvents.Where(e => e.Action == AdsManager.AuditAction).ToListAsync(),
                e => e.Target == $"ad change {id}" && e.Status == "success");
            return 0;
        });

        // A budget increase: refused without a cap, refused over it, applied within it.
        var budget = await Json(await client.PostAsJsonAsync("/api/marketing/ads/changes",
            new { kind = "budget", campaignId = "111", dailyBudget = 80 }));
        var budgetId = budget.GetProperty("id").GetGuid();
        var noCap = await client.PostAsync($"/api/marketing/ads/changes/{budgetId}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, noCap.StatusCode);
        Assert.Contains("cap", (await noCap.Content.ReadAsStringAsync()));
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/marketing/ads/settings", new { monthlyBudgetCap = 2000 })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/marketing/ads/changes/{budgetId}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/marketing/ads/settings", new { monthlyBudgetCap = 3000 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/marketing/ads/changes/{budgetId}/approve", null)).StatusCode);
        var budgetMutate = google.Requests.Single(r => r.Url.Contains("campaignBudgets:mutate"));
        Assert.Contains("\"amountMicros\":\"80000000\"", budgetMutate.Body);
        Assert.Contains("\"updateMask\":\"amountMicros\"", budgetMutate.Body);
        await WithDb(app, async db =>
        {
            var c = await db.Set<AdChange>().SingleAsync(x => x.Id == budgetId);
            Assert.Equal(("50.00", "80.00", 30m), (c.Before, c.After, c.DailyDelta!.Value));
            return 0;
        });

        // The ads stop blocks everything; advisory changes nothing.
        var pause = (await Json(await client.PostAsJsonAsync("/api/marketing/ads/changes", new { kind = "pause", campaignId = "111" })))
            .GetProperty("id").GetGuid();
        await SetAutomation(app, a => { a.StopAds = true; a.StopReason = "Checking the account"; });
        var stopped = await client.PostAsync($"/api/marketing/ads/changes/{pause}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, stopped.StatusCode);
        Assert.Contains("Checking the account", await stopped.Content.ReadAsStringAsync());
        await SetAutomation(app, a => { a.StopAds = false; a.AdsMode = AutomationModes.Advisory; });
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/marketing/ads/changes/{pause}/approve", null)).StatusCode);
        Assert.DoesNotContain(google.Requests, r => r.Url.Contains("campaigns:mutate"));
        await SetAutomation(app, a => a.AdsMode = AutomationModes.Approval);

        // Sales can't approve ad changes.
        var sales = await SignIn(app, StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync($"/api/marketing/ads/changes/{pause}/approve", null)).StatusCode);

        // The command centre lists the waiting change.
        await WithDb(app, async db =>
        {
            var candidates = await AdsManager.CandidatesAsync(db, DateTime.UtcNow, default);
            Assert.Contains(candidates, c => c.SourceKey == $"ad-change:{pause}" && c.RequiresApproval);
            return 0;
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/marketing/ads/changes/{pause}/reject", null)).StatusCode);
    }

    [Fact]
    public async Task Autopilot_adds_only_negatives_up_to_the_daily_limit()
    {
        var google = new FakeGoogle { Respond = AdsAnswer };
        var app = Host(AdsSettings(), google);
        var client = await SignIn(app, StaffRole.Marketing);
        await WithDb(app, async db =>
        {
            db.Set<AdChange>().RemoveRange(db.Set<AdChange>());
            return await db.SaveChangesAsync();
        });
        await SetAutomation(app, a => { a.AdsMode = AutomationModes.Autopilot; a.StopAds = false; });
        try
        {
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/marketing/ads/settings", new { autopilotNegativesPerDay = 1 })).StatusCode);
            var r = await Json(await client.PostAsync("/api/marketing/ads/refresh", null));
            Assert.Equal(1, r.GetProperty("autoApplied").GetInt32());
            Assert.Single(google.Requests, x => x.Url.Contains("campaignCriteria:mutate"));
            Assert.DoesNotContain(google.Requests, x => x.Url.Contains("campaignBudgets:mutate") || x.Url.Contains("campaigns:mutate"));
            await WithDb(app, async db =>
            {
                Assert.Equal(AdsManager.Autopilot, (await db.Set<AdChange>().SingleAsync(c => c.Status == AdChangeStatuses.Applied)).DecidedBy);
                return 0;
            });
        }
        finally
        {
            await SetAutomation(app, a => a.AdsMode = AutomationModes.Approval);
            await client.PutAsJsonAsync("/api/marketing/ads/settings", new { autopilotNegativesPerDay = 5 });
        }
    }

    [Fact]
    public async Task Meta_spend_syncs_into_ad_spend_and_replaces_imported_days()
    {
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        var google = new FakeGoogle
        {
            Respond = (url, _) => url.Contains("/insights")
                ? (HttpStatusCode.OK, $$"""
                    {"data":[
                      {"campaign_name":"Meta Leads","spend":"12.34","impressions":"1000","clicks":"20","date_start":"{{day:yyyy-MM-dd}}"},
                      {"campaign_name":"Meta Leads","spend":"0","impressions":"5","clicks":"0","date_start":"{{day.AddDays(-1):yyyy-MM-dd}}"}
                    ]}
                    """)
                : url.Contains("act_998877")
                    ? (HttpStatusCode.OK, """{"name":"Kavanii","currency":"AUD"}""")
                    : (HttpStatusCode.NotFound, "{}"),
        };
        var app = Host(new() { ["MetaAds:AccessToken"] = "meta-token", ["MetaAds:AdAccountId"] = "998877" }, google);
        var client = await SignIn(app, StaffRole.Marketing);
        await WithDb(app, async db =>
        {
            db.Set<AdSpendDay>().Add(new AdSpendDay
            {
                Platform = AdPlatforms.Meta, Date = day, AdCampaign = "Old import", Spend = 99, Source = "import", CreatedBy = "t",
                CreatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        var r = await client.PostAsync("/api/marketing/ads/spend/meta/sync?days=7", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(1, body.GetProperty("rows").GetInt32());
        Assert.Equal(1, body.GetProperty("replaced").GetInt32());
        Assert.Contains(google.Requests, x => x.Url.Contains("time_increment=1") && x.Headers["Authorization"] == "Bearer meta-token");
        await WithDb(app, async db =>
        {
            var rows = await db.Set<AdSpendDay>().Where(s => s.Platform == AdPlatforms.Meta).ToListAsync();
            var row = Assert.Single(rows);
            Assert.Equal(("api", 12.34m, "Meta Leads"), (row.Source, row.Spend, row.AdCampaign));
            return 0;
        });

        // Not connected: a clear message.
        var linkedIn = await client.PostAsync("/api/marketing/ads/spend/linkedin/sync", null);
        Assert.Equal(HttpStatusCode.BadGateway, linkedIn.StatusCode);
        Assert.Contains("isn't connected", await linkedIn.Content.ReadAsStringAsync());
    }

    // ---------- A/B tests ----------

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            lock (Requests) Requests.Add((request.Method, request.RequestUri!.AbsoluteUri, body));
            return request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"commit":{"html_url":"https://github.com/kavanii/site/commit/abc"}}""", Encoding.UTF8, "application/json"),
                };
        }
    }

    [Fact]
    public async Task Ab_test_publishes_variants_counts_visitors_once_and_deploys_the_winner()
    {
        var github = new FakeGitHub();
        var app = Host(new()
        {
            ["Website:GitHub:Token"] = "gh-token", ["Website:GitHub:Repository"] = "kavanii/site",
            ["Website:SiteUrl"] = "https://kavanii.test", ["Marketing:PublicBaseUrl"] = "https://bo.kavanii.test",
        }, new FakeGoogle(), github);
        var client = await SignIn(app, StaffRole.Marketing);
        await SetAutomation(app, a => a.StopPublishing = false);

        var created = await client.PostAsJsonAsync("/api/marketing/ab-tests", new
        {
            name = "Pricing headline", slug = "pricing-offer",
            variants = new[]
            {
                new { name = "Control", title = "Pricing", description = "Plans", body = "# Simple pricing" },
                new { name = "Savings", title = "Save hours", description = "Plans", body = "# Save 5 hours a week" },
            },
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await Json(created)).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/marketing/ab-tests/{id}/start", null)).StatusCode);
        var puts = github.Requests.Where(r => r.Method == HttpMethod.Put).ToList();
        Assert.Contains(puts, p => p.Url.EndsWith("contents/content/pages/pricing-offer.md"));
        Assert.Contains(puts, p => p.Url.EndsWith("contents/content/pages/pricing-offer-b.md"));
        var page = Encoding.UTF8.GetString(Convert.FromBase64String(
            JsonDocument.Parse(puts.First(p => p.Url.EndsWith("pricing-offer-b.md")).Body).RootElement.GetProperty("content").GetString()!));
        Assert.Contains($"https://bo.kavanii.test/api/public/ab/{id:N}/split.js", page);
        Assert.Contains("data-variant=\"b\"", page);

        var anon = app.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        anon.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var script = await anon.GetStringAsync($"/api/public/ab/{id}/split.js");
        Assert.Contains($"\"{id:N}\"", script);
        Assert.Contains("/pricing-offer-b", script);
        Assert.Contains("https://bo.kavanii.test/api/public/ab/events", script);

        // Events: one of each kind per visitor; junk is dropped quietly.
        async Task Send(object e) => Assert.Equal(HttpStatusCode.NoContent,
            (await anon.PostAsync(AbTests.EventsPath, new StringContent(JsonSerializer.Serialize(e), Encoding.UTF8, "application/json"))).StatusCode);
        await Send(new { testId = id.ToString("N"), variant = "b", kind = "view", visitor = "visitor-0001" });
        await Send(new { testId = id.ToString("N"), variant = "b", kind = "view", visitor = "visitor-0001" });
        await Send(new { testId = id.ToString("N"), variant = "b", kind = "conversion", visitor = "visitor-0001" });
        await Send(new { testId = id.ToString("N"), variant = "z", kind = "view", visitor = "visitor-0002" });
        await Send(new { testId = id.ToString("N"), variant = "a", kind = "view", visitor = "bad" });
        await WithDb(app, async db =>
        {
            Assert.Equal(2, await db.Set<AbEvent>().CountAsync(e => e.TestId == id));
            return 0;
        });

        // No winner yet: deploying is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/marketing/ab-tests/{id}/deploy", null)).StatusCode);

        // Enough visitors for a clear result.
        await WithDb(app, async db =>
        {
            void Add(string key, string kind, int n)
            {
                for (var i = 0; i < n; i++)
                    db.Set<AbEvent>().Add(new AbEvent { TestId = id, VariantKey = key, Kind = kind, Visitor = $"{key}{kind}{i:D6}x", OccurredUtc = DateTime.UtcNow });
            }
            Add("a", AbEventKinds.View, 1000);
            Add("a", AbEventKinds.Conversion, 100);
            Add("b", AbEventKinds.View, 1000);
            Add("b", AbEventKinds.Conversion, 150);
            return await db.SaveChangesAsync();
        });
        var detail = await Json(await client.GetAsync($"/api/marketing/ab-tests/{id}"));
        Assert.Equal("b", detail.GetProperty("result").GetProperty("winnerKey").GetString());
        await WithDb(app, async db =>
        {
            Assert.Contains(await AbTests.CandidatesAsync(db, DateTime.UtcNow, default), c => c.SourceKey == $"ab-winner:{id}:b");
            return 0;
        });

        // The publishing stop blocks the deploy; then a person deploys it.
        await SetAutomation(app, a => a.StopPublishing = true);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/marketing/ab-tests/{id}/deploy", null)).StatusCode);
        await SetAutomation(app, a => a.StopPublishing = false);
        var before = github.Requests.Count;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/marketing/ab-tests/{id}/deploy", null)).StatusCode);
        var deploy = github.Requests.Skip(before).Single(r => r.Method == HttpMethod.Put);
        Assert.EndsWith("contents/content/pages/pricing-offer.md", deploy.Url);
        var deployed = Encoding.UTF8.GetString(Convert.FromBase64String(JsonDocument.Parse(deploy.Body).RootElement.GetProperty("content").GetString()!));
        Assert.Contains("Save 5 hours a week", deployed);
        Assert.DoesNotContain("split.js", deployed);
        // Finished: the script now sends variant visitors to the page itself and records nothing.
        var finished = await anon.GetStringAsync($"/api/public/ab/{id}/split.js");
        Assert.Contains("location.replace(\"/pricing-offer\"", finished);
        Assert.DoesNotContain("fetch(", finished);
    }

    // ---------- Strategy ----------

    [Fact]
    public async Task Strategy_planner_and_calendar_answer()
    {
        var app = Host(new(), new FakeGoogle());
        var client = await SignIn(app, StaffRole.Marketing);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var programId = Guid.NewGuid();
        await WithDb(app, async db =>
        {
            db.Set<MarketingProgram>().Add(new MarketingProgram
            {
                Id = programId, Name = "Spring launch", StartDate = new DateOnly(today.Year, today.Month, 2),
                EndDate = new DateOnly(today.Year, today.Month, 20),
            });
            return await db.SaveChangesAsync();
        });
        var strategy = await client.GetAsync("/api/marketing/strategy");
        Assert.Equal(HttpStatusCode.OK, strategy.StatusCode);
        var s = await Json(strategy);
        Assert.Equal(JsonValueKind.Array, s.GetProperty("channels").ValueKind);
        Assert.Equal(JsonValueKind.Array, s.GetProperty("suggestions").ValueKind);

        var calendar = await Json(await client.GetAsync($"/api/marketing/strategy/calendar?month={today:yyyy-MM}"));
        var entries = calendar.GetProperty("entries").EnumerateArray().ToList();
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "campaign-start" && e.GetProperty("title").GetString() == "Spring launch starts");
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "campaign-end");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/marketing/strategy/calendar?month=2026-13")).StatusCode);

        // The revenue report still answers with the same shape after the refactor.
        var revenue = await Json(await client.GetAsync("/api/marketing/results/revenue"));
        Assert.True(revenue.GetProperty("totals").TryGetProperty("unspentAdSpend", out _));
        Assert.Equal(JsonValueKind.Array, revenue.GetProperty("notes").ValueKind);
    }

    // ---------- Helpers ----------

    private WebApplicationFactory<Program> Host(Dictionary<string, string?> settings, FakeGoogle google, FakeGitHub? github = null) =>
        factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s =>
            {
                s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(google));
                if (github is not null)
                    s.AddHttpClient(WebsitePublisher.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(github));
            });
        });

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private static async Task<T> WithDb<T>(WebApplicationFactory<Program> app, Func<BackOfficeDbContext, Task<T>> action)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
    }

    private static Task SetAutomation(WebApplicationFactory<Program> app, Action<AutomationSettings> change) => WithDb(app, async db =>
    {
        var s = await db.Set<AutomationSettings>().FirstOrDefaultAsync(x => x.Id == 1);
        if (s is null) db.Set<AutomationSettings>().Add(s = new AutomationSettings());
        change(s);
        return await db.SaveChangesAsync();
    });

    private static async Task<HttpClient> SignIn(WebApplicationFactory<Program> app, StaffRole role)
    {
        string email;
        byte[] secret;
        const string password = "correct-horse-battery-1";
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"ads-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Test {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
        }
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) }))
            .EnsureSuccessStatusCode();
        return client;
    }
}
