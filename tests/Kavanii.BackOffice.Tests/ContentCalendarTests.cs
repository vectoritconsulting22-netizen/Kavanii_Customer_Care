using System.Net;
using System.Net.Http.Json;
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

/// <summary>The content calendar (what is scheduled, moving things) and turning a blog post into social drafts.</summary>
public sealed class ContentCalendarTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private sealed class SocialAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public bool IsConfigured => true;

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            var channel = request.System.Contains("Instagram caption") ? "Instagram" : request.System.Contains("LinkedIn post") ? "LinkedIn" : "Facebook";
            var json = JsonSerializer.Serialize(new { headline = $"{channel} headline", body = $"{channel} post about reminders.", hashtags = new[] { "#physio" }, cta = "Read more" });
            return Task.FromResult(new AiResult(true, json, null, "fake"));
        }
    }

    private async Task<Guid> Program(string name, string channels, string status = ProgramStatuses.Approved, bool paused = false,
        DateOnly? start = null, DateOnly? end = null, string? mode = null) =>
        await factory.WithDb(async db =>
        {
            var p = new MarketingProgram
            {
                Name = name + " " + Guid.NewGuid().ToString("N")[..5], Channels = channels, Status = status, Paused = paused,
                StartDate = start, EndDate = end, ContentMode = mode, CallToAction = "Book a demo", CreatedBy = "Test",
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            };
            db.Set<MarketingProgram>().Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });

    private async Task<Guid> Item(Guid program, string channel, string status, DateTime? scheduled = null, DateTime? published = null,
        string? url = null, string? body = null)
    {
        return await factory.WithDb(async db =>
        {
            var i = new StudioItem
            {
                ProgramId = program, Channel = channel, Status = status, ScheduledUtc = scheduled, PublishedUtc = published,
                PublishedUrl = url, Headline = "Headline " + channel, Body = body ?? "Body", CreatedBy = "Test",
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            };
            db.Set<StudioItem>().Add(i);
            await db.SaveChangesAsync();
            return i.Id;
        });
    }

    private static async Task<JsonElement> Calendar(HttpClient c, string from, string to, Guid? campaign = null, string? channel = null)
    {
        var r = await c.GetAsync($"/api/marketing/calendar?from={from}&to={to}" + (campaign is { } k ? $"&campaign={k}" : "") +
                                 (channel is null ? "" : $"&channel={channel}"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await Json(r);
    }

    // ---------- Calendar ----------

    [Fact]
    public async Task Calendar_shows_items_slots_campaigns_in_sydney_time()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        // 2030-03-05 22:30 UTC is 09:30 on Wednesday 6 March in Sydney (daylight saving).
        var p = await Program("Cal", "linkedin,facebook", start: new DateOnly(2030, 3, 4), end: new DateOnly(2030, 3, 30));
        var li = await Item(p, "linkedin", StudioItemStatuses.Approved, scheduled: new DateTime(2030, 3, 5, 22, 30, 0, DateTimeKind.Utc));
        var fb = await Item(p, "facebook", StudioItemStatuses.Queued, scheduled: new DateTime(2030, 3, 7, 1, 0, 0, DateTimeKind.Utc),
            published: new DateTime(2030, 3, 7, 1, 5, 0, DateTimeKind.Utc));
        var cancelled = await Item(p, "linkedin", StudioItemStatuses.Cancelled, scheduled: new DateTime(2030, 3, 8, 1, 0, 0, DateTimeKind.Utc));
        var slotItem = await Item(p, "seo-article", StudioItemStatuses.Approved, scheduled: new DateTime(2030, 3, 11, 22, 0, 0, DateTimeKind.Utc));
        await factory.WithDb(async db =>
        {
            db.Set<BlogSlot>().Add(new BlogSlot { SlotUtc = new DateTime(2030, 3, 11, 22, 0, 0, DateTimeKind.Utc), ItemId = slotItem, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.Set<BlogSlot>().Add(new BlogSlot { SlotUtc = new DateTime(2030, 3, 18, 22, 0, 0, DateTimeKind.Utc), Skipped = true, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.Set<BlogSlot>().Add(new BlogSlot { SlotUtc = new DateTime(2030, 3, 25, 22, 0, 0, DateTimeKind.Utc), CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });

        var all = await Calendar(m, "2030-03-04", "2030-03-31");
        Assert.Equal("Australia/Sydney", all.GetProperty("timeZone").GetString());
        var entries = all.GetProperty("entries").EnumerateArray().ToList();
        var liE = entries.Single(e => e.GetProperty("itemId").ValueKind == JsonValueKind.String && e.GetProperty("itemId").GetGuid() == li);
        Assert.Equal("2030-03-06", liE.GetProperty("date").GetString());
        Assert.Equal("2030-03-06T09:30", liE.GetProperty("local").GetString());
        Assert.True(liE.GetProperty("canMove").GetBoolean());
        var fbE = entries.Single(e => e.GetProperty("itemId").ValueKind == JsonValueKind.String && e.GetProperty("itemId").GetGuid() == fb);
        Assert.Equal("published", fbE.GetProperty("status").GetString());
        Assert.False(fbE.GetProperty("canMove").GetBoolean());
        Assert.DoesNotContain(entries, e => e.GetProperty("itemId").ValueKind == JsonValueKind.String && e.GetProperty("itemId").GetGuid() == cancelled);

        // The slot's post is shown once, as the slot; skipped and empty slots show too.
        var slots = entries.Where(e => e.GetProperty("kind").GetString() == "blog-slot").ToList();
        Assert.Equal(3, slots.Count);
        Assert.Equal(["approved", "skipped", "empty"], slots.Select(s => s.GetProperty("status").GetString()).ToArray());
        Assert.All(slots, s => Assert.False(s.GetProperty("canMove").GetBoolean()));
        Assert.Single(entries, e => e.GetProperty("itemId").ValueKind == JsonValueKind.String && e.GetProperty("itemId").GetGuid() == slotItem);

        // Campaign start and end dates.
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "campaign-start" && e.GetProperty("campaignId").GetGuid() == p);
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "campaign-end" && e.GetProperty("date").GetString() == "2030-03-30");

        // Filters.
        var onlyFb = (await Calendar(m, "2030-03-04", "2030-03-31", p, "facebook")).GetProperty("entries").EnumerateArray().ToList();
        Assert.All(onlyFb.Where(e => e.GetProperty("kind").GetString() == "content"), e => Assert.Equal("facebook", e.GetProperty("channel").GetString()));
        Assert.Contains(onlyFb, e => e.GetProperty("kind").GetString() == "campaign-start");
        Assert.DoesNotContain(onlyFb, e => e.GetProperty("kind").GetString() == "blog-slot");
        var week = (await Calendar(m, "2030-03-04", "2030-03-10", p)).GetProperty("entries").EnumerateArray().ToList();
        Assert.DoesNotContain(week, e => e.GetProperty("date").GetString()!.CompareTo("2030-03-10") > 0);

        Assert.Equal(HttpStatusCode.BadRequest, (await m.GetAsync("/api/marketing/calendar?from=2030-01-01&to=2030-12-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await m.GetAsync("/api/marketing/calendar?from=nope")).StatusCode);
    }

    [Fact]
    public async Task Late_evening_belongs_to_the_next_sydney_day_and_ab_tests_and_emails_show()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var p = await Program("Edge", "linkedin");
        // 14:30 UTC on 1 July is 00:30 on 2 July in Sydney (winter, AEST).
        await Item(p, "linkedin", StudioItemStatuses.Draft, scheduled: new DateTime(2031, 7, 1, 14, 30, 0, DateTimeKind.Utc));
        await factory.WithDb(async db =>
        {
            db.Set<AbTest>().Add(new AbTest { Name = "Hero test", Slug = "hero-" + Guid.NewGuid().ToString("N")[..5], CreatedBy = "t", CreatedUtc = DateTime.UtcNow,
                StartedUtc = new DateTime(2031, 7, 3, 2, 0, 0, DateTimeKind.Utc), Status = AbTestStatuses.Running });
            db.Set<MarketingBatch>().Add(new MarketingBatch { Tag = "trial", Channel = "email", Sent = 12, Simulated = true, CreatedBy = "t",
                CreatedUtc = new DateTime(2031, 7, 4, 2, 0, 0, DateTimeKind.Utc), CampaignId = p, CampaignName = "x" });
            await db.SaveChangesAsync();
            return 0;
        });
        var cal = await Calendar(m, "2031-07-01", "2031-07-07");
        var entries = cal.GetProperty("entries").EnumerateArray().ToList();
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "content" && e.GetProperty("date").GetString() == "2031-07-02" &&
                                      e.GetProperty("local").GetString() == "2031-07-02T00:30");
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "ab-test" && e.GetProperty("title").GetString()!.Contains("Hero test"));
        Assert.Contains(entries, e => e.GetProperty("kind").GetString() == "email" && e.GetProperty("title").GetString()!.Contains("12 sent"));
    }

    // ---------- Reschedule ----------

    [Fact]
    public async Task Reschedule_works_for_unqueued_items_and_keeps_the_rules()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var p = await Program("Move", "linkedin");
        var future = DateTime.UtcNow.AddDays(10);
        var approved = await Item(p, "linkedin", StudioItemStatuses.Approved, scheduled: future);
        var queued = await Item(p, "linkedin", StudioItemStatuses.Queued, scheduled: future);

        var moved = await m.PostAsJsonAsync($"/api/marketing/studio/items/{approved}/schedule", new { scheduledUtc = future.AddDays(1) });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal("approved", (await Json(moved)).GetProperty("item").GetProperty("status").GetString()); // moving doesn't reopen approval
        Assert.Equal(HttpStatusCode.BadRequest, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{approved}/schedule",
            new { scheduledUtc = DateTime.UtcNow.AddDays(-1) })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{queued}/schedule",
            new { scheduledUtc = future.AddDays(1) })).StatusCode);

        var cal = await Calendar(m, DateOnly.FromDateTime(future).AddDays(-2).ToString("yyyy-MM-dd"), DateOnly.FromDateTime(future).AddDays(5).ToString("yyyy-MM-dd"), p);
        var queuedEntry = cal.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("itemId").ValueKind == JsonValueKind.String && e.GetProperty("itemId").GetGuid() == queued);
        Assert.False(queuedEntry.GetProperty("canMove").GetBoolean());
    }

    [Fact]
    public async Task Viewers_can_see_the_calendar_but_not_move_or_repurpose()
    {
        var viewer = await factory.SignedInClient(StaffRole.Sales);
        var p = await Program("View", "linkedin");
        var item = await Item(p, "linkedin", StudioItemStatuses.Approved, scheduled: DateTime.UtcNow.AddDays(5));
        var article = await Item(p, "seo-article", StudioItemStatuses.Approved);
        Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync("/api/marketing/calendar")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/marketing/studio/items/{item}/schedule", new { scheduledUtc = DateTime.UtcNow.AddDays(6) })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin" } })).StatusCode);
    }

    // ---------- Repurpose ----------

    private const string Article = "# Cut no-shows\n\nMissed appointments cost a **physio clinic** real money. Reminders help patients turn up, and [our guide](https://kavanii.com.au/x) shows how.\n\n## More\n\nSecond paragraph.";

    [Fact]
    public async Task Repurpose_with_ai_makes_three_drafts_that_still_need_approval()
    {
        var ai = new SocialAi();
        using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IAiClient>(ai)));
        var marketing = await SignInApp(app, StaffRole.Marketing);
        var other = await SignInApp(app, StaffRole.Marketing);
        var program = await Program("Social", "seo-article,linkedin,facebook,instagram");
        var image = await factory.WithDb(async db =>
        {
            var img = new MarketingImage { FileName = "a.png", ContentType = "image/png", Data = [1], Sha256 = Guid.NewGuid().ToString("N"), SizeBytes = 1, AltText = "alt", CreatedBy = "t", CreatedUtc = DateTime.UtcNow };
            db.Set<MarketingImage>().Add(img);
            await db.SaveChangesAsync();
            return img.Id;
        });
        var article = await Item(program, "seo-article", StudioItemStatuses.Queued, published: DateTime.UtcNow, url: "https://kavanii.com.au/blog/no-shows", body: Article);
        await factory.WithDb(async db => { (await db.Set<StudioItem>().FirstAsync(i => i.Id == article)).ImageId = image; await db.SaveChangesAsync(); return 0; });

        var r = await marketing.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin", "facebook", "instagram" } });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Equal(3, body.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("note").ValueKind);
        Assert.Equal(3, ai.Requests.Count);

        var drafts = await factory.WithDb(db => db.Set<StudioItem>().AsNoTracking().Where(i => i.SourceItemId == article).ToListAsync());
        Assert.Equal(3, drafts.Count);
        Assert.All(drafts, d =>
        {
            Assert.Equal(StudioItemStatuses.Draft, d.Status);
            Assert.Equal(CopySources.Ai, d.CopySource);
            Assert.Equal("https://kavanii.com.au/blog/no-shows", d.LandingUrl);
            Assert.Equal(image, d.ImageId);
            Assert.Equal(program, d.ProgramId);
        });

        // Approval still applies: a draft can't be approved without review, and not by whoever sent it.
        var id = drafts[0].Id;
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync($"/api/marketing/studio/items/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await marketing.PostAsync($"/api/marketing/studio/items/{id}/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await marketing.PostAsync($"/api/marketing/studio/items/{id}/approve", null)).StatusCode);

        // The same post can't be turned into the same channel twice.
        Assert.Equal(HttpStatusCode.Conflict, (await marketing.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin" } })).StatusCode);

        var audit = await factory.WithDb(db => db.AuditEvents.Where(a => a.Target == $"content {article}").Select(a => a.Detail).ToListAsync());
        Assert.Contains(audit, d => d != null && d.StartsWith("repurpose"));
    }

    [Fact]
    public async Task Repurpose_without_ai_uses_the_headline_and_first_paragraph_and_says_so()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var program = await Program("NoAi", "seo-article,facebook");
        var article = await Item(program, "seo-article", StudioItemStatuses.Approved, body: Article); // approved, not live yet
        var r = await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "facebook" } });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await Json(r);
        Assert.Contains("AI isn't set up", body.GetProperty("note").GetString());
        Assert.Contains("isn't live yet", body.GetProperty("warning").GetString());
        var draft = await factory.WithDb(db => db.Set<StudioItem>().AsNoTracking().SingleAsync(i => i.SourceItemId == article));
        Assert.Equal(CopySources.User, draft.CopySource);
        Assert.Equal("Headline seo-article", draft.Headline);
        Assert.StartsWith("Missed appointments cost a physio clinic real money.", draft.Body);
        Assert.DoesNotContain("**", draft.Body);
        Assert.DoesNotContain("Second paragraph", draft.Body);
        Assert.Null(draft.LandingUrl);
    }

    [Fact]
    public async Task Repurpose_names_missing_channels_and_never_changes_an_approved_campaign()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var blogOnly = await Program("BlogOnly", "seo-article");
        var social = await Program("SocialAll", "linkedin,facebook,instagram");
        var linkedinOnly = await Program("LiOnly", "linkedin");
        var draftCampaign = await Program("Unapproved", "linkedin,facebook,instagram", status: ProgramStatuses.Draft);
        var pausedCampaign = await Program("Paused", "linkedin,facebook,instagram", paused: true);
        var article = await Item(blogOnly, "seo-article", StudioItemStatuses.Approved, body: Article);

        var refused = await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin", "instagram" } });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await Json(refused);
        Assert.Equal("channels_missing", problem.GetProperty("code").GetString());
        Assert.Contains("LinkedIn, Instagram", problem.GetProperty("title").GetString());
        var alt = problem.GetProperty("alternatives").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(social, alt);
        Assert.DoesNotContain(linkedinOnly, alt);
        Assert.DoesNotContain(draftCampaign, alt);
        Assert.DoesNotContain(pausedCampaign, alt);
        Assert.Equal("seo-article", await factory.WithDb(async db => (await db.Set<MarketingProgram>().AsNoTracking().SingleAsync(p => p.Id == blogOnly)).Channels));
        Assert.Equal(0, await factory.WithDb(db => db.Set<StudioItem>().CountAsync(i => i.SourceItemId == article)));

        // Not approved or paused campaigns are refused; an approved one that has the channels works.
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin" }, campaignId = draftCampaign })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin" }, campaignId = pausedCampaign })).StatusCode);
        var ok = await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "linkedin", "instagram" }, campaignId = social });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal(2, await factory.WithDb(db => db.Set<StudioItem>().CountAsync(i => i.SourceItemId == article && i.ProgramId == social)));

        // The options show who could take it.
        var options = await Json(await m.GetAsync($"/api/marketing/studio/items/{article}/repurpose-options"));
        Assert.True(options.GetProperty("canRepurpose").GetBoolean());
        Assert.Equal(2, options.GetProperty("existing").GetArrayLength());
    }

    [Fact]
    public async Task Only_approved_or_published_articles_can_be_repurposed()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var program = await Program("Only", "seo-article,linkedin");
        var draft = await Item(program, "seo-article", StudioItemStatuses.Draft, body: Article);
        var social = await Item(program, "linkedin", StudioItemStatuses.Approved);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{draft}/repurpose", new { channels = new[] { "linkedin" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{social}/repurpose", new { channels = new[] { "linkedin" } })).StatusCode);
        var article = await Item(program, "seo-article", StudioItemStatuses.Approved, body: Article);
        Assert.Equal(HttpStatusCode.BadRequest, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = Array.Empty<string>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await m.PostAsJsonAsync($"/api/marketing/studio/items/{article}/repurpose", new { channels = new[] { "email" } })).StatusCode);
    }

    [Fact]
    public void Excerpt_skips_headings_and_cuts_at_a_word()
    {
        Assert.Equal("Hello world.", ContentCalendarRules.Excerpt("# Title\n\nHello **world**.\n\nNext", 100));
        var cut = ContentCalendarRules.Excerpt("one two three four five six seven eight nine ten", 20);
        Assert.EndsWith("…", cut);
        Assert.True(cut.Length <= 21);
        Assert.Equal("", ContentCalendarRules.Excerpt("# Only a heading", 50));
    }

    private static async Task<HttpClient> SignInApp(WebApplicationFactory<Program> app, StaffRole role)
    {
        const string password = "correct-horse-battery-1";
        string email;
        byte[] secret;
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"cal-{Guid.NewGuid():N}@kavanii.test", Name = $"Cal {role}", Role = role, CreatedUtc = DateTime.UtcNow,
                MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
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
        (await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }
}
