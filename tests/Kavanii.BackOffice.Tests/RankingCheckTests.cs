using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The ranking check on drafts (DataForSEO top 10, polite page reads, cache, budget) and internal links in new drafts.</summary>
public sealed class RankingCheckTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private const string Keyword = "appointment reminders";

    // ---------- Fakes ----------

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private sealed class FakeDfs : HttpMessageHandler
    {
        public List<(string Url, string Body)> Requests { get; } = [];

        public IEnumerable<(string Url, string Body)> Serps => Requests.Where(r => r.Url.Contains("serp/google/organic"));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add((url, body));
            if (!url.Contains("serp/google/organic"))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            var items = string.Join(',', Enumerable.Range(1, Sites.Length).Select(i =>
                $$"""{"type":"organic","rank_group":{{i}},"rank_absolute":{{i}},"domain":"{{Sites[i - 1]}}","url":"https://{{Sites[i - 1]}}/page"}"""));
            var json = $$"""{"status_code":20000,"status_message":"Ok.","cost":0.0006,"tasks":[{"status_code":20000,"status_message":"Ok.","cost":0.0006,"result":[{"keyword":"x","item_types":["organic"],"items":[{{items}}]}]}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static readonly string[] Sites = ["alpha.example.com", "beta.example.org", "gamma.example.net", "delta.example.io", "epsilon.example.co"];

    private static string Page(int words, string[] headings, bool faq) =>
        "<html><head><title>Competitor</title></head><body><h1>Main</h1>" +
        string.Concat(headings.Select(h => $"<h2>{h}</h2><p>text</p>")) + (faq ? "<h2>FAQ</h2>" : "") +
        "<p>" + string.Join(' ', Enumerable.Repeat("word", words)) + "</p></body></html>";

    private static readonly Dictionary<string, string> Competitors = new()
    {
        ["alpha.example.com"] = Page(300, ["Appointment reminders that work", "Pricing and plans", "Reducing no-shows"], true),
        ["beta.example.org"] = Page(500, ["Why reminders matter", "Pricing", "Reducing missed appointments"], true),
        ["gamma.example.net"] = Page(700, ["Pricing options", "Reducing no-shows", "Getting started"], false),
        ["delta.example.io"] = Page(900, ["Pricing", "Reducing waste"], false), // its robots.txt keeps us out
        ["epsilon.example.co"] = Page(1100, ["Pricing tiers", "Reducing delays"], false),
    };

    private sealed class Rig : IDisposable
    {
        public required BackOfficeFactory Factory { get; init; }
        public required WebApplicationFactory<Program> Web { get; init; }
        public required FakeDfs Dfs { get; init; }
        public required FakeSeoSite Site { get; init; }
        public required FakeHttp GitHub { get; init; }
        public required LinkAi Ai { get; init; }

        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = Web.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public async Task<HttpClient> SignIn(StaffRole role)
        {
            var staff = await Factory.SeedStaff(role);
            var client = Web.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
            });
            client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
            var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
            step.EnsureSuccessStatusCode();
            var token = (await Json(step)).GetProperty("mfaToken").GetString();
            (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
            return client;
        }

        public void Dispose()
        {
            Web.Dispose();
            Factory.Dispose();
        }
    }

    /// <summary>Writes an SEO article for the blog brief, or topic ideas for a suggestion request.</summary>
    private sealed class LinkAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public bool IsConfigured => true;

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            var body = "Reminders cut no-shows.\n\n## Why it matters\n\n" + string.Join(' ', Enumerable.Repeat("Clinics save time with clear reminders.", 60));
            var json = JsonSerializer.Serialize(new
            {
                headline = "Cutting no-shows", body, targetKeyword = Keyword, pageTitle = "Appointment reminders for clinics",
                metaDescription = "How appointment reminders help clinics.", headings = new[] { "Why it matters" }, internalLinks = new[] { "/made-up" },
            });
            return Task.FromResult(new AiResult(true, json, null, "fake"));
        }
    }

    private static Rig Create(bool dataForSeo = true, Dictionary<string, string?>? settings = null)
    {
        var github = new FakeHttp();
        var factory = new BackOfficeFactory { GitHubHandler = github };
        factory.Settings["Seo:DelayMs"] = "0";
        factory.Settings["Website:GitHub:Token"] = "ghp_test";
        factory.Settings["Website:GitHub:Repository"] = "kavanii/website";
        factory.Settings["Website:SiteUrl"] = "https://kavanii.com.au";
        if (dataForSeo)
        {
            factory.Settings["DataForSeo:Login"] = "api@kavanii.test";
            factory.Settings["DataForSeo:Password"] = "pw";
        }
        foreach (var (k, v) in settings ?? []) factory.Settings[k] = v;
        var dfs = new FakeDfs();
        var site = new FakeSeoSite();
        foreach (var (host, html) in Competitors) site.Html($"https://{host}/page", html);
        site.Text("https://delta.example.io/robots.txt", "User-agent: *\nDisallow: /");
        var ai = new LinkAi();
        var web = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddHttpClient(DataForSeoClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(dfs));
            s.AddSingleton<ISeoHttp>(site);
            s.AddSingleton<ISeoHostResolver>(new FakeSeoResolver());
            s.AddSingleton<IAiClient>(ai);
        }));
        github.Respond = (method, url, _) =>
            method == HttpMethod.Get && url.Contains("/contents/content/blog?") ? (HttpStatusCode.OK, """[{"type":"file","name":"no-show-reminders-for-physios.md"},{"type":"file","name":"clinical-notes-faster.md"}]""", null)
            : (HttpStatusCode.NotFound, "{}", null);
        return new Rig { Factory = factory, Web = web, Dfs = dfs, Site = site, GitHub = github, Ai = ai };
    }

    private static Task<Guid> SeedItem(Rig r, string channel = StudioChannels.SeoArticle, string? keyword = Keyword, string? body = null,
        string? internalLinks = null, Action<StudioItem>? change = null) => r.Db(async db =>
    {
        var program = new MarketingProgram { Name = "Test campaign", Status = ProgramStatuses.Approved, Channels = channel };
        db.Set<MarketingProgram>().Add(program);
        var item = new StudioItem
        {
            ProgramId = program.Id, Channel = channel, CopySource = CopySources.User, TargetKeyword = keyword,
            Headline = "Appointment reminders for clinics", PageTitle = "Appointment reminders for clinics",
            MetaDescription = "How appointment reminders help clinics cut no-shows.",
            Body = body ?? "Appointment reminders help clinics.\n\n## Why it matters\n\n" + string.Join(' ', Enumerable.Repeat("Clinics save time.", 40)),
            InternalLinks = internalLinks, Status = StudioItemStatuses.Draft,
        };
        change?.Invoke(item);
        db.Set<StudioItem>().Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private static async Task<JsonElement> RunCheck(HttpClient c, Guid id, string? keyword = null)
    {
        var response = await c.PostAsJsonAsync($"/api/marketing/studio/items/{id}/ranking-check", new { keyword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await Json(response);
    }

    private static bool HasFix(JsonElement check, string key) =>
        check.GetProperty("fixes").EnumerateArray().Any(f => f.GetProperty("key").GetString() == key);

    // ---------- Ranking check ----------

    [Fact]
    public async Task Score_compares_the_draft_with_the_pages_that_rank_and_lists_fixes()
    {
        using var rig = Create();
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var id = await SeedItem(rig);

        var panel = await RunCheck(marketing, id);
        var check = panel.GetProperty("check");
        Assert.True(check.GetProperty("comparisonUsed").GetBoolean());
        var score = check.GetProperty("score").GetInt32();
        Assert.InRange(score, 1, 99);

        // The top 10 for Google Australia, one request, depth 10.
        var serp = Assert.Single(rig.Dfs.Serps);
        Assert.Contains("\"depth\":10", serp.Body);
        Assert.Contains("\"location_code\":2036", serp.Body);

        // Four of the five pages were read; the fifth's robots.txt keeps us out (so it isn't fetched at all).
        var compare = check.GetProperty("compare");
        Assert.Equal(4, compare.GetProperty("pagesRead").GetInt32());
        Assert.Equal(1, compare.GetProperty("pagesSkipped").GetInt32());
        Assert.DoesNotContain(rig.Site.Requests, u => u == "https://delta.example.io/page");
        var counts = new[] { "alpha.example.com", "beta.example.org", "gamma.example.net", "epsilon.example.co" }
            .Select(h => SeoHtml.Parse(Competitors[h], new Uri($"https://{h}/page")).WordCount).ToList();
        Assert.Equal(RankingRules.Median(counts), compare.GetProperty("medianWords").GetInt32());
        Assert.Equal(2, compare.GetProperty("faqPages").GetInt32());

        // Terms in the headings of 3+ pages that the draft doesn't cover become a fix.
        var topics = compare.GetProperty("topics").EnumerateArray().Select(t => t.GetString()).ToList();
        Assert.Contains("pricing", topics);
        Assert.Contains("reducing", topics);
        Assert.True(HasFix(check, "topics"));
        Assert.True(HasFix(check, "length"));
        Assert.True(HasFix(check, "faq"));
        Assert.All(check.GetProperty("fixes").EnumerateArray(), f => Assert.False(string.IsNullOrWhiteSpace(f.GetProperty("why").GetString())));
        Assert.Contains("never stops", panel.GetProperty("note").GetString());

        // A draft that covers them scores higher (and the check is advisory: approval is untouched).
        await rig.Db(async db =>
        {
            var item = await db.Set<StudioItem>().FirstAsync(i => i.Id == id);
            item.Body = "Appointment reminders help clinics.\n\n## Pricing\n\n## Reducing no-shows\n\n## FAQ\n\n" +
                        string.Join(' ', Enumerable.Repeat("Clinics save time with pricing and reducing delays.", 100));
            item.InternalLinks = "/features\n/pricing";
            item.Version++;
            return await db.SaveChangesAsync();
        });
        var better = (await RunCheck(marketing, id)).GetProperty("check");
        Assert.True(better.GetProperty("score").GetInt32() > score);
        Assert.False(HasFix(better, "topics"));
        Assert.False(HasFix(better, "faq"));
        Assert.False(better.GetProperty("stale").GetBoolean());
        Assert.Equal(StudioItemStatuses.Draft, (await rig.Db(db => db.Set<StudioItem>().FirstAsync(i => i.Id == id))).Status);
    }

    [Fact]
    public async Task Results_are_cached_per_keyword_so_an_edited_draft_does_not_spend_again()
    {
        using var rig = Create();
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var first = await SeedItem(rig);
        await RunCheck(marketing, first);
        var fetched = rig.Site.Requests.Count;
        var spent = await rig.Db(db => db.Set<SeoDataCall>().CountAsync());

        await rig.Db(async db =>
        {
            (await db.Set<StudioItem>().FirstAsync(i => i.Id == first)).Body = "A different draft about appointment reminders.";
            return await db.SaveChangesAsync();
        });
        var again = (await RunCheck(marketing, first)).GetProperty("check");
        Assert.True(again.GetProperty("compare").GetProperty("cached").GetBoolean());
        // A second item with the same keyword (in any case) shares the cache.
        var other = await SeedItem(rig, keyword: "Appointment Reminders");
        Assert.True((await RunCheck(marketing, other)).GetProperty("check").GetProperty("compare").GetProperty("cached").GetBoolean());

        Assert.Single(rig.Dfs.Serps);
        Assert.Equal(fetched, rig.Site.Requests.Count);
        Assert.Equal(spent, await rig.Db(db => db.Set<SeoDataCall>().CountAsync()));
        Assert.Equal(1, await rig.Db(db => db.Set<SerpAnalysis>().CountAsync()));

        // Once the week is up it's fetched again.
        await rig.Db(async db =>
        {
            (await db.Set<SerpAnalysis>().SingleAsync()).ExpiresUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        Assert.False((await RunCheck(marketing, first)).GetProperty("check").GetProperty("compare").GetProperty("cached").GetBoolean());
        Assert.Equal(2, rig.Dfs.Serps.Count());
    }

    [Fact]
    public async Task Without_DataForSeo_only_the_on_page_checks_run_and_nothing_is_invented()
    {
        using var rig = Create(dataForSeo: false);
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var id = await SeedItem(rig);

        var panel = await RunCheck(marketing, id);
        Assert.False(panel.GetProperty("connected").GetBoolean());
        var check = panel.GetProperty("check");
        Assert.False(check.GetProperty("comparisonUsed").GetBoolean());
        Assert.Contains("needs DataForSEO", check.GetProperty("comparisonNote").GetString());
        Assert.Equal(JsonValueKind.Null, check.GetProperty("compare").ValueKind);
        var keys = check.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("key").GetString()).ToList();
        Assert.Contains("keyword-title", keys);
        Assert.DoesNotContain("length", keys);
        Assert.DoesNotContain("topics", keys);
        Assert.InRange(check.GetProperty("score").GetInt32(), 1, 100);
        Assert.Empty(rig.Dfs.Requests);
        Assert.Empty(rig.Site.Requests);
    }

    [Fact]
    public async Task The_monthly_budget_and_our_own_comparison_limit_are_respected()
    {
        using var rig = Create(settings: new() { ["DataForSeo:MonthlyBudgetUsd"] = "1" });
        var marketing = await rig.SignIn(StaffRole.Marketing);
        await rig.Db(async db =>
        {
            db.Set<SeoDataCall>().Add(new SeoDataCall { Endpoint = "x", CostUsd = 2m, Ok = true, Utc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var id = await SeedItem(rig);
        var check = (await RunCheck(marketing, id)).GetProperty("check");
        Assert.False(check.GetProperty("comparisonUsed").GetBoolean());
        Assert.Contains("budget", check.GetProperty("comparisonNote").GetString());
        Assert.Empty(rig.Dfs.Serps);
        Assert.Equal(0, await rig.Db(db => db.Set<SerpAnalysis>().CountAsync()));

        using var limited = Create(settings: new() { ["Ranking:MaxSerpAnalysesPerMonth"] = "1" });
        var c2 = await limited.SignIn(StaffRole.Marketing);
        Assert.True((await RunCheck(c2, await SeedItem(limited))).GetProperty("check").GetProperty("comparisonUsed").GetBoolean());
        var second = (await RunCheck(c2, await SeedItem(limited, keyword: "telehealth software"))).GetProperty("check");
        Assert.False(second.GetProperty("comparisonUsed").GetBoolean());
        Assert.Contains("limit of 1", second.GetProperty("comparisonNote").GetString());
        Assert.Single(limited.Dfs.Serps);
    }

    [Fact]
    public async Task A_keyword_is_needed_and_only_articles_and_landing_pages_are_checked()
    {
        using var rig = Create();
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var landing = await SeedItem(rig, StudioChannels.LandingPage, keyword: null);
        var none = await marketing.PostAsJsonAsync($"/api/marketing/studio/items/{landing}/ranking-check", new { keyword = "" });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Contains("keyword", (await Json(none)).GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
        var ok = (await RunCheck(marketing, landing, "appointment reminders")).GetProperty("check");
        Assert.Equal("appointment reminders", ok.GetProperty("keyword").GetString());

        var email = await SeedItem(rig, StudioChannels.Email);
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PostAsJsonAsync($"/api/marketing/studio/items/{email}/ranking-check", new { keyword = "x y" })).StatusCode);
        Assert.False((await Json(await marketing.GetAsync($"/api/marketing/studio/items/{email}/ranking"))).GetProperty("supported").GetBoolean());

        // Sales can read but not run it.
        var sales = await rig.SignIn(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync($"/api/marketing/studio/items/{landing}/ranking")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync($"/api/marketing/studio/items/{landing}/ranking-check", new { keyword = "x y" })).StatusCode);
    }

    [Fact]
    public void Rules_median_topics_and_scoring()
    {
        Assert.Equal(500, RankingRules.Median([300, 900, 500]));
        Assert.Equal(400, RankingRules.Median([300, 500]));
        Assert.Null(RankingRules.Median([]));

        // Only terms in three or more pages count, and the keyword's own words are left out.
        IReadOnlyList<string>[] pages =
        [
            ["Pricing plans", "Appointment reminders"], ["Pricing", "Setup"], ["Our pricing", "Setup"], ["Training"],
        ];
        var topics = RankingRules.CommonTopics(pages, Keyword);
        Assert.Equal(["pricing"], topics.Select(t => t.Term));
        Assert.Empty(RankingRules.CommonTopics(pages.Take(2).ToList(), Keyword)); // fewer than three pages: no comparison

        var good = new RankingDraft(Keyword, "Appointment reminders for clinics", "Appointment reminders", "Appointment reminders help.\n\n## FAQ",
            "About appointment reminders.", "appointment-reminders", null, 2, ["A clinic"]);
        Assert.Equal(100, RankingRules.Evaluate(good, null).Score);
        var bad = good with { Title = "Welcome", H1 = "Hello", Meta = null, Slug = "post", InternalLinks = 0, ImageAlts = [""] };
        var result = RankingRules.Evaluate(bad, null);
        Assert.True(result.Score < 40);
        Assert.False(result.ComparisonUsed);
        Assert.Equal(new[] { "keyword-title", "keyword-h1", "keyword-meta", "keyword-slug", "internal-links", "image-alt" }.Order(),
            result.Fixes.Select(f => f.Key).Order());
    }

    // ---------- Internal links ----------

    [Fact]
    public void Internal_links_are_counted_and_the_check_warns_below_two()
    {
        Assert.Equal(0, InternalLinkRules.Count(null, "No links. [Outside](https://example.com/x)"));
        Assert.Equal(1, InternalLinkRules.Count("/features — features", null));
        Assert.Equal(2, InternalLinkRules.Count("/features — features", "See [pricing](/pricing) and [features](/features/)."));
        Assert.Equal(2, InternalLinkRules.Count(null, "[a](https://kavanii.com.au/a) [b](https://www.kavanii.com.au/b)"));

        var p = new MarketingProgram { Name = "P", Channels = StudioChannels.SeoArticle };
        StudioItem Item(string? links) => new()
        {
            ProgramId = p.Id, Channel = StudioChannels.SeoArticle, Headline = "Reminders", TargetKeyword = "appointment reminders",
            PageTitle = "Appointment reminders for clinics", MetaDescription = "Appointment reminders help clinics.",
            Body = "Appointment reminders matter.\n\n## Why\n\n" + string.Join(' ', Enumerable.Repeat("word", 320)), InternalLinks = links,
        };
        string? Link(StudioItem i) => StudioRules.Check(i, p, new StudioSettings(), null, []).FirstOrDefault(c => c.Id == "seo-links")?.Level;
        Assert.Equal(StudioCheck.Warning, Link(Item(null)));
        Assert.Equal(StudioCheck.Warning, Link(Item("/features")));
        Assert.Null(Link(Item("/features\n/pricing")));
        Assert.DoesNotContain(StudioRules.Check(Item("/features"), p, new StudioSettings(), null, []), c => c.Level == StudioCheck.Error);
    }

    private static async Task<(Guid ProgramId, HttpClient Client)> SetUpBlog(Rig rig, params string[] topics)
    {
        var marketing = await rig.SignIn(StaffRole.Marketing);
        (await marketing.PutAsJsonAsync("/api/marketing/blog/settings", new
        {
            days = new[] { "tue" }, time = "09:00", cadence = "weekly", leadDays = 14, reminderDays = 2, imageMode = BlogImageModes.None,
            monthlyCap = 12, reminderEmails = "", paused = false,
        })).EnsureSuccessStatusCode();
        var programId = await rig.Db(async db =>
        {
            var s = await db.Set<BlogScheduleSettings>().SingleAsync();
            var p = await db.Set<MarketingProgram>().SingleAsync(x => x.Id == s.ProgramId);
            p.Status = ProgramStatuses.Approved;
            await db.SaveChangesAsync();
            return p.Id;
        });
        foreach (var t in topics)
            (await marketing.PostAsJsonAsync("/api/marketing/blog/topics", new { title = t, keyword = Keyword, notes = "" })).EnsureSuccessStatusCode();
        return (programId, marketing);
    }

    private static async Task SeedRelatedPages(Rig rig)
    {
        await rig.Db(async db =>
        {
            var program = new MarketingProgram { Name = "Old", Status = ProgramStatuses.Approved, Channels = StudioChannels.SeoArticle };
            db.Set<MarketingProgram>().Add(program);
            db.Set<StudioItem>().Add(new StudioItem
            {
                ProgramId = program.Id, Channel = StudioChannels.SeoArticle, PageTitle = "Reducing no-shows with reminders",
                TargetKeyword = "reduce no-shows", Status = StudioItemStatuses.Queued, PublishedUrl = "https://kavanii.com.au/blog/reducing-no-shows",
                PublishedUtc = DateTime.UtcNow.AddDays(-30),
            });
            db.Set<KeywordPage>().Add(new KeywordPage { Keyword = Keyword, TargetUrl = "https://kavanii.com.au/features/reminders", UpdatedUtc = DateTime.UtcNow });
            db.Set<KeywordPage>().Add(new KeywordPage { Keyword = "telehealth", TargetUrl = "https://kavanii.com.au/features/telehealth", UpdatedUtc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task A_blog_draft_is_given_related_pages_to_link_to_and_its_links_list_is_filled()
    {
        using var rig = Create(dataForSeo: false);
        await SeedRelatedPages(rig);
        var (programId, _) = await SetUpBlog(rig, "Cutting no-shows with SMS reminders");
        await using var scope = rig.Web.Services.CreateAsyncScope();
        var run = await BlogRunner.RunAsync(scope.ServiceProvider, default);
        Assert.Equal(1, run.Drafted);

        var brief = rig.Ai.Requests.First().Messages[0].Text;
        Assert.Contains("Internal links:", brief);
        Assert.Contains("https://kavanii.com.au/features/reminders", brief);
        Assert.Contains("https://kavanii.com.au/blog/reducing-no-shows", brief);
        Assert.Contains("https://kavanii.com.au/blog/no-show-reminders-for-physios", brief); // the website's own post
        Assert.DoesNotContain("telehealth", brief); // unrelated pages aren't offered

        var item = await rig.Db(db => db.Set<StudioItem>().FirstAsync(i => i.ProgramId == programId));
        var listed = InternalLinkRules.ListedUrls(item.InternalLinks).ToList();
        Assert.InRange(listed.Count, 2, 3);
        Assert.DoesNotContain("/made-up", listed); // the real pages replace the AI's guess
        Assert.Contains("https://kavanii.com.au/features/reminders", listed);
        Assert.Contains(" — appointment reminders", item.InternalLinks);

        // Without DataForSEO there's no automatic ranking check.
        Assert.Equal(0, await rig.Db(db => db.Set<DraftRankingCheck>().CountAsync()));
    }

    [Fact]
    public async Task The_blog_schedule_runs_the_ranking_check_when_it_drafts_if_DataForSeo_is_connected_and_never_blocks()
    {
        using var rig = Create();
        await SeedRelatedPages(rig);
        var (programId, _) = await SetUpBlog(rig, "Cutting no-shows with SMS reminders");
        await using (var scope = rig.Web.Services.CreateAsyncScope())
            Assert.Equal(1, (await BlogRunner.RunAsync(scope.ServiceProvider, default)).Drafted);
        var item = await rig.Db(db => db.Set<StudioItem>().FirstAsync(i => i.ProgramId == programId));
        var stored = await rig.Db(db => db.Set<DraftRankingCheck>().SingleAsync(r => r.ItemId == item.Id));
        Assert.True(stored.Auto);
        Assert.True(stored.ComparisonUsed);
        Assert.Single(rig.Dfs.Serps);

        // The schedule screen shows the score next to the post.
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var overview = await Json(await marketing.GetAsync("/api/marketing/blog"));
        var row = overview.GetProperty("slots").EnumerateArray().Select(s => s.GetProperty("slot")).First(s => s.GetProperty("item").ValueKind == JsonValueKind.Object);
        Assert.Equal(stored.Score, row.GetProperty("item").GetProperty("ranking").GetProperty("score").GetInt32());

        // When the budget is gone the post is still drafted; the check just has no comparison.
        using var broke = Create(settings: new() { ["DataForSeo:MonthlyBudgetUsd"] = "0.0001" });
        await broke.Db(async db =>
        {
            db.Set<SeoDataCall>().Add(new SeoDataCall { Endpoint = "x", CostUsd = 1m, Ok = true, Utc = DateTime.UtcNow });
            return await db.SaveChangesAsync();
        });
        var (brokeProgram, _) = await SetUpBlog(broke, "Cutting no-shows with SMS reminders");
        await using var scope2 = broke.Web.Services.CreateAsyncScope();
        Assert.Equal(1, (await BlogRunner.RunAsync(scope2.ServiceProvider, default)).Drafted);
        var brokeItem = await broke.Db(db => db.Set<StudioItem>().FirstAsync(i => i.ProgramId == brokeProgram));
        var check = await broke.Db(db => db.Set<DraftRankingCheck>().SingleAsync(r => r.ItemId == brokeItem.Id));
        Assert.False(check.ComparisonUsed);
        Assert.Contains("budget", check.ComparisonNote);
        Assert.Empty(broke.Dfs.Serps);
    }

    [Fact]
    public async Task The_item_page_suggests_older_pages_that_should_link_to_a_new_article()
    {
        using var rig = Create(dataForSeo: false);
        await SeedRelatedPages(rig);
        var marketing = await rig.SignIn(StaffRole.Marketing);
        var id = await SeedItem(rig, internalLinks: "/features");

        var advice = (await Json(await marketing.GetAsync($"/api/marketing/studio/items/{id}/ranking"))).GetProperty("advice");
        Assert.Equal(1, advice.GetProperty("internalLinks").GetInt32());
        var backlinks = advice.GetProperty("backlinks").EnumerateArray().ToList();
        Assert.InRange(backlinks.Count, 2, 3);
        Assert.All(backlinks, b => Assert.Equal(Keyword, b.GetProperty("anchor").GetString()));
        Assert.Contains(backlinks, b => b.GetProperty("url").GetString() == "https://kavanii.com.au/features/reminders");
        Assert.DoesNotContain(backlinks, b => b.GetProperty("url").GetString()!.Contains("telehealth"));
        Assert.Contains("Nothing changes on the website", advice.GetProperty("note").GetString());
    }
}
