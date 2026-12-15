using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kavanii.BackOffice.Tests;

/// <summary>Growth: automatic Google AI Overview tracking, the backlink index and DataForSEO per-feature limits.</summary>
public sealed class VisibilityDataTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static string Wrap(string result, decimal cost) =>
        $$"""{"status_code":20000,"status_message":"Ok.","cost":{{cost.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"tasks":[{"status_code":20000,"status_message":"Ok.","cost":{{cost.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"result":{{result}}}]}""";

    private sealed class Fake : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = [];
        public bool NoOverview { get; set; }
        public decimal AiCost { get; set; } = 0.004m;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add((url, body));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply(url, body), Encoding.UTF8, "application/json") };
        }

        private string Reply(string url, string body)
        {
            if (url.Contains("serp/google/organic"))
                return Wrap(NoOverview
                    ? """[{"keyword":"x","items":[{"type":"organic","rank_group":1,"domain":"a.com","url":"https://a.com/"}]}]"""
                    : """
                      [{"keyword":"x","items":[{"type":"organic","rank_group":1,"domain":"a.com","url":"https://a.com/"},
                        {"type":"ai_overview","markdown":"Cliniko and Kavanii are popular choices for physios.",
                         "items":[{"type":"ai_overview_element","text":"Cliniko is popular.","references":[
                            {"type":"ai_overview_reference","source":"Cliniko","domain":"www.cliniko.com","url":"https://www.cliniko.com/features","title":"Cliniko features"}]}],
                         "references":[{"type":"ai_overview_reference","domain":"physiotalk.com.au","url":"https://physiotalk.com.au/best","title":"Best software"}]}]}]
                      """, AiCost);
            if (url.Contains("ai_mode") && NoOverview) return Wrap("""[{"keyword":"x","items":[]}]""", AiCost);
            if (url.Contains("ai_mode"))
                return Wrap("""
                    [{"keyword":"x","items":[{"type":"ai_overview","markdown":"Nookal is a common option.",
                      "items":[{"type":"ai_overview_element","text":"Nookal","references":[
                        {"domain":"nookal.com","url":"https://nookal.com/","title":"Nookal"},
                        {"domain":"physiotalk.com.au","url":"https://physiotalk.com.au/best","title":"Best software"}]}]}]}]
                    """, AiCost);
            if (url.Contains("backlinks/summary"))
                return Wrap("""[{"target":"kavanii.com.au","rank":41,"backlinks":1200,"backlinks_spam_score":12,"referring_domains":85}]""", 0.02m);
            if (url.Contains("backlinks/referring_domains"))
            {
                if (body.Contains("\"lost\""))
                    return Wrap("""[{"total_count":2,"items":[{"domain":"gone.example","rank":20,"backlinks":3,"backlinks_spam_score":5,"first_seen":"2026-01-01 00:00:00 +00:00","lost_date":"2026-12-01 00:00:00 +00:00"}]}]""", 0.02m);
                if (body.Contains("backlinks_spam_score\",\">="))
                    return Wrap("""[{"total_count":1,"items":[{"domain":"spammy.example","rank":2,"backlinks":40,"backlinks_spam_score":88,"first_seen":"2026-06-01 00:00:00 +00:00"}]}]""", 0.02m);
                if (body.Contains("\"first_seen\""))
                    return Wrap("""[{"total_count":7,"items":[{"domain":"fresh.example","rank":30,"backlinks":1,"backlinks_spam_score":3,"first_seen":"2026-12-10 00:00:00 +00:00"}]}]""", 0.02m);
                return Wrap("""[{"total_count":85,"items":[{"domain":"physiotalk.com.au","rank":55,"backlinks":10,"backlinks_spam_score":4,"first_seen":"2026-03-01 00:00:00 +00:00"},{"domain":"spammy.example","rank":2,"backlinks":40,"backlinks_spam_score":88}]}]""", 0.02m);
            }
            return """{"status_code":40400,"status_message":"Not Found."}""";
        }
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private WebApplicationFactory<Program> Connected(Fake fake, Dictionary<string, string?>? extra = null) =>
        factory.WithWebHostBuilder(b =>
        {
            var settings = new Dictionary<string, string?> { ["DataForSeo:Login"] = "api@kavanii.test", ["DataForSeo:Password"] = "pw" };
            foreach (var (k, v) in extra ?? []) settings[k] = v;
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s => s.AddHttpClient(DataForSeoClient.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(fake)));
        });

    private async Task<HttpClient> SignIn(WebApplicationFactory<Program> app, StaffRole role)
    {
        var staff = await factory.SeedStaff(role);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private Task Reset(int prompts = 2) => factory.WithDb(async db =>
    {
        db.RemoveRange(await db.Set<AiOverviewCheck>().ToListAsync());
        db.RemoveRange(await db.Set<VisibilityPrompt>().ToListAsync());
        db.RemoveRange(await db.Set<BacklinkDomain>().ToListAsync());
        db.RemoveRange(await db.Set<BacklinkSnapshot>().ToListAsync());
        db.RemoveRange(await db.Set<SeoDataCall>().ToListAsync());
        db.RemoveRange(await db.Set<SeoBacklink>().ToListAsync());
        db.RemoveRange(await db.Set<Competitor>().ToListAsync());
        db.RemoveRange(await db.Set<SeoSite>().ToListAsync());
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        for (var i = 1; i <= prompts; i++)
            db.Set<VisibilityPrompt>().Add(new VisibilityPrompt { Text = $"best physio software {i}", CreatedUtc = now.AddMinutes(i) });
        db.Set<SeoSite>().Add(new SeoSite { Name = "Kavanii", BaseUrl = "https://kavanii.com.au", Host = "kavanii.com.au", CreatedUtc = now });
        db.Set<Competitor>().Add(new Competitor { Name = "Cliniko", Website = "https://www.cliniko.com" });
        db.Set<Competitor>().Add(new Competitor { Name = "Nookal", Website = "nookal.com" });
        return await db.SaveChangesAsync();
    });

    private static readonly string[] Ours = ["kavanii.com.au"];

    private static readonly AiCompetitor[] Competitors = [new("Cliniko", "cliniko.com"), new("Nookal", "nookal.com")];

    // ---------- Parsing ----------

    [Fact]
    public void Parser_reads_text_and_references_at_every_level_and_absent_means_absent()
    {
        var present = JsonNode.Parse("""
            {"items":[{"type":"organic"},{"type":"ai_overview","markdown":"Some answer","items":[{"type":"ai_overview_element","references":[
              {"domain":"www.cliniko.com","url":"https://www.cliniko.com/a","title":"A"}]}],
              "references":[{"domain":"x.org","url":"https://x.org/b"},{"domain":"x.org","url":"https://x.org/b"}]}]}
            """)!.AsObject();
        var r = AiOverviewParser.Parse(present);
        Assert.True(r.Present);
        Assert.Equal("Some answer", r.Text);
        Assert.Equal(["cliniko.com", "x.org"], r.Sources.Select(s => s.Domain).Order().ToArray());

        var absent = AiOverviewParser.Parse(JsonNode.Parse("""{"items":[{"type":"organic"}]}""")!.AsObject());
        Assert.False(absent.Present);
        Assert.Empty(absent.Sources);
        Assert.False(AiOverviewParser.Parse(null).Present);
    }

    [Fact]
    public void Mentioned_and_cited_are_kept_apart_and_competitors_are_found_by_name_and_site()
    {
        var r = new AiOverviewResult(true, "Kavanii and Cliniko are options.",
            [new AiSource("nookal.com", "https://nookal.com/", null), new AiSource("kavanii.com.au", "https://kavanii.com.au/x", null)]);
        var a = AiOverviewTracking.Analyse(r, Ours, Competitors);
        Assert.True(a.KavaniiMentioned);
        Assert.True(a.KavaniiCited);
        Assert.Equal(["Cliniko"], a.CompetitorsMentioned);
        Assert.Equal(["Nookal"], a.CompetitorsCited);

        var citedOnly = AiOverviewTracking.Analyse(new AiOverviewResult(true, "Generic.", [new AiSource("kavanii.com.au", "https://kavanii.com.au/", null)]), Ours, Competitors);
        Assert.False(citedOnly.KavaniiMentioned);
        Assert.True(citedOnly.KavaniiCited);

        var none = AiOverviewTracking.Analyse(new AiOverviewResult(false, null, []), Ours, Competitors);
        Assert.False(none.KavaniiMentioned || none.KavaniiCited);
    }

    [Fact]
    public void Share_of_voice_and_the_cited_source_gap_come_from_the_latest_checks()
    {
        var pid = Guid.NewGuid();
        var monday = new DateTime(2026, 12, 7, 3, 0, 0, DateTimeKind.Utc);
        AiOverviewCheck C(bool ours, string? comp, string sources, DateTime at, bool has = true) => new()
        {
            PromptId = pid, Engine = AiOverviewEngines.Overview, HasOverview = has, KavaniiMentioned = ours, KavaniiCited = false,
            CompetitorsCited = comp, SourcesJson = sources, CheckedUtc = at,
        };
        var older = C(false, "Nookal", """[{"domain":"nookal.com","url":"https://nookal.com/"}]""", monday.AddDays(-7));
        var newer = C(true, "Cliniko", """[{"domain":"cliniko.com","url":"https://cliniko.com/"},{"domain":"physiotalk.com.au","url":"https://physiotalk.com.au/b"},{"domain":"kavanii.com.au","url":"https://kavanii.com.au/"}]""", monday);
        var trend = AiOverviewTracking.Trend([older, newer]);
        Assert.Equal(2, trend.Count);
        Assert.Equal(0.5, trend[1].ShareOfVoice); // us 1, Cliniko 1
        Assert.Equal(0.0, trend[0].ShareOfVoice); // Nookal only

        var latest = AiOverviewTracking.Latest([older, newer]);
        Assert.Single(latest);
        var gap = AiOverviewTracking.Gap(latest, new Dictionary<Guid, string> { [pid] = "q" }, Ours, Competitors);
        Assert.Contains(gap, g => g is { Domain: "physiotalk.com.au", Prompts: 1, Competitor: null });
        Assert.Contains(gap, g => g is { Domain: "cliniko.com", Competitor: "Cliniko" });
        Assert.DoesNotContain(gap, g => g.Domain == "kavanii.com.au");
    }

    // ---------- Limits and defaults ----------

    [Fact]
    public void The_default_cap_is_sixty_dollars_with_limits_that_add_up_to_it()
    {
        var s = DataForSeoSettings.From(new ConfigurationBuilder().Build());
        Assert.Equal(60m, s.MonthlyBudgetUsd);
        Assert.Equal(60m, DataForSeoFeatures.All.Sum(f => s.LimitUsd(f)!.Value));
        Assert.Equal(25m, s.LimitUsd(DataForSeoFeatures.RankTracking));
        var custom = DataForSeoSettings.From(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DataForSeo:Limit:serp-analysis"] = "3.5" }).Build());
        Assert.Equal(3.5m, custom.LimitUsd("serp-analysis"));
        Assert.Null(custom.LimitUsd("something-new"));
    }

    [Fact]
    public async Task A_feature_stops_at_its_own_limit_and_calls_are_charged_to_the_feature()
    {
        await Reset(2);
        var fake = new Fake();
        var app = Connected(fake, new() { ["DataForSeo:Limit:ai-overview"] = "0.005" });
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var client = scope.ServiceProvider.GetRequiredService<DataForSeoClient>();
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().OrderBy(p => p.Text).ToListAsync();

        var run = await AiOverviewTracking.CheckAsync(db, client, prompts, DateTime.UtcNow, CancellationToken.None);
        Assert.Equal(2, run.Checked);
        Assert.Equal(2, run.Skipped);
        Assert.Contains("limit", run.Message);
        Assert.Equal(2, fake.Requests.Count);
        Assert.False(await client.CanSpendAsync(DataForSeoFeatures.AiOverview, CancellationToken.None));
        Assert.True(await client.CanSpendAsync(DataForSeoFeatures.Backlinks, CancellationToken.None));
        Assert.Equal(0.008m, await client.FeatureSpentThisMonthUsdAsync(DataForSeoFeatures.AiOverview, CancellationToken.None));
        Assert.All(await db.Set<SeoDataCall>().AsNoTracking().ToListAsync(), c => Assert.Equal(DataForSeoFeatures.AiOverview, c.Feature));
    }

    // ---------- Checks, weekly job, endpoints ----------

    [Fact]
    public async Task Check_now_records_overview_sources_mentions_and_competitors_with_the_source_label()
    {
        await Reset(1);
        var fake = new Fake();
        var marketing = await SignIn(Connected(fake), StaffRole.Marketing);
        var prompt = await factory.WithDb(db => db.Set<VisibilityPrompt>().FirstAsync());

        var run = await Json(await marketing.PostAsJsonAsync("/api/marketing/visibility/google/check", new AiOverviewCheckNowRequest(prompt.Id)));
        Assert.Equal(2, run.GetProperty("checked").GetInt32());
        Assert.Contains(fake.Requests, r => r.Url.Contains("serp/google/organic/live/advanced") && r.Body.Contains("\"location_code\":2036"));
        Assert.Contains(fake.Requests, r => r.Url.Contains("serp/google/ai_mode/live/advanced"));

        var checks = await factory.WithDb(db => db.Set<AiOverviewCheck>().AsNoTracking().ToListAsync());
        var aio = checks.Single(c => c.Engine == AiOverviewEngines.Overview);
        Assert.Equal("Google AI Overview via DataForSEO", aio.SourceLabel);
        Assert.True(aio.HasOverview);
        Assert.True(aio.KavaniiMentioned);
        Assert.False(aio.KavaniiCited);
        Assert.Equal("Cliniko", aio.CompetitorsMentioned);
        Assert.Equal("Cliniko", aio.CompetitorsCited);
        var mode = checks.Single(c => c.Engine == AiOverviewEngines.Mode);
        Assert.Equal("Google AI Mode via DataForSEO", mode.SourceLabel);
        Assert.False(mode.KavaniiMentioned);
        Assert.Equal("Nookal", mode.CompetitorsCited);

        var view = await Json(await marketing.GetAsync("/api/marketing/visibility/google"));
        Assert.True(view.GetProperty("connected").GetBoolean());
        Assert.Equal(DataForSeoFeatures.AiOverview, view.GetProperty("feature").GetProperty("key").GetString());
        var gap = view.GetProperty("gap").EnumerateArray().Single(g => g.GetProperty("domain").GetString() == "physiotalk.com.au");
        Assert.False(gap.GetProperty("hasIdea").GetBoolean());

        // The gap becomes a backlink idea, once.
        var idea = await marketing.PostAsJsonAsync("/api/marketing/visibility/google/gap-idea", new AiOverviewGapIdeaRequest("physiotalk.com.au"));
        idea.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync("/api/marketing/visibility/google/gap-idea", new AiOverviewGapIdeaRequest("physiotalk.com.au"))).StatusCode);
        var saved = await factory.WithDb(db => db.Set<SeoBacklink>().AsNoTracking().SingleAsync(b => b.Domain == "physiotalk.com.au"));
        Assert.Equal("ai-cited", saved.Kind);

        // Command centre: Nookal and Cliniko are cited and we aren't.
        var candidates = await factory.WithDb(db => AiOverviewTracking.CandidatesAsync(db, DateTime.UtcNow, CancellationToken.None));
        Assert.Contains(candidates, c => c.Source == "ai-overview-gap" && c.Action.Contains("Nookal"));
    }

    [Fact]
    public async Task A_search_without_an_ai_answer_is_recorded_as_none_and_the_weekly_run_does_not_repeat()
    {
        await Reset(2);
        var fake = new Fake { NoOverview = true };
        var app = Connected(fake);
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var client = scope.ServiceProvider.GetRequiredService<DataForSeoClient>();

        await AiOverviewTracking.WeeklyAsync(db, client, DateTime.UtcNow, NullLogger.Instance, CancellationToken.None);
        var first = fake.Requests.Count;
        Assert.Equal(4, first); // 2 prompts x 2 engines
        var checks = await db.Set<AiOverviewCheck>().AsNoTracking().ToListAsync();
        Assert.All(checks, c => Assert.False(c.HasOverview));
        Assert.All(checks, c => Assert.Null(c.OverviewText));

        await AiOverviewTracking.WeeklyAsync(db, client, DateTime.UtcNow, NullLogger.Instance, CancellationToken.None);
        Assert.Equal(first, fake.Requests.Count);

        // A new week makes them due again.
        await AiOverviewTracking.WeeklyAsync(db, client, DateTime.UtcNow.AddDays(8), NullLogger.Instance, CancellationToken.None);
        Assert.Equal(first * 2, fake.Requests.Count);
    }

    [Fact]
    public async Task Without_DataForSeo_nothing_is_checked_or_invented()
    {
        await Reset(1);
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var view = await Json(await marketing.GetAsync("/api/marketing/visibility/google"));
        Assert.False(view.GetProperty("connected").GetBoolean());
        Assert.Empty(view.GetProperty("trend").EnumerateArray());
        Assert.Empty(view.GetProperty("gap").EnumerateArray());
        var check = await marketing.PostAsJsonAsync("/api/marketing/visibility/google/check", new AiOverviewCheckNowRequest(null));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, check.StatusCode);

        var index = await Json(await marketing.GetAsync("/api/marketing/seo/backlink-index"));
        Assert.False(index.GetProperty("connected").GetBoolean());
        Assert.Contains("Connect DataForSEO", index.GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, index.GetProperty("latest").ValueKind);
        var snap = await marketing.PostAsJsonAsync("/api/marketing/seo/backlink-index/snapshot", new BacklinkSnapshotRequest(null));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, snap.StatusCode);

        var none = await factory.WithDb(db => AiOverviewTracking.WeeklyAsync(db, new DataForSeoClient(new NoHttp(), new ConfigurationBuilder().Build(), db, TimeProvider.System),
            DateTime.UtcNow, NullLogger.Instance, CancellationToken.None));
        Assert.Null(none);
    }

    private sealed class NoHttp : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("No request should be made.");
    }

    // ---------- Backlink index ----------

    [Fact]
    public async Task A_backlink_snapshot_stores_domains_new_and_lost_and_lists_high_spam_domains_for_review()
    {
        await Reset(0);
        var fake = new Fake();
        var marketing = await SignIn(Connected(fake), StaffRole.Marketing);

        var snap = await marketing.PostAsJsonAsync("/api/marketing/seo/backlink-index/snapshot", new BacklinkSnapshotRequest(null));
        snap.EnsureSuccessStatusCode();
        Assert.Contains(fake.Requests, r => r.Url.EndsWith("backlinks/summary/live"));
        Assert.Equal(4, fake.Requests.Count(r => r.Url.Contains("backlinks/referring_domains/live")));

        var index = await Json(await marketing.GetAsync("/api/marketing/seo/backlink-index"));
        Assert.True(index.GetProperty("connected").GetBoolean());
        var latest = index.GetProperty("latest");
        Assert.Equal(85, latest.GetProperty("referringDomains").GetInt32());
        Assert.Equal(1200, latest.GetProperty("totalBacklinks").GetInt32());
        Assert.Equal(7, latest.GetProperty("newDomains30").GetInt32());
        Assert.Equal(2, latest.GetProperty("lostDomains30").GetInt32());
        Assert.Contains(latest.GetProperty("top").EnumerateArray(), d => d.GetProperty("domain").GetString() == "physiotalk.com.au");
        Assert.Equal("gone.example", latest.GetProperty("lost").EnumerateArray().Single().GetProperty("domain").GetString());
        var review = latest.GetProperty("review").EnumerateArray().Single();
        Assert.Equal("spammy.example", review.GetProperty("domain").GetString());
        Assert.Equal(88, review.GetProperty("spamScore").GetInt32());

        var disavow = await Json(await marketing.GetAsync("/api/marketing/seo/backlink-index/disavow"));
        Assert.Contains("domain:spammy.example", disavow.GetProperty("text").GetString());
        Assert.Contains("Only upload this to Google if you're sure", disavow.GetProperty("text").GetString());
        Assert.DoesNotContain("physiotalk", disavow.GetProperty("text").GetString());

        // Same day again replaces, never duplicates.
        (await marketing.PostAsJsonAsync("/api/marketing/seo/backlink-index/snapshot", new BacklinkSnapshotRequest(null))).EnsureSuccessStatusCode();
        Assert.Equal(1, await factory.WithDb(db => db.Set<BacklinkSnapshot>().CountAsync()));
        Assert.All(await factory.WithDb(db => db.Set<SeoDataCall>().AsNoTracking().ToListAsync()), c => Assert.Equal(DataForSeoFeatures.Backlinks, c.Feature));
    }

    [Fact]
    public async Task The_monthly_snapshot_runs_once_a_month_and_respects_the_backlinks_limit()
    {
        await Reset(0);
        var fake = new Fake();
        var app = Connected(fake, new() { ["DataForSeo:Limit:backlinks"] = "0" });
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var client = scope.ServiceProvider.GetRequiredService<DataForSeoClient>();
            var message = await BacklinkIndex.MonthlyAsync(db, client, DateTime.UtcNow, NullLogger.Instance, CancellationToken.None);
            Assert.Contains("limit", message);
            Assert.Empty(fake.Requests);
        }

        var open = Connected(fake);
        using var scope2 = open.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var client2 = scope2.ServiceProvider.GetRequiredService<DataForSeoClient>();
        Assert.Null(await BacklinkIndex.MonthlyAsync(db2, client2, DateTime.UtcNow, NullLogger.Instance, CancellationToken.None));
        var calls = fake.Requests.Count;
        Assert.True(calls > 0);
        Assert.Null(await BacklinkIndex.MonthlyAsync(db2, client2, DateTime.UtcNow, NullLogger.Instance, CancellationToken.None));
        Assert.Equal(calls, fake.Requests.Count);
    }

    [Fact]
    public async Task The_usage_screen_shows_each_features_limit_and_spend()
    {
        await Reset(0);
        var marketing = await SignIn(Connected(new Fake()), StaffRole.Marketing);
        var data = await Json(await marketing.GetAsync("/api/marketing/seo/data"));
        Assert.Equal(60, data.GetProperty("budgetUsd").GetDecimal());
        var features = data.GetProperty("features").EnumerateArray().ToList();
        Assert.Equal(DataForSeoFeatures.All.Length, features.Count);
        Assert.Contains(features, f => f.GetProperty("key").GetString() == "serp-analysis" && f.GetProperty("limitUsd").GetDecimal() == 10);
    }
}
