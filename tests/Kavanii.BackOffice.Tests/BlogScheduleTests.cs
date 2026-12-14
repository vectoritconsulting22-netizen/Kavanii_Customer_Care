using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The blog schedule: slot dates, drafting from accepted topics, approval, publishing, missed slots and limits.</summary>
public sealed class BlogScheduleTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    // ---------- Unit: dates and rules ----------

    private static BlogScheduleSettings Weekly(string days = "tue", string cadence = BlogCadences.Weekly) => new()
    {
        Enabled = true, Days = days, Cadence = cadence, TimeMinutes = 9 * 60, AnchorDate = new DateOnly(2026, 9, 29),
    };

    [Fact]
    public void Slots_are_9am_sydney_across_daylight_saving()
    {
        // Sydney moves to daylight saving on Sunday 4 October 2026: 9 am is 23:00 UTC before and 22:00 UTC after.
        var slots = BlogRules.Occurrences(Weekly(), new DateTime(2026, 9, 28, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(
            [
                new DateTime(2026, 9, 28, 23, 0, 0, DateTimeKind.Utc), // Tue 29 Sep, 9 am AEST
                new DateTime(2026, 10, 5, 22, 0, 0, DateTimeKind.Utc), // Tue 6 Oct, 9 am AEDT
                new DateTime(2026, 10, 12, 22, 0, 0, DateTimeKind.Utc),
            ],
            slots);
    }

    [Fact]
    public void Fortnightly_and_monthly_cadences_and_several_days()
    {
        var from = new DateTime(2026, 9, 28, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        var fortnightly = BlogRules.Occurrences(Weekly(cadence: BlogCadences.Fortnightly), from, to)
            .Select(BlogRules.LocalDate).ToList();
        Assert.Equal([new(2026, 9, 29), new(2026, 10, 13), new(2026, 10, 27), new(2026, 11, 10), new DateOnly(2026, 11, 24)], fortnightly);

        var monthly = BlogRules.Occurrences(Weekly(cadence: BlogCadences.Monthly), from, to).Select(BlogRules.LocalDate).ToList();
        Assert.Equal([new(2026, 10, 6), new DateOnly(2026, 11, 3)], monthly); // the first Tuesday

        var twice = BlogRules.Occurrences(Weekly(days: "mon,thu"), from, from.AddDays(7)).Select(BlogRules.LocalDate).ToList();
        Assert.Equal([new(2026, 10, 1), new DateOnly(2026, 10, 5)], twice);
    }

    [Fact]
    public void Settings_rules_and_similar_topics()
    {
        var tue = BlogRules.ParseDays("tue");
        Assert.Null(BlogRules.Validate(tue, BlogCadences.Weekly, 540, 5, 2, 12, BlogImageModes.Ai));
        Assert.NotNull(BlogRules.Validate([], BlogCadences.Weekly, 540, 5, 2, 12, BlogImageModes.Ai));
        Assert.NotNull(BlogRules.Validate(BlogRules.ParseDays("mon,tue,wed,thu"), BlogCadences.Weekly, 540, 5, 2, 12, BlogImageModes.Ai));
        Assert.NotNull(BlogRules.Validate(tue, BlogCadences.Weekly, 540, 2, 2, 12, BlogImageModes.Ai)); // reminder before the draft
        Assert.NotNull(BlogRules.Validate(tue, "daily", 540, 5, 2, 12, BlogImageModes.Ai));
        Assert.Equal("mon,wed", BlogRules.FormatDays(BlogRules.ParseDays("wed, MON, nope")));

        (string, string?)[] existing = [("How to cut no-shows at your physio clinic", "reduce no-shows"), ("On the website: telehealth-for-psychologists", null)];
        Assert.Equal("How to cut no-shows at your physio clinic", BlogRules.SimilarTo("Cut no-shows in a physio clinic", null, existing));
        Assert.Equal("How to cut no-shows at your physio clinic", BlogRules.SimilarTo("Anything", "Reduce no-shows", existing));
        Assert.Equal("On the website: telehealth-for-psychologists", BlogRules.SimilarTo("Telehealth for psychologists", null, existing));
        Assert.Null(BlogRules.SimilarTo("Writing better clinical notes", "clinical notes", existing));
    }

    // ---------- App ----------

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    /// <summary>Writes an SEO article for a blog brief, or topic ideas for a suggestion request.</summary>
    private sealed class BlogAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public bool IsConfigured => true;
        public string Topics { get; set; } = "[]";

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            if (request.System.StartsWith("You suggest blog topics", StringComparison.Ordinal))
                return Task.FromResult(new AiResult(true, Topics, null, "fake"));
            var topic = request.Messages[0].Text.Split('\n').FirstOrDefault(l => l.StartsWith("Topic: "))?["Topic: ".Length..] ?? "Practice tips";
            var body = $"Practice software helps with {topic.ToLowerInvariant()}.\n\n## Why it matters\n\n" +
                       string.Join(' ', Enumerable.Repeat("Clinics save time with clear processes and good reminders.", 60));
            var json = JsonSerializer.Serialize(new
            {
                headline = topic, body, targetKeyword = "practice software", pageTitle = "Practice software: " + topic[..Math.Min(30, topic.Length)],
                metaDescription = "Practical help for allied health practice owners on " + topic[..Math.Min(40, topic.Length)].ToLowerInvariant() + ".",
                headings = new[] { "Why it matters" }, internalLinks = new[] { "/features" },
            });
            return Task.FromResult(new AiResult(true, json, null, "fake"));
        }
    }

    private sealed class App : IDisposable
    {
        public required BackOfficeFactory Factory { get; init; }
        public required WebApplicationFactory<Program> Web { get; init; }
        public required FakeHttp GitHub { get; init; }
        public required BlogAi Ai { get; init; }

        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = Web.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public async Task<BlogRunResult> Run()
        {
            await using var scope = Web.Services.CreateAsyncScope();
            return await BlogRunner.RunAsync(scope.ServiceProvider, default);
        }

        public void Dispose()
        {
            Web.Dispose();
            Factory.Dispose();
        }
    }

    private static App Create(bool website = true)
    {
        var github = new FakeHttp();
        var factory = new BackOfficeFactory { GitHubHandler = github };
        if (website)
        {
            factory.Settings["Website:GitHub:Token"] = "ghp_test";
            factory.Settings["Website:GitHub:Repository"] = "kavanii/website";
            factory.Settings["Website:SiteUrl"] = "https://kavanii.com.au";
        }
        var ai = new BlogAi();
        var web = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IAiClient>(ai)));
        github.Respond = (method, url, _) =>
            method == HttpMethod.Get && url.Contains("/contents/content/blog?") ? (HttpStatusCode.OK, """[{"type":"file","name":"no-show-reminders-for-physios.md"},{"type":"dir","name":"drafts"}]""", null)
            : method == HttpMethod.Get && url.Contains("/contents/") ? (HttpStatusCode.NotFound, "{}", null)
            : method == HttpMethod.Put ? (HttpStatusCode.Created, """{"commit":{"html_url":"https://github.com/kavanii/website/commit/abc"}}""", null)
            : (HttpStatusCode.NotFound, "{}", null);
        return new App { Factory = factory, Web = web, GitHub = github, Ai = ai };
    }

    private static async Task<HttpClient> SignIn(App a, StaffRole role)
    {
        const string password = "correct-horse-battery-1";
        string email;
        byte[] secret;
        await using (var scope = a.Web.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"blog-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Blog {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
        }
        var client = a.Web.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await Json(step)).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    private static object Settings(int lead = 5, string imageMode = BlogImageModes.Default) => new
    {
        days = new[] { "tue" }, time = "09:00", cadence = "weekly", leadDays = lead, reminderDays = 2, imageMode, monthlyCap = 12,
        reminderEmails = "", paused = false,
    };

    /// <summary>Saves the schedule, approves the Blog campaign it creates, and adds topics.</summary>
    private static async Task<Guid> SetUp(App a, HttpClient m, int lead, params string[] topics)
    {
        Assert.Equal(HttpStatusCode.OK, (await m.PutAsJsonAsync("/api/marketing/blog/settings", Settings(lead))).StatusCode);
        var programId = await a.Db(async db =>
        {
            var s = await db.Set<BlogScheduleSettings>().SingleAsync();
            var p = await db.Set<MarketingProgram>().SingleAsync(x => x.Id == s.ProgramId);
            Assert.Equal(ProgramStatuses.Draft, p.Status); // created as a draft: it needs approval like any campaign
            Assert.Equal(StudioChannels.SeoArticle, p.Channels);
            p.Status = ProgramStatuses.Approved;
            await db.SaveChangesAsync();
            return p.Id;
        });
        foreach (var t in topics)
            Assert.Equal(HttpStatusCode.OK, (await m.PostAsJsonAsync("/api/marketing/blog/topics", new { title = t, keyword = "", notes = "" })).StatusCode);
        return programId;
    }

    private static Task<List<BlogSlot>> Slots(App a) => a.Db(db => db.Set<BlogSlot>().OrderBy(x => x.SlotUtc).ToListAsync());

    // ---------- Flow ----------

    [Fact]
    public async Task Posts_are_drafted_from_accepted_topics_approved_by_a_person_and_published_at_their_slot()
    {
        using var a = Create();
        var marketing = await SignIn(a, StaffRole.Marketing);
        var approver = await SignIn(a, StaffRole.Marketing);
        var programId = await SetUp(a, marketing, 21, "Cutting no-shows with SMS reminders", "Writing faster clinical notes");

        var overview = await Json(await marketing.GetAsync("/api/marketing/blog"));
        Assert.True(overview.GetProperty("checklist").EnumerateArray().All(c => c.GetProperty("ok").GetBoolean()));
        Assert.Equal(8, overview.GetProperty("slots").GetArrayLength());

        // Three Tuesdays fall within the 21-day lead time: two topics, so two drafts and one slot that needs a topic.
        var run = await a.Run();
        Assert.Equal(2, run.Drafted);
        var slots = await Slots(a);
        Assert.NotNull(slots[0].ItemId);
        Assert.NotNull(slots[1].ItemId);
        Assert.Null(slots[2].ItemId);
        Assert.Contains("Needs a topic", slots[2].LastError);
        var brief = a.Ai.Requests.First().Messages[0].Text;
        Assert.Contains("Topic: Cutting no-shows with SMS reminders", brief);
        Assert.Contains("no-show-reminders-for-physios", brief); // the website's own posts are listed to avoid repeats

        var items = await a.Db(db => db.Set<StudioItem>().Where(i => i.ProgramId == programId).ToListAsync());
        Assert.Equal(2, items.Count);
        Assert.All(items, i => Assert.Equal(StudioItemStatuses.InReview, i.Status));
        Assert.Equal(slots[0].SlotUtc, items.Single(i => i.Id == slots[0].ItemId).ScheduledUtc);
        Assert.Equal(BlogTopicStatuses.Used, (await a.Db(db => db.Set<BlogTopic>().FirstAsync(t => t.Title.StartsWith("Cutting")))).Status);

        // Running again drafts nothing new.
        Assert.Equal(0, (await a.Run()).Drafted);

        // The Command centre asks for approval and says topics have run out.
        var candidates = await a.Db(db => BlogRunner.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.Equal(2, candidates.Count(c => c.Source == RecommendationSources.BlogReview));
        Assert.Contains(candidates, c => c.Source == RecommendationSources.BlogTopics);

        // Approve the first. Nothing goes out before its slot.
        var first = slots[0].ItemId!.Value;
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsync($"/api/marketing/studio/items/{first}/approve", null)).StatusCode);
        await a.Run();
        Assert.DoesNotContain(a.GitHub.Requests, r => r.Method == HttpMethod.Put);

        // Its slot arrives (moved into the past here), but publishing is in Advisory: it waits.
        var due = DateTime.UtcNow.AddMinutes(-2);
        await a.Db(async db =>
        {
            (await db.Set<BlogSlot>().FirstAsync(x => x.ItemId == first)).SlotUtc = due;
            (await db.Set<StudioItem>().FirstAsync(i => i.Id == first)).ScheduledUtc = due;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await marketing.PutAsJsonAsync("/api/marketing/automation",
            new { websitePublishingMode = AutomationModes.Advisory })).StatusCode);
        Assert.Equal(0, (await a.Run()).Published);
        Assert.Equal(StudioItemStatuses.Approved, (await a.Db(db => db.Set<StudioItem>().FirstAsync(i => i.Id == first))).Status);

        Assert.Equal(HttpStatusCode.OK, (await marketing.PutAsJsonAsync("/api/marketing/automation",
            new { websitePublishingMode = AutomationModes.Approval })).StatusCode);
        Assert.Equal(1, (await a.Run()).Published);
        var published = await a.Db(db => db.Set<StudioItem>().FirstAsync(i => i.Id == first));
        Assert.Equal(StudioItemStatuses.Queued, published.Status);
        Assert.NotNull(published.PublishedUtc);
        var put = Assert.Single(a.GitHub.Requests, r => r.Method == HttpMethod.Put && r.Url.Contains("/contents/content/blog/"));
        Assert.Contains("cutting-no-shows-with-sms-reminders", put.Url);

        // The second wasn't approved by its slot: it moves to the next free slot and is never published unapproved.
        var second = slots[1].ItemId!.Value;
        var missedAt = DateTime.UtcNow.AddMinutes(-1);
        await a.Db(async db =>
        {
            (await db.Set<BlogSlot>().FirstAsync(x => x.ItemId == second)).SlotUtc = missedAt;
            (await db.Set<StudioItem>().FirstAsync(i => i.Id == second)).ScheduledUtc = missedAt;
            return await db.SaveChangesAsync();
        });
        var result = await a.Run();
        Assert.Equal(1, result.Missed);
        var missedSlot = await a.Db(db => db.Set<BlogSlot>().FirstAsync(x => x.SlotUtc == missedAt));
        Assert.True(missedSlot.Missed);
        var moved = await a.Db(db => db.Set<BlogSlot>().FirstAsync(x => x.Id == missedSlot.MovedToSlotId));
        Assert.Equal(second, moved.ItemId);
        var secondItem = await a.Db(db => db.Set<StudioItem>().FirstAsync(i => i.Id == second));
        Assert.Equal(StudioItemStatuses.InReview, secondItem.Status);
        Assert.Equal(moved.SlotUtc, secondItem.ScheduledUtc);
        Assert.True(moved.SlotUtc > DateTime.UtcNow);
        Assert.Single(a.GitHub.Requests, r => r.Method == HttpMethod.Put && r.Url.Contains("/contents/content/blog/"));
        Assert.Contains(await a.Db(db => BlogRunner.CandidatesAsync(db, DateTime.UtcNow, default)),
            c => c.Source == RecommendationSources.BlogMissed);
    }

    [Fact]
    public async Task Writing_again_uses_the_topic_and_is_capped_and_the_monthly_cap_stops_drafts()
    {
        using var a = Create();
        var marketing = await SignIn(a, StaffRole.Marketing);
        await SetUp(a, marketing, 21, "Cutting no-shows with SMS reminders", "Writing faster clinical notes", "Running a group class");
        await a.Db(async db =>
        {
            (await db.Set<BlogScheduleSettings>().SingleAsync()).MonthlyCap = 1;
            return await db.SaveChangesAsync();
        });
        // Only one draft is allowed this month (unless a month boundary falls in this test's lead time).
        var run = await a.Run();
        Assert.True(run.Drafted >= 1);
        var slots = await Slots(a);
        var limited = slots.Where(x => x.ItemId is null && x.LastError is not null).ToList();
        if (run.Drafted == 1) Assert.Contains(limited, x => x.LastError!.Contains("limit of 1 drafts"));

        var item = slots.First(x => x.ItemId is not null).ItemId!.Value;
        for (var i = 0; i < BlogRules.MaxRewrites; i++)
            Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/studio/items/{item}/regenerate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await marketing.PostAsync($"/api/marketing/studio/items/{item}/regenerate", null)).StatusCode);
        Assert.Contains("Topic: Cutting no-shows with SMS reminders", a.Ai.Requests.Last().Messages[0].Text);
    }

    [Fact]
    public async Task Topics_are_suggested_checked_against_the_website_and_wait_for_a_person()
    {
        using var a = Create();
        var marketing = await SignIn(a, StaffRole.Marketing);
        await SetUp(a, marketing, 5);
        a.Ai.Topics = """
            Here: [{"title": "No-show reminders for physios", "keyword": "physio no-show reminders", "why": "Missed visits cost clinics."},
                   {"title": "The best clinic software, guaranteed", "keyword": "x", "why": "claims"},
                   {"title": "Setting up online bookings", "keyword": "online bookings", "why": "Saves phone time."}]
            """;
        var r = await Json(await marketing.PostAsync("/api/marketing/blog/topics/suggest", null));
        Assert.Equal(2, r.GetProperty("created").GetInt32()); // the one with claims is dropped
        var suggested = await Json(await marketing.GetAsync("/api/marketing/blog/topics?status=suggested"));
        var items = suggested.GetProperty("items").EnumerateArray().ToList();
        var physio = items.Single(i => i.GetProperty("title").GetString() == "No-show reminders for physios");
        Assert.Contains("no-show-reminders-for-physios", physio.GetProperty("similarTo").GetString());

        // Suggested topics aren't written until accepted.
        Assert.Equal(0, (await a.Run()).Drafted);
        var bookings = items.Single(i => i.GetProperty("title").GetString() == "Setting up online bookings").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/blog/topics/{bookings}/accept", null)).StatusCode);
        var accepted = await Json(await marketing.GetAsync("/api/marketing/blog/topics?status=accepted"));
        Assert.Equal(1, accepted.GetProperty("counts").GetProperty("accepted").GetInt32());
    }

    [Fact]
    public async Task Slots_can_be_skipped_pinned_and_drafted_now_and_only_content_editors_change_things()
    {
        using var a = Create();
        var marketing = await SignIn(a, StaffRole.Marketing);
        await SetUp(a, marketing, 5, "Cutting no-shows with SMS reminders", "Writing faster clinical notes");
        await a.Run();
        var slots = await Slots(a);
        var later = slots.Last(); // weeks away: not drafted yet
        Assert.Null(later.ItemId);

        var notes = (await a.Db(db => db.Set<BlogTopic>().FirstAsync(t => t.Title.StartsWith("Writing")))).Id;
        Assert.Equal(HttpStatusCode.OK, (await marketing.PutAsJsonAsync($"/api/marketing/blog/slots/{later.Id}/topic", new { topicId = notes })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/blog/slots/{later.Id}/draft-now", null)).StatusCode);
        var drafted = await a.Db(db => db.Set<BlogSlot>().FirstAsync(x => x.Id == later.Id));
        Assert.Equal(notes, drafted.TopicId);
        Assert.NotNull(drafted.ItemId);
        Assert.Equal(HttpStatusCode.Conflict, (await marketing.PostAsync($"/api/marketing/blog/slots/{later.Id}/skip", null)).StatusCode);

        var empty = (await Slots(a)).First(x => x.ItemId is null && x.SlotUtc > DateTime.UtcNow);
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/blog/slots/{empty.Id}/skip", null)).StatusCode);
        Assert.True((await a.Db(db => db.Set<BlogSlot>().FirstAsync(x => x.Id == empty.Id))).Skipped);

        var sales = await SignIn(a, StaffRole.Sales);
        var view = await sales.GetAsync("/api/marketing/blog");
        if (view.StatusCode == HttpStatusCode.OK) Assert.False((await Json(view)).GetProperty("canManage").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/blog/settings", Settings())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/blog/topics", new { title = "A sales topic", keyword = "", notes = "" })).StatusCode);
    }

    [Fact]
    public async Task Bad_settings_are_refused_and_nothing_runs_until_saved()
    {
        using var a = Create(website: false);
        var marketing = await SignIn(a, StaffRole.Marketing);
        Assert.Equal(0, (await a.Run()).Drafted);
        Assert.Empty(await Slots(a));
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/blog/settings",
            new { days = Array.Empty<string>(), time = "09:00", cadence = "weekly" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await marketing.PutAsJsonAsync("/api/marketing/blog/settings",
            new { days = new[] { "tue" }, time = "09:00", cadence = "weekly", reminderEmails = "not an email" })).StatusCode);
        var overview = await Json(await marketing.GetAsync("/api/marketing/blog"));
        Assert.False(overview.GetProperty("settings").GetProperty("enabled").GetBoolean());
        await SetUp(a, marketing, 5, "Cutting no-shows with SMS reminders");
        var ready = await Json(await marketing.GetAsync("/api/marketing/blog"));
        var website = ready.GetProperty("checklist").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "website");
        Assert.False(website.GetProperty("ok").GetBoolean());
    }
}
