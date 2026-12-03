using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 2 item 15: DataForSEO keyword data, true rank tracking, competitor keywords and the backlink gap.</summary>
public sealed class DataForSeoTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private const string Ok = """{"status_code":20000,"status_message":"Ok.","cost":COST,"tasks":[{"status_code":20000,"status_message":"Ok.","cost":COST,"result":RESULT}]}""";

    private static string Wrap(string result, decimal cost = 0.01m) =>
        Ok.Replace("COST", cost.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("RESULT", result);

    private sealed class FakeDataForSeo : HttpMessageHandler
    {
        public List<(string Url, string? Auth, string Body)> Requests { get; } = [];
        public Func<string, (HttpStatusCode, string)?> Override { get; set; } = _ => null;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add((url, request.Headers.Authorization?.ToString(), body));
            var (status, json) = Override(url) ?? Default(url, body);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }

        private static (HttpStatusCode, string) Default(string url, string body)
        {
            if (url.EndsWith("appendix/user_data"))
                return (HttpStatusCode.OK, Wrap("""[{"login":"api@kavanii.test","money":{"balance":42.5}}]""", 0));
            if (url.Contains("search_volume/live"))
                return (HttpStatusCode.OK, Wrap("""
                    [{"keyword":"physio software","search_volume":880,"cpc":12.5,"competition":"HIGH","competition_index":80,
                      "monthly_searches":[{"year":2026,"month":11,"search_volume":860},{"year":2026,"month":10,"search_volume":900}]},
                     {"keyword":"physio booking app","search_volume":90,"cpc":null,"competition":"LOW","competition_index":12,"monthly_searches":null}]
                    """, 0.075m));
            if (url.Contains("bulk_keyword_difficulty"))
                return (HttpStatusCode.OK, Wrap("""[{"items":[{"keyword":"physio software","keyword_difficulty":34}]}]"""));
            if (url.Contains("search_intent"))
                return (HttpStatusCode.OK, Wrap("""[{"items":[{"keyword":"physio software","keyword_intent":{"label":"commercial","probability":0.9}}]}]"""));
            if (url.Contains("serp/google/organic"))
                return (HttpStatusCode.OK, Wrap("""
                    [{"keyword":"x","item_types":["local_pack","organic","people_also_ask"],"items":[
                      {"type":"local_pack","rank_group":1,"rank_absolute":1},
                      {"type":"organic","rank_group":1,"rank_absolute":2,"domain":"www.cliniko.com","url":"https://www.cliniko.com/"},
                      {"type":"people_also_ask","rank_group":1,"rank_absolute":3},
                      {"type":"organic","rank_group":2,"rank_absolute":4,"domain":"blog.example.org","url":"https://blog.example.org/a"},
                      {"type":"organic","rank_group":3,"rank_absolute":5,"domain":"kavanii.com.au","url":"https://kavanii.com.au/physio"}]}]
                    """, 0.002m));
            if (url.Contains("ranked_keywords"))
                return (HttpStatusCode.OK, Wrap("""
                    [{"items":[
                      {"keyword_data":{"keyword":"Clinic Software","keyword_info":{"search_volume":1300,"cpc":9.1}},
                       "ranked_serp_element":{"serp_item":{"rank_group":4,"url":"https://cliniko.com/clinic"}}},
                      {"keyword_data":{"keyword":"physio software","keyword_info":{"search_volume":880}},
                       "ranked_serp_element":{"serp_item":{"rank_group":2,"url":"https://cliniko.com/physio"}}},
                      {"keyword_data":{"keyword":"cliniko login","keyword_info":{"search_volume":5000}},
                       "ranked_serp_element":{"serp_item":{"rank_group":40,"url":"https://cliniko.com/login"}}}]}]
                    """, 0.05m));
            if (url.Contains("domain_intersection"))
                return (HttpStatusCode.OK, Wrap("""
                    [{"items":[
                      {"domain_intersection":{"1":{"target":"physiotalk.com.au","rank":300,"backlinks":4},"2":{"target":"physiotalk.com.au","backlinks":2}}},
                      {"domain_intersection":{"2":{"target":"www.alliedhealthdirectory.com.au","rank":120,"backlinks":1}}},
                      {"domain_intersection":{"1":{"target":"kavanii.com.au"}}}]}]
                    """, 0.03m));
            return (HttpStatusCode.NotFound, """{"status_code":40400,"status_message":"Not Found."}""");
        }
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private WebApplicationFactory<Program> Connected(FakeDataForSeo fake, Dictionary<string, string?>? extra = null) =>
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

    /// <summary>Clears this slice's rows and the keywords, competitors and sites it reads (tests in a class run in turn).</summary>
    private Task Reset(params string[] keywords) => factory.WithDb(async db =>
    {
        db.RemoveRange(await db.Set<SeoDataCall>().ToListAsync());
        db.RemoveRange(await db.Set<KeywordMetric>().ToListAsync());
        db.RemoveRange(await db.Set<RankCheck>().ToListAsync());
        db.RemoveRange(await db.Set<CompetitorKeyword>().ToListAsync());
        db.RemoveRange(await db.Set<KeywordTrack>().ToListAsync());
        db.RemoveRange(await db.Set<SeoKeywordSuggestion>().ToListAsync());
        db.RemoveRange(await db.Set<Competitor>().ToListAsync());
        db.RemoveRange(await db.Set<SeoBacklink>().ToListAsync());
        db.RemoveRange(await db.Set<SeoSite>().ToListAsync());
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        foreach (var k in keywords) db.Set<KeywordTrack>().Add(new KeywordTrack { Keyword = k, CreatedUtc = now, CurrentPosition = 7.4 });
        db.Set<SeoSite>().Add(new SeoSite { Name = "Kavanii", BaseUrl = "https://kavanii.com.au", Host = "kavanii.com.au", CreatedUtc = now });
        db.Set<Competitor>().Add(new Competitor { Name = "Cliniko", Website = "https://www.cliniko.com" });
        db.Set<Competitor>().Add(new Competitor { Name = "Nookal", Website = "nookal.com" });
        return await db.SaveChangesAsync();
    });

    [Fact]
    public async Task Without_a_connection_it_says_so_and_shows_nothing_invented()
    {
        await Reset("physio software");
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var data = await Json(await marketing.GetAsync("/api/marketing/seo/data"));
        Assert.False(data.GetProperty("connected").GetBoolean());
        Assert.StartsWith("Not connected", data.GetProperty("status").GetString());
        var kw = data.GetProperty("keywords").EnumerateArray().Single();
        Assert.Equal(JsonValueKind.Null, kw.GetProperty("metric").ValueKind);
        Assert.Equal(JsonValueKind.Null, kw.GetProperty("desktop").ValueKind);
        Assert.Equal(7.4, kw.GetProperty("gscPosition").GetDouble());
        Assert.Empty(data.GetProperty("clusters").EnumerateArray());

        var refresh = await marketing.PostAsync("/api/marketing/seo/data/metrics/refresh", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refresh.StatusCode);
        Assert.Equal("not_connected", (await Json(refresh)).GetProperty("code").GetString());

        var admin = await factory.SignedInClient(StaffRole.Admin);
        var test = await Json(await admin.PostAsync("/api/marketing/settings/test/dataforseo", null));
        Assert.False(test.GetProperty("ok").GetBoolean());
        var group = (await Json(await admin.GetAsync("/api/marketing/settings"))).GetProperty("groups").EnumerateArray()
            .Single(g => g.GetProperty("id").GetString() == "dataforseo");
        Assert.True(group.GetProperty("testable").GetBoolean());
        Assert.False(group.GetProperty("connected").GetBoolean());
    }

    [Fact]
    public async Task Metrics_are_stored_with_source_and_date_and_their_cost_shows_in_usage()
    {
        await Reset("physio software");
        await factory.WithDb(db =>
        {
            db.Set<SeoKeywordSuggestion>().Add(new SeoKeywordSuggestion { Keyword = "physio booking app", CreatedUtc = DateTime.UtcNow });
            return db.SaveChangesAsync();
        });
        var fake = new FakeDataForSeo();
        var app = Connected(fake, new() { ["DataForSeo:AudPerUsd"] = "1.5" });
        var admin = await SignIn(app, StaffRole.Admin);

        var test = await Json(await admin.PostAsync("/api/marketing/settings/test/dataforseo", null));
        Assert.True(test.GetProperty("ok").GetBoolean(), test.GetProperty("message").GetString());
        Assert.Contains("US$42.50", test.GetProperty("message").GetString());
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("api@kavanii.test:pw")), fake.Requests[0].Auth);

        var refresh = await admin.PostAsync("/api/marketing/seo/data/metrics/refresh", null);
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.Equal(2, (await Json(refresh)).GetProperty("updated").GetInt32());
        var volumeCall = fake.Requests.Single(r => r.Url.Contains("search_volume"));
        Assert.Equal("https://api.dataforseo.com/v3/keywords_data/google_ads/search_volume/live", volumeCall.Url);
        Assert.Contains("\"location_code\":2036", volumeCall.Body);
        Assert.Contains("\"language_code\":\"en\"", volumeCall.Body);

        var stored = await factory.WithDb(db => db.Set<KeywordMetric>().SingleAsync(m => m.Keyword == "physio software"));
        Assert.Equal(880, stored.SearchVolume);
        Assert.Equal(12.5m, stored.Cpc);
        Assert.Equal("HIGH", stored.Competition);
        Assert.Equal(34, stored.Difficulty);
        Assert.Equal("commercial", stored.Intent);
        Assert.Equal("dataforseo", stored.Source);
        Assert.StartsWith("[{\"month\":\"2026-10\"", stored.MonthlyJson);
        var app2 = await factory.WithDb(db => db.Set<KeywordMetric>().SingleAsync(m => m.Keyword == "physio booking app"));
        Assert.Null(app2.Difficulty);
        Assert.Null(app2.Cpc);

        var data = await Json(await admin.GetAsync("/api/marketing/seo/data"));
        Assert.True(data.GetProperty("connected").GetBoolean());
        Assert.Equal(880, data.GetProperty("keywords")[0].GetProperty("metric").GetProperty("searchVolume").GetInt32());
        Assert.Equal("physio booking app", data.GetProperty("suggestions")[0].GetProperty("keyword").GetString());
        var cluster = data.GetProperty("clusters").EnumerateArray().Single();
        Assert.Equal("physio", cluster.GetProperty("name").GetString());
        Assert.Equal(970, cluster.GetProperty("volume").GetInt32());
        Assert.Contains("our own grouping", data.GetProperty("clusterNote").GetString());

        var usage = await Json(await admin.GetAsync("/api/marketing/usage"));
        var line = usage.GetProperty("lines").EnumerateArray().Single(l => l.GetProperty("category").GetString() == "seo-data");
        Assert.Equal("SEO data", line.GetProperty("label").GetString());
        Assert.Equal(4, line.GetProperty("quantity").GetInt64()); // test + volume + difficulty + intent
        Assert.Equal(Math.Round((0.075m + 0.01m + 0.01m) * 1.5m, 2), line.GetProperty("cost").GetDecimal());
    }

    [Fact]
    public async Task Ranks_are_checked_by_device_with_features_and_competitors_within_the_monthly_cap()
    {
        await Reset("physio software", "clinic software");
        var fake = new FakeDataForSeo();
        var app = Connected(fake, new() { ["DataForSeo:MaxRankChecksPerMonth"] = "3" });
        var marketing = await SignIn(app, StaffRole.Marketing);

        var run = await Json(await marketing.PostAsJsonAsync("/api/marketing/seo/data/ranks/refresh", new SeoDataRanksRequest(null)));
        Assert.Equal(3, run.GetProperty("checked").GetInt32());
        Assert.Equal(1, run.GetProperty("skipped").GetInt32());
        Assert.Contains("cap", run.GetProperty("message").GetString());
        var serpCalls = fake.Requests.Where(r => r.Url.Contains("serp/google/organic/live/advanced")).ToList();
        Assert.Contains(serpCalls, r => r.Body.Contains("\"device\":\"mobile\""));
        Assert.All(serpCalls, r => Assert.Contains("\"location_code\":2036", r.Body));

        var check = await factory.WithDb(db => db.Set<RankCheck>().FirstAsync(r => r.Keyword == "clinic software" && r.Device == "desktop"));
        Assert.Equal(3, check.Rank);
        Assert.Equal(5, check.RankAbsolute);
        Assert.Equal("https://kavanii.com.au/physio", check.Url);
        Assert.Equal("local_pack,people_also_ask", check.Features);
        var competitors = SeoDataRules.ParseCompetitors(check.CompetitorsJson);
        Assert.Contains(competitors, c => c is { Domain: "cliniko.com", Rank: 1, Tracked: true });
        Assert.Contains(competitors, c => c is { Domain: "nookal.com", Rank: null, Tracked: true });
        Assert.Contains(competitors, c => c is { Domain: "blog.example.org", Rank: 2, Tracked: false });
        Assert.DoesNotContain(competitors, c => c.Domain == "kavanii.com.au");

        // Already checked today: nothing more is requested.
        var again = await Json(await marketing.PostAsJsonAsync("/api/marketing/seo/data/ranks/refresh", new SeoDataRanksRequest(null)));
        Assert.Equal(0, again.GetProperty("checked").GetInt32());

        var data = await Json(await marketing.GetAsync("/api/marketing/seo/data"));
        var kw = data.GetProperty("keywords").EnumerateArray().Single(k => k.GetProperty("keyword").GetString() == "clinic software");
        Assert.Equal(3, kw.GetProperty("desktop").GetProperty("rank").GetInt32());
        Assert.Equal(7.4, kw.GetProperty("gscPosition").GetDouble()); // Search Console stays separate
        Assert.Contains("Search Console", data.GetProperty("rankNote").GetString());
    }

    [Fact]
    public async Task Errors_and_the_budget_stop_calls_and_are_recorded()
    {
        await Reset("physio software");
        var fake = new FakeDataForSeo
        {
            Override = url => url.Contains("serp")
                ? (HttpStatusCode.OK, """{"status_code":20000,"cost":0,"tasks":[{"status_code":40501,"status_message":"Invalid Field: 'device'.","cost":0}]}""")
                : null,
        };
        var marketing = await SignIn(Connected(fake), StaffRole.Marketing);
        var failed = await marketing.PostAsJsonAsync("/api/marketing/seo/data/ranks/refresh", new SeoDataRanksRequest(null));
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Contains("Invalid Field", (await Json(failed)).GetProperty("title").GetString());
        var call = await factory.WithDb(db => db.Set<SeoDataCall>().SingleAsync());
        Assert.False(call.Ok);
        Assert.Contains("Invalid Field", call.Error);

        var broke = new FakeDataForSeo();
        var capped = await SignIn(Connected(broke, new() { ["DataForSeo:MonthlyBudgetUsd"] = "0" }), StaffRole.Marketing);
        var refused = await capped.PostAsync("/api/marketing/seo/data/metrics/refresh", null);
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains("budget", (await Json(refused)).GetProperty("title").GetString());
        Assert.Empty(broke.Requests);
    }

    [Fact]
    public async Task Competitor_keywords_backlink_gap_and_command_centre_candidates()
    {
        await Reset("physio software");
        var fake = new FakeDataForSeo();
        var marketing = await SignIn(Connected(fake), StaffRole.Marketing);
        var cliniko = await factory.WithDb(db => db.Set<Competitor>().SingleAsync(c => c.Name == "Cliniko"));

        var refresh = await Json(await marketing.PostAsync($"/api/marketing/seo/data/competitors/{cliniko.Id}/keywords/refresh", null));
        Assert.Equal(3, refresh.GetProperty("keywords").GetInt32());
        Assert.Contains(fake.Requests, r => r.Url.EndsWith("dataforseo_labs/google/ranked_keywords/live") && r.Body.Contains("\"target\":\"cliniko.com\""));
        var list = (await Json(await marketing.GetAsync($"/api/marketing/seo/data/competitors/{cliniko.Id}/keywords")))
            .GetProperty("items").EnumerateArray().ToList();
        Assert.Equal("physio software", list[0].GetProperty("keyword").GetString());
        Assert.True(list[0].GetProperty("tracked").GetBoolean());
        Assert.Equal("clinic software", list[1].GetProperty("keyword").GetString());

        var gap = await Json(await marketing.PostAsJsonAsync("/api/marketing/seo/data/backlink-gap", new SeoDataGapRequest(null)));
        Assert.Equal(2, gap.GetProperty("added").GetInt32());
        var gapCall = fake.Requests.Single(r => r.Url.Contains("domain_intersection"));
        Assert.Contains("\"exclude_targets\":[\"kavanii.com.au\"]", gapCall.Body);
        var ideas = await factory.WithDb(db => db.Set<SeoBacklink>().Where(b => b.Kind == "gap").ToListAsync());
        Assert.Equal(["alliedhealthdirectory.com.au", "physiotalk.com.au"], ideas.Select(i => i.Domain).Order());
        Assert.All(ideas, i => Assert.Equal(SeoBacklinkStatuses.Idea, i.Status));
        Assert.Contains("cliniko.com, nookal.com", ideas.Single(i => i.Domain == "physiotalk.com.au").Guidance);
        // Running again doesn't duplicate.
        Assert.Equal(0, (await Json(await marketing.PostAsJsonAsync("/api/marketing/seo/data/backlink-gap",
            new SeoDataGapRequest(null)))).GetProperty("added").GetInt32());

        // A tracked keyword that was on page one and isn't now.
        var now = DateTime.UtcNow;
        await factory.WithDb(async db =>
        {
            var k = await db.Set<KeywordTrack>().SingleAsync();
            db.Set<RankCheck>().Add(new RankCheck { KeywordId = k.Id, Keyword = k.Keyword, Device = "mobile", Date = DateOnly.FromDateTime(now.AddDays(-3)), Rank = 6, CheckedUtc = now.AddDays(-3) });
            db.Set<RankCheck>().Add(new RankCheck { KeywordId = k.Id, Keyword = k.Keyword, Device = "mobile", Date = DateOnly.FromDateTime(now), Rank = null, CheckedUtc = now });
            db.Set<RankCheck>().Add(new RankCheck { KeywordId = k.Id, Keyword = k.Keyword, Device = "desktop", Date = DateOnly.FromDateTime(now), Rank = 4, CheckedUtc = now });
            return await db.SaveChangesAsync();
        });
        var candidates = await factory.WithDb(db => SeoDataRules.CandidatesAsync(db, now, CancellationToken.None));
        var drop = Assert.Single(candidates, c => c.Source == SeoDataSources.RankDrop);
        Assert.Contains("(mobile)", drop.Action);
        Assert.Contains("not in the top 100", drop.Evidence);
        var gapCandidate = Assert.Single(candidates, c => c.Source == SeoDataSources.CompetitorGap);
        Assert.Contains("clinic software", gapCandidate.Action); // physio software is tracked; cliniko login is rank 40
        Assert.Equal("seo", gapCandidate.Area);
    }

    [Fact]
    public void Clusters_group_by_shared_words_and_domains_are_normalised()
    {
        var metrics = new Dictionary<string, KeywordMetric>
        {
            ["physio software"] = new() { Keyword = "physio software", SearchVolume = 100, Intent = "commercial" },
            ["physio notes template"] = new() { Keyword = "physio notes template", SearchVolume = 50, Intent = "informational" },
            ["chiro billing"] = new() { Keyword = "chiro billing", SearchVolume = null },
        };
        var clusters = SeoDataRules.Clusters(["physio software", "physio notes template", "chiro billing", "ndis invoicing"], metrics);
        Assert.Equal(["physio", "Other"], clusters.Select(c => c.Name));
        Assert.Equal(150, clusters[0].Volume);
        Assert.Null(clusters[1].Volume);
        Assert.Equal("cliniko.com", SeoDataRules.Domain("https://www.Cliniko.com/x"));
        Assert.Equal("nookal.com", SeoDataRules.Domain("nookal.com"));
        Assert.True(SeoDataRules.SameSite("blog.kavanii.com.au", "kavanii.com.au"));
        Assert.False(SeoDataRules.SameSite("notkavanii.com.au", "kavanii.com.au"));
    }
}
