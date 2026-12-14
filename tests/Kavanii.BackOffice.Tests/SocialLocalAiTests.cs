using System.Net;
using System.Net.Http.Json;
using System.Text;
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

/// <summary>A pretend LinkedIn, Meta, Google or GitHub: records every request and answers from <see cref="Respond"/>.</summary>
public sealed class FakeHttp : HttpMessageHandler
{
    public sealed record Call(HttpMethod Method, string Url, Dictionary<string, string> Headers, string Body, string? ContentType);

    public List<Call> Requests { get; } = [];

    /// <summary>(method, url, body) → (status, JSON body, extra response headers).</summary>
    public Func<HttpMethod, string, string, (HttpStatusCode Status, string Body, Dictionary<string, string>? Headers)> Respond { get; set; } =
        (_, _, _) => (HttpStatusCode.NotFound, "{}", null);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var url = request.RequestUri!.AbsoluteUri;
        lock (Requests)
            Requests.Add(new Call(request.Method, url,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase), body,
                request.Content?.Headers.ContentType?.MediaType));
        if (url.StartsWith(GoogleAuth.TokenUrl))
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"fake-token","expires_in":3600}""", Encoding.UTF8, "application/json"),
            };
        var (status, json, headers) = Respond(request.Method, url, body);
        var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        foreach (var (k, v) in headers ?? []) response.Headers.TryAddWithoutValidation(k, v);
        return response;
    }
}

/// <summary>Social publishing (LinkedIn, Facebook, Instagram), Google Business Profile and AI visibility signals.</summary>
public sealed class SocialLocalAiTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static readonly byte[] TinyPng = MediaRules.Png(2, 3, (_, _) => (10, 20, 30));

    private static readonly Dictionary<string, string?> LinkedIn = new()
    {
        ["LinkedIn:AccessToken"] = "li-secret-token", ["LinkedIn:OrganizationId"] = "555",
    };

    private static readonly Dictionary<string, string?> Meta = new()
    {
        ["Meta:PageAccessToken"] = "meta-secret-token", ["Meta:PageId"] = "100", ["Meta:InstagramAccountId"] = "178",
        ["Marketing:PublicBaseUrl"] = "https://backoffice.kavanii.test",
    };

    private static readonly Dictionary<string, string?> Gbp = new()
    {
        ["GoogleBusiness:Eligible"] = "true", ["GoogleBusiness:ClientId"] = "cid", ["GoogleBusiness:ClientSecret"] = "csecret",
        ["GoogleBusiness:RefreshToken"] = "rt", ["GoogleBusiness:AccountId"] = "123", ["GoogleBusiness:LocationId"] = "456",
    };

    // ---------- App ----------

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    private sealed class TestAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public bool IsConfigured => true;

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(new AiResult(true, "Thanks for the question! Email hello@kavanii.com.au and we'll help.", null, "fake"));
        }
    }

    private sealed class App : IDisposable
    {
        public required BackOfficeFactory Factory { get; init; }
        public required WebApplicationFactory<Program> Web { get; init; }
        public required FakeHttp Social { get; init; }
        public required FakeHttp Google { get; init; }
        public required FakeHttp GitHub { get; init; }
        public required FakeSeoSite Site { get; init; }
        public required TestAi Ai { get; init; }

        public async Task<T> Db<T>(Func<BackOfficeDbContext, Task<T>> action)
        {
            await using var scope = Web.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
        }

        public void Dispose()
        {
            Web.Dispose();
            Factory.Dispose();
        }
    }

    private static App Create(params Dictionary<string, string?>[] settings)
    {
        var github = new FakeHttp();
        var factory = new BackOfficeFactory { GitHubHandler = github };
        factory.Settings["Seo:DelayMs"] = "0";
        foreach (var set in settings) foreach (var (k, v) in set) factory.Settings[k] = v;
        var social = new FakeHttp();
        var google = new FakeHttp();
        var site = new FakeSeoSite();
        var ai = new TestAi();
        var web = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddHttpClient(SocialPublisher.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(social));
            s.AddHttpClient(MarketingSetup.GoogleHttpClient).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(google));
            s.AddSingleton<ISeoHttp>(site);
            s.AddSingleton<ISeoHostResolver>(new FakeSeoResolver());
            s.AddSingleton<IAiClient>(ai);
        }));
        return new App { Factory = factory, Web = web, Social = social, Google = google, GitHub = github, Site = site, Ai = ai };
    }

    private static async Task<(HttpClient Client, Guid Id)> SignIn(App a, StaffRole role)
    {
        string email;
        byte[] secret;
        Guid id;
        const string password = "correct-horse-battery-1";
        await using (var scope = a.Web.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            secret = Totp.NewSecret();
            var user = new StaffUser
            {
                Email = $"social-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Social {role}",
                Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true, MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
            email = user.Email;
            id = user.Id;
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
        return (client, id);
    }

    /// <summary>An approved campaign with one approved item for <paramref name="channel"/>.</summary>
    private static Task<Guid> SeedItem(App a, string channel, bool image = false, DateTime? scheduled = null) => a.Db(async db =>
    {
        var now = DateTime.UtcNow;
        var program = new MarketingProgram
        {
            Name = "Winter no-shows", Status = ProgramStatuses.Approved, Channels = channel, LandingUrl = "https://kavanii.com.au/start",
            CallToAction = "Book a demo", CreatedBy = "Test", CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<MarketingProgram>().Add(program);
        Guid? imageId = null;
        if (image)
        {
            var img = new MarketingImage
            {
                FileName = "photo.png", ContentType = "image/png", Data = TinyPng, Sha256 = new string('a', 64), SizeBytes = TinyPng.Length,
                Width = 2, Height = 3, AltText = "A physio at reception", CreatedBy = "Test", CreatedUtc = now, UpdatedUtc = now,
            };
            db.Set<MarketingImage>().Add(img);
            imageId = img.Id;
        }
        var item = new StudioItem
        {
            ProgramId = program.Id, Channel = channel, Headline = "Fewer no-shows", Body = "Reminders that cut no-shows (really).",
            ShortBody = "Reminders that cut no-shows.", Hashtags = "#physio", ImageId = imageId,
            ImageSource = image ? ImageSources.User : ImageSources.None, Status = StudioItemStatuses.Approved, ScheduledUtc = scheduled,
            CreatedBy = "Test", CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<StudioItem>().Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    });

    private static Task<StudioItem> Item(App a, Guid id) => a.Db(db => db.Set<StudioItem>().AsNoTracking().FirstAsync(i => i.Id == id));

    // ---------- Social publishing ----------

    [Fact]
    public async Task LinkedIn_posts_approved_content_with_its_image_and_records_the_post()
    {
        using var a = Create(LinkedIn);
        a.Social.Respond = (method, url, _) =>
            url.Contains("images?action=initializeUpload")
                ? (HttpStatusCode.OK, """{"value":{"uploadUrl":"https://www.linkedin.com/dms-uploads/abc","image":"urn:li:image:C1"}}""", null)
            : url.StartsWith("https://www.linkedin.com/dms-uploads/") ? (HttpStatusCode.Created, "", null)
            : url.EndsWith("/rest/posts") ? (HttpStatusCode.Created, "", new() { ["x-restli-id"] = "urn:li:share:999" })
            : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.LinkedIn, image: true);

        var queued = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null));
        Assert.StartsWith("Posted to LinkedIn", queued.GetProperty("message").GetString());

        var item = await Item(a, id);
        Assert.Equal(StudioItemStatuses.Queued, item.Status);
        Assert.Equal("https://www.linkedin.com/feed/update/urn:li:share:999/", item.PublishedUrl);
        Assert.Null(item.PublishError);
        var pub = await a.Db(db => db.Set<SocialPublication>().SingleAsync(p => p.StudioItemId == id));
        Assert.Equal("urn:li:share:999", pub.PlatformPostId);

        var post = a.Social.Requests.Single(r => r.Url.EndsWith("/rest/posts"));
        Assert.Equal("Bearer li-secret-token", post.Headers["Authorization"]);
        Assert.Equal(SocialSettings.DefaultLinkedInVersion, post.Headers["LinkedIn-Version"]);
        var body = JsonDocument.Parse(post.Body).RootElement;
        Assert.Equal("urn:li:organization:555", body.GetProperty("author").GetString());
        Assert.Equal("urn:li:image:C1", body.GetProperty("content").GetProperty("media").GetProperty("id").GetString());
        var commentary = body.GetProperty("commentary").GetString()!;
        Assert.Contains("\\(really\\)", commentary); // little-text escaping
        Assert.Contains("{hashtag|\\#|physio}", commentary);
        Assert.Contains(@"utm\_source=linkedin", commentary); // the tracked link rides in the text with an image (escaped)
        Assert.Contains(a.Social.Requests, r => r.Method == HttpMethod.Put && r.ContentType == "image/png");
        Assert.DoesNotContain(a.Social.Requests, r => r.Url.Contains("li-secret-token"));

        // Posted once only.
        var again = await m.PostAsync($"/api/marketing/studio/items/{id}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Single(a.Social.Requests, r => r.Url.EndsWith("/rest/posts"));
    }

    [Fact]
    public async Task Without_credentials_posting_is_simulated_says_so_and_is_never_posted_later()
    {
        using var a = Create();
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook);
        var queued = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null));
        Assert.Contains("simulation", queued.GetProperty("message").GetString());
        var item = await Item(a, id);
        Assert.StartsWith("Simulated:", item.PublishError);
        Assert.Empty(a.Social.Requests);

        // Retrying needs the connection.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await m.PostAsync($"/api/marketing/studio/items/{id}/publish", null)).StatusCode);

        // The overview shows it as simulated; the command centre suggests posting it for real.
        var overview = await Json(await m.GetAsync("/api/marketing/social"));
        Assert.Equal("simulated", overview.GetProperty("posts")[0].GetProperty("state").GetString());
        Assert.False(overview.GetProperty("networks")[1].GetProperty("connected").GetBoolean());
        var candidates = await a.Db(db => SocialPublishing.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.Contains(candidates, c => c.SourceKey == $"social-post:{id}" && c.Action.Contains("for real"));
    }

    [Fact]
    public async Task Facebook_failures_are_visible_and_retryable_and_the_stop_halts_posting()
    {
        using var a = Create(Meta);
        var fail = true;
        a.Social.Respond = (_, url, _) => fail
            ? (HttpStatusCode.BadRequest, """{"error":{"message":"Invalid parameter","code":100}}""", null)
            : url.EndsWith("/100/feed") ? (HttpStatusCode.OK, """{"id":"100_777"}""", null) : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook);

        var queued = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null));
        Assert.Contains("posting to Facebook failed", queued.GetProperty("message").GetString());
        Assert.Contains("Facebook answered 400. Invalid parameter", (await Item(a, id)).PublishError);
        var candidates = await a.Db(db => SocialPublishing.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.Contains(candidates, c => c.SourceKey == $"social-post:{id}" && c.Impact == RecommendationImpacts.High);

        // The emergency stop: nothing goes out, and it says why.
        await a.Db(async db =>
        {
            var settings = await db.Set<AutomationSettings>().FirstOrDefaultAsync();
            if (settings is null) db.Set<AutomationSettings>().Add(settings = new AutomationSettings());
            settings.StopPublishing = true;
            settings.StopReason = "Checking a complaint";
            return await db.SaveChangesAsync();
        });
        fail = false;
        var before = a.Social.Requests.Count;
        var stopped = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/publish", null));
        Assert.StartsWith("Posting failed", stopped.GetProperty("message").GetString());
        Assert.Equal(before, a.Social.Requests.Count);

        await a.Db(async db =>
        {
            (await db.Set<AutomationSettings>().FirstAsync()).StopPublishing = false;
            return await db.SaveChangesAsync();
        });
        var retried = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/publish", null));
        Assert.Contains("Posted to Facebook", retried.GetProperty("message").GetString());
        var item = await Item(a, id);
        Assert.Equal("https://www.facebook.com/100_777", item.PublishedUrl);
        Assert.Null(item.PublishError);
        var feed = a.Social.Requests.Last(r => r.Url.EndsWith("/100/feed"));
        Assert.Contains("message=", feed.Body);
        Assert.Contains("link=https%3A%2F%2Fkavanii.com.au%2Fstart", feed.Body);
        Assert.Equal("Bearer meta-secret-token", feed.Headers["Authorization"]);
        Assert.Equal(3, (await a.Db(db => db.Set<SocialPublication>().SingleAsync())).Attempts);
    }

    [Fact]
    public async Task Scheduled_posts_wait_for_their_time_and_advisory_mode()
    {
        using var a = Create(Meta);
        a.Social.Respond = (_, url, _) => url.EndsWith("/100/feed") ? (HttpStatusCode.OK, """{"id":"100_1"}""", null) : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook, scheduled: DateTime.UtcNow.AddHours(2));
        var queued = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null));
        Assert.StartsWith("Queued. It posts to Facebook", queued.GetProperty("message").GetString());
        Assert.Empty(a.Social.Requests);

        async Task<int> RunDue()
        {
            await using var scope = a.Web.Services.CreateAsyncScope();
            return await SocialPublishing.PublishDueAsync(scope.ServiceProvider, default);
        }
        Assert.Equal(0, await RunDue()); // not yet
        await a.Db(async db =>
        {
            (await db.Set<StudioItem>().FirstAsync(i => i.Id == id)).ScheduledUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.OK, (await m.PutAsJsonAsync("/api/marketing/automation",
            new { socialPublishingMode = AutomationModes.Advisory })).StatusCode);
        var automation = await Json(await m.GetAsync("/api/marketing/automation"));
        Assert.Contains(automation.GetProperty("activities").EnumerateArray(),
            x => x.GetProperty("key").GetString() == "social-publishing" && x.GetProperty("mode").GetString() == "advisory");
        Assert.Equal(0, await RunDue()); // advisory holds it
        await m.PutAsJsonAsync("/api/marketing/automation", new { socialPublishingMode = AutomationModes.Approval });
        Assert.Equal(1, await RunDue());
        Assert.Equal(0, await RunDue()); // never twice
        Assert.Equal("https://www.facebook.com/100_1", (await Item(a, id)).PublishedUrl);
        Assert.Contains(await a.Db(db => db.AuditEvents.Select(e => e.Detail).ToListAsync()), d => d != null && d.Contains("posted to facebook (scheduled)"));
    }

    [Fact]
    public async Task Posting_by_hand_gives_the_words_and_records_the_link_without_touching_the_network()
    {
        using var a = Create();
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook, image: true);

        var kit = await Json(await m.GetAsync($"/api/marketing/studio/items/{id}/post-kit"));
        Assert.False(kit.GetProperty("connected").GetBoolean());
        Assert.True(kit.GetProperty("canPost").GetBoolean());
        var text = kit.GetProperty("text").GetString()!;
        Assert.Contains("Reminders that cut no-shows (really).", text);
        Assert.Contains("#physio", text);
        Assert.Contains("utm_source=facebook", text); // the tracked link goes in the words when posting by hand
        Assert.StartsWith("/api/marketing/media/", kit.GetProperty("imageUrl").GetString());
        Assert.StartsWith("https://business.facebook.com/", kit.GetProperty("openUrl").GetString());

        // The link must be an https post address on the right network.
        foreach (var bad in new[] { "", "http://www.facebook.com/kavanii/posts/1", "https://www.linkedin.com/feed/update/1", "https://www.facebook.com/", "https://evilfacebook.com/x" })
            Assert.Equal(HttpStatusCode.BadRequest,
                (await m.PostAsJsonAsync($"/api/marketing/studio/items/{id}/mark-posted", new { url = bad })).StatusCode);

        var marked = await m.PostAsJsonAsync($"/api/marketing/studio/items/{id}/mark-posted", new { url = "https://www.facebook.com/kavanii/posts/123" });
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        Assert.Contains("Recorded as posted to Facebook", (await Json(marked)).GetProperty("message").GetString());
        var item = await Item(a, id);
        Assert.Equal(StudioItemStatuses.Queued, item.Status);
        Assert.Equal("https://www.facebook.com/kavanii/posts/123", item.PublishedUrl);
        Assert.NotNull(item.PublishedUtc);
        Assert.Null(item.PublishError);
        Assert.Empty(a.Social.Requests);

        var overview = await Json(await m.GetAsync("/api/marketing/social"));
        Assert.Equal("posted-by-hand", overview.GetProperty("posts")[0].GetProperty("state").GetString());
        var candidates = await a.Db(db => SocialPublishing.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.DoesNotContain(candidates, c => c.SourceKey == $"social-post:{id}");
        Assert.Contains(await a.Db(db => db.AuditEvents.Select(e => e.Detail).ToListAsync()),
            d => d != null && d.Contains("posted by hand on facebook"));

        // The link can be corrected, and the record undone (nothing changes on the network).
        var fixedLink = await Json(await m.PostAsJsonAsync($"/api/marketing/studio/items/{id}/mark-posted", new { url = "https://www.facebook.com/kavanii/posts/456" }));
        Assert.Equal("Post link updated.", fixedLink.GetProperty("message").GetString());
        Assert.Equal("https://www.facebook.com/kavanii/posts/456", (await Item(a, id)).PublishedUrl);
        Assert.Equal(HttpStatusCode.OK, (await m.PostAsync($"/api/marketing/studio/items/{id}/unmark-posted", null)).StatusCode);
        item = await Item(a, id);
        Assert.Null(item.PublishedUtc);
        Assert.StartsWith("Simulated:", item.PublishError);
        Assert.False(await a.Db(db => db.Set<SocialPublication>().AnyAsync()));
        Assert.Empty(a.Social.Requests);
    }

    [Fact]
    public async Task Posting_by_hand_stops_the_scheduled_post_and_respects_the_campaign()
    {
        using var a = Create(Meta);
        a.Social.Respond = (_, url, _) => url.EndsWith("/100/feed") ? (HttpStatusCode.OK, """{"id":"100_9"}""", null) : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook, scheduled: DateTime.UtcNow.AddHours(2));
        await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null);
        var kit = await Json(await m.GetAsync($"/api/marketing/studio/items/{id}/post-kit"));
        Assert.True(kit.GetProperty("connected").GetBoolean());
        Assert.Contains(kit.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.Contains("scheduled to post automatically"));

        Assert.Equal(HttpStatusCode.OK,
            (await m.PostAsJsonAsync($"/api/marketing/studio/items/{id}/mark-posted", new { url = "https://facebook.com/kavanii/posts/1" })).StatusCode);
        await a.Db(async db =>
        {
            (await db.Set<StudioItem>().FirstAsync(i => i.Id == id)).ScheduledUtc = DateTime.UtcNow.AddMinutes(-1);
            return await db.SaveChangesAsync();
        });
        await using (var scope = a.Web.Services.CreateAsyncScope())
            Assert.Equal(0, await SocialPublishing.PublishDueAsync(scope.ServiceProvider, default));
        Assert.Empty(a.Social.Requests);

        // A post that went out automatically can't be recorded or undone by hand.
        var auto = await SeedItem(a, StudioChannels.Facebook);
        await m.PostAsync($"/api/marketing/studio/items/{auto}/queue", null);
        Assert.Equal("https://www.facebook.com/100_9", (await Item(a, auto)).PublishedUrl);
        Assert.Equal(HttpStatusCode.Conflict,
            (await m.PostAsJsonAsync($"/api/marketing/studio/items/{auto}/mark-posted", new { url = "https://facebook.com/kavanii/posts/2" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsync($"/api/marketing/studio/items/{auto}/unmark-posted", null)).StatusCode);

        // A paused campaign isn't posted, by hand or otherwise.
        var paused = await SeedItem(a, StudioChannels.Facebook);
        await a.Db(async db =>
        {
            var item = await db.Set<StudioItem>().FirstAsync(i => i.Id == paused);
            (await db.Set<MarketingProgram>().FirstAsync(p => p.Id == item.ProgramId)).Paused = true;
            return await db.SaveChangesAsync();
        });
        var pausedKit = await Json(await m.GetAsync($"/api/marketing/studio/items/{paused}/post-kit"));
        Assert.False(pausedKit.GetProperty("canPost").GetBoolean());
        Assert.False((await m.PostAsJsonAsync($"/api/marketing/studio/items/{paused}/mark-posted",
            new { url = "https://facebook.com/kavanii/posts/3" })).IsSuccessStatusCode);
        Assert.Null((await Item(a, paused)).PublishedUtc);

        // Only social channels.
        var email = await SeedItem(a, StudioChannels.Email);
        Assert.Equal(HttpStatusCode.Conflict, (await m.GetAsync($"/api/marketing/studio/items/{email}/post-kit")).StatusCode);
    }

    [Fact]
    public async Task Instagram_publishes_through_a_container_with_a_signed_image_link()
    {
        using var a = Create(Meta);
        a.Social.Respond = (method, url, _) =>
            url.EndsWith("/178/media") ? (HttpStatusCode.OK, """{"id":"container-1"}""", null)
            : url.EndsWith("/178/media_publish") ? (HttpStatusCode.OK, """{"id":"media-9"}""", null)
            : url.Contains("/media-9?fields=permalink") ? (HttpStatusCode.OK, """{"permalink":"https://www.instagram.com/p/abc/"}""", null)
            : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Instagram, image: true);
        var queued = await Json(await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null));
        Assert.Equal("Posted to Instagram: https://www.instagram.com/p/abc/", queued.GetProperty("message").GetString());

        var container = a.Social.Requests.Single(r => r.Url.EndsWith("/178/media"));
        var form = container.Body.Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1].Replace('+', ' ')));
        Assert.StartsWith("https://backoffice.kavanii.test/m/social-media/", form["image_url"]);
        Assert.DoesNotContain("kavanii.com.au/start", form["caption"]); // no link in Instagram captions
        Assert.Contains("creation_id=container-1", a.Social.Requests.Single(r => r.Url.EndsWith("/media_publish")).Body);

        // The signed link serves the image without signing in; a made-up one doesn't.
        using var anonymous = a.Web.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var path = new Uri(form["image_url"]).AbsolutePath;
        var image = await anonymous.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal(TinyPng, await image.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/m/social-media/not-a-token")).StatusCode);
    }

    [Fact]
    public async Task Comment_inbox_reads_comments_and_only_a_person_sends_the_reply()
    {
        using var a = Create(Meta);
        a.Social.Respond = (method, url, _) =>
            url.EndsWith("/100/feed") ? (HttpStatusCode.OK, """{"id":"100_5"}""", null)
            : url.Contains("/100_5/comments") ? (HttpStatusCode.OK, """
                {"data":[
                  {"id":"c1","message":"Does it do SMS reminders?","from":{"id":"9","name":"Sam"},"created_time":"2026-12-01T10:00:00+0000"},
                  {"id":"c2","message":"Thanks all!","from":{"id":"100","name":"Kavanii"},"created_time":"2026-12-01T11:00:00+0000"}
                ]}
                """, null)
            : url.EndsWith("/c1/comments") && method == HttpMethod.Post ? (HttpStatusCode.OK, """{"id":"c1_reply"}""", null)
            : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var id = await SeedItem(a, StudioChannels.Facebook);
        await m.PostAsync($"/api/marketing/studio/items/{id}/queue", null);

        var refreshed = await Json(await m.PostAsync("/api/marketing/social/inbox/refresh", null));
        Assert.Equal(1, refreshed.GetProperty("added").GetInt32()); // our own page's comment is skipped
        Assert.Equal(0, (await Json(await m.PostAsync("/api/marketing/social/inbox/refresh", null))).GetProperty("added").GetInt32());
        var inbox = await Json(await m.GetAsync("/api/marketing/social/inbox"));
        var comment = inbox.GetProperty("items")[0];
        Assert.Equal("Sam", comment.GetProperty("author").GetString());
        var cid = comment.GetProperty("id").GetGuid();
        Assert.DoesNotContain(a.Social.Requests, r => r.Method == HttpMethod.Post && r.Url.EndsWith("/c1/comments"));

        // Sending needs a draft.
        Assert.Equal(HttpStatusCode.BadRequest, (await m.PostAsync($"/api/marketing/social/inbox/{cid}/send", null)).StatusCode);
        var suggested = await Json(await m.PostAsync($"/api/marketing/social/inbox/{cid}/suggest", null));
        Assert.True(suggested.GetProperty("draftFromAi").GetBoolean());
        Assert.True(a.Ai.Requests.Single().CustomerSensitive);
        await m.PutAsJsonAsync($"/api/marketing/social/inbox/{cid}/draft", new { text = "Yes, it does. Happy to show you." });
        var sent = await m.PostAsync($"/api/marketing/social/inbox/{cid}/send", null);
        Assert.Equal(HttpStatusCode.OK, sent.StatusCode);
        var reply = a.Social.Requests.Single(r => r.Method == HttpMethod.Post && r.Url.EndsWith("/c1/comments"));
        Assert.Contains("message=Yes%2C+it+does.", reply.Body);
        Assert.Equal(HttpStatusCode.Conflict, (await m.PostAsync($"/api/marketing/social/inbox/{cid}/send", null)).StatusCode);
        var stored = await a.Db(db => db.Set<SocialComment>().SingleAsync());
        Assert.Equal(SocialReplyStatuses.Sent, stored.ReplyStatus);
    }

    [Fact]
    public async Task Social_settings_show_status_and_test_the_connection()
    {
        using var a = Create(LinkedIn);
        a.Social.Respond = (_, url, _) => url.EndsWith("/rest/organizations/555")
            ? (HttpStatusCode.OK, """{"localizedName":"Kavanii"}""", null) : (HttpStatusCode.NotFound, "{}", null);
        var (admin, _) = await SignIn(a, StaffRole.Admin);
        var view = await Json(await admin.GetAsync("/api/marketing/settings"));
        var groups = view.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("id").GetString()!);
        Assert.True(groups["linkedin"].GetProperty("connected").GetBoolean());
        Assert.False(groups["meta"].GetProperty("connected").GetBoolean());
        Assert.False(groups["google-business"].GetProperty("connected").GetBoolean());
        var test = await Json(await admin.PostAsync("/api/marketing/settings/test/linkedin", null));
        Assert.True(test.GetProperty("ok").GetBoolean());
        Assert.Contains("Kavanii", test.GetProperty("message").GetString());
        var meta = await Json(await admin.PostAsync("/api/marketing/settings/test/meta", null));
        Assert.False(meta.GetProperty("ok").GetBoolean());
    }

    // ---------- Google Business Profile ----------

    [Fact]
    public async Task Business_profile_is_off_until_eligible_and_local_rank_is_never_faked()
    {
        using var a = Create();
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var local = await Json(await m.GetAsync("/api/marketing/local"));
        Assert.False(local.GetProperty("eligible").GetBoolean());
        Assert.Contains("real address", local.GetProperty("eligibilityNote").GetString());
        Assert.False(local.GetProperty("localRank").GetProperty("available").GetBoolean());
        var post = await m.PostAsJsonAsync("/api/marketing/local/posts", new { summary = "Hello" });
        Assert.Equal(HttpStatusCode.Conflict, post.StatusCode);
        Assert.Equal("not_eligible", (await Json(post)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await m.GetAsync("/api/marketing/local/metrics")).StatusCode);
        Assert.Empty(a.Google.Requests);
    }

    [Fact]
    public async Task Business_profile_posts_and_review_replies_need_another_persons_approval()
    {
        using var a = Create(Gbp);
        a.Google.Respond = (method, url, body) =>
            url.EndsWith("/v4/accounts/123/locations/456/localPosts") ? (HttpStatusCode.OK, """{"name":"accounts/123/locations/456/localPosts/1","searchUrl":"https://local.google.com/post/1"}""", null)
            : url.Contains("/v4/accounts/123/locations/456/reviews") ? (HttpStatusCode.OK, """
                {"reviews":[
                  {"name":"accounts/123/locations/456/reviews/r1","reviewer":{"displayName":"Alex"},"starRating":"TWO","comment":"Setup was slow.","createTime":"2026-11-20T00:00:00Z"},
                  {"name":"accounts/123/locations/456/reviews/r2","reviewer":{"displayName":"Jo"},"starRating":"FIVE","comment":"Great.","createTime":"2026-11-21T00:00:00Z","reviewReply":{"comment":"Thanks Jo!"}}
                ]}
                """, null)
            : url.EndsWith("/reviews/r1/reply") && method == HttpMethod.Put ? (HttpStatusCode.OK, """{"comment":"ok"}""", null)
            : url.Contains("locations/456:fetchMultiDailyMetricsTimeSeries") ? (HttpStatusCode.OK, """
                {"multiDailyMetricTimeSeries":[{"dailyMetricTimeSeries":[
                  {"dailyMetric":"WEBSITE_CLICKS","timeSeries":{"datedValues":[{"date":{"year":2026,"month":11,"day":1},"value":"3"},{"date":{"year":2026,"month":11,"day":2}}]}},
                  {"dailyMetric":"CALL_CLICKS","timeSeries":{"datedValues":[{"date":{"year":2026,"month":11,"day":1},"value":"2"}]}}
                ]}]}
                """, null)
            : (HttpStatusCode.NotFound, "{}", null);
        var (author, _) = await SignIn(a, StaffRole.Marketing);
        var (other, _) = await SignIn(a, StaffRole.Marketing);

        // Updates: validated, approved by someone else, then published (the stop applies).
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PostAsJsonAsync("/api/marketing/local/posts",
            new { summary = "Hi", actionType = "LEARN_MORE", actionUrl = "javascript:x" })).StatusCode);
        var created = await Json(await author.PostAsJsonAsync("/api/marketing/local/posts",
            new { summary = "New: SMS reminders for physios.", actionType = "LEARN_MORE", actionUrl = "https://kavanii.com.au/sms" }));
        var pid = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/local/posts/{pid}/publish", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/local/posts/{pid}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/local/posts/{pid}/approve", null)).StatusCode);
        var published = await Json(await author.PostAsync($"/api/marketing/local/posts/{pid}/publish", null));
        Assert.Equal("published", published.GetProperty("status").GetString());
        var sentPost = a.Google.Requests.Single(r => r.Url.EndsWith("/localPosts"));
        var postBody = JsonDocument.Parse(sentPost.Body).RootElement;
        Assert.Equal("New: SMS reminders for physios.", postBody.GetProperty("summary").GetString());
        Assert.Equal("LEARN_MORE", postBody.GetProperty("callToAction").GetProperty("actionType").GetString());
        Assert.Equal("Bearer fake-token", sentPost.Headers["Authorization"]);

        // Reviews: read, drafted, approved by someone else, sent.
        var refreshed = await Json(await author.PostAsync("/api/marketing/local/reviews/refresh", null));
        Assert.Equal(2, refreshed.GetProperty("total").GetInt32());
        var rows = await a.Db(db => db.Set<BusinessProfileReview>().OrderBy(r => r.ReviewName).ToListAsync());
        Assert.Equal(2, rows[0].StarRating);
        Assert.Equal("Thanks Jo!", rows[1].ExistingReply);
        var candidates = await a.Db(db => BusinessProfileRules.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.Single(candidates, c => c.Source == "gbp-review");
        var rid = rows[0].Id;
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/local/reviews/{rid}/send", null)).StatusCode);
        await author.PutAsJsonAsync($"/api/marketing/local/reviews/{rid}/draft", new { text = "Sorry setup was slow, Alex. Please email support@kavanii.com.au." });
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/local/reviews/{rid}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/local/reviews/{rid}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/local/reviews/{rid}/send", null)).StatusCode);
        var reply = a.Google.Requests.Single(r => r.Method == HttpMethod.Put);
        Assert.Contains("Sorry setup was slow", reply.Body);
        Assert.Empty(await a.Db(db => BusinessProfileRules.CandidatesAsync(db, DateTime.UtcNow, default)));

        // Metrics: only what Google returned (a value-less day counts as 0; unreturned metrics aren't shown).
        var metrics = await Json(await author.GetAsync("/api/marketing/local/metrics?days=28"));
        var list = metrics.GetProperty("metrics").EnumerateArray().ToList();
        Assert.Equal(2, list.Count);
        Assert.Equal(3, list.Single(x => x.GetProperty("metric").GetString() == "WEBSITE_CLICKS").GetProperty("total").GetInt64());

        // Local rank: no source, so nothing is measured or invented.
        var rank = await Json(await author.GetAsync("/api/marketing/local/rank?keywords=physio%20software"));
        Assert.False(rank.GetProperty("available").GetBoolean());
        Assert.Empty(rank.GetProperty("ranks").EnumerateArray());
    }

    // ---------- AI visibility signals ----------

    [Fact]
    public async Task Ai_crawler_check_reads_robots_and_flags_blocked_answer_crawlers()
    {
        using var a = Create();
        var (seo, _) = await SignIn(a, StaffRole.Marketing);
        a.Site.Text("https://kavanii.com.au/robots.txt", "User-agent: GPTBot\nDisallow: /\n\nUser-agent: PerplexityBot\nDisallow: /\n\nUser-agent: *\nAllow: /\n");
        var result = await Json(await seo.PostAsJsonAsync("/api/marketing/visibility/ai/crawlers/check", new { url = "https://kavanii.com.au/pricing" }));
        var verdicts = result.GetProperty("results")[0].GetProperty("verdicts").EnumerateArray()
            .ToDictionary(v => v.GetProperty("bot").GetString()!, v => v.GetProperty("allowed").GetBoolean());
        Assert.False(verdicts["GPTBot"]);
        Assert.False(verdicts["PerplexityBot"]);
        Assert.True(verdicts["ClaudeBot"]);
        Assert.True(verdicts["OAI-SearchBot"]);
        var candidates = await a.Db(db => AiVisibilitySignals.CandidatesAsync(db, DateTime.UtcNow, default));
        var c = Assert.Single(candidates, x => x.Source == "ai-crawler");
        Assert.Contains("PerplexityBot", c.Evidence);
        Assert.DoesNotContain("GPTBot", c.Evidence); // training crawlers aren't flagged

        // No robots.txt: everyone may crawl.
        var none = await Json(await seo.PostAsJsonAsync("/api/marketing/visibility/ai/crawlers/check", new { url = "https://example.com.au" }));
        Assert.All(none.GetProperty("results")[0].GetProperty("verdicts").EnumerateArray(), v => Assert.True(v.GetProperty("allowed").GetBoolean()));
    }

    [Fact]
    public async Task Llms_txt_is_drafted_from_approved_facts_approved_by_someone_else_and_published()
    {
        using var a = Create(new Dictionary<string, string?> { ["Website:GitHub:Token"] = "ghp_test", ["Website:GitHub:Repository"] = "kavanii/website" });
        a.GitHub.Respond = (method, url, _) =>
            method == HttpMethod.Get && url.Contains("/contents/") ? (HttpStatusCode.NotFound, "{}", null)
            : method == HttpMethod.Put && url.Contains("/contents/public/llms.txt") ? (HttpStatusCode.Created, """{"commit":{"html_url":"https://github.com/kavanii/website/commit/abc"}}""", null)
            : (HttpStatusCode.NotFound, "{}", null);
        var (author, _) = await SignIn(a, StaffRole.Marketing);
        var (other, _) = await SignIn(a, StaffRole.Marketing);
        await a.Db(async db =>
        {
            var brand = BrandRules.Default();
            brand.Summary = "Practice management software for Australian allied health.";
            brand.FeaturesJson = BrandRules.SerializeFeatures([
                new BrandFeature("SMS reminders", BrandFeatureStatuses.Available, "Two-way."),
                new BrandFeature("Telehealth", BrandFeatureStatuses.ComingSoon, null),
            ]);
            db.Set<BrandProfile>().Add(brand);
            return await db.SaveChangesAsync();
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PostAsJsonAsync("/api/marketing/visibility/ai/llms", new { body = "no heading" })).StatusCode);
        var draft = await Json(await author.PostAsJsonAsync("/api/marketing/visibility/ai/llms", new { }));
        var body = draft.GetProperty("body").GetString()!;
        Assert.StartsWith("# Kavanii", body);
        Assert.Contains("SMS reminders: Two-way.", body);
        Assert.DoesNotContain("Telehealth", body); // not available today
        var id = draft.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/visibility/ai/llms/{id}/publish", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/visibility/ai/llms/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/visibility/ai/llms/{id}/approve", null)).StatusCode);
        var published = await Json(await author.PostAsync($"/api/marketing/visibility/ai/llms/{id}/publish", null));
        Assert.Equal("published", published.GetProperty("status").GetString());
        var put = a.GitHub.Requests.Single(r => r.Method == HttpMethod.Put);
        var content = JsonDocument.Parse(put.Body).RootElement.GetProperty("content").GetString()!;
        Assert.StartsWith("# Kavanii", Encoding.UTF8.GetString(Convert.FromBase64String(content)));
    }

    [Fact]
    public async Task Ai_referrals_come_from_ga4_and_answer_trends_from_recorded_checks()
    {
        using var a = Create(new Dictionary<string, string?>
        {
            ["Google:OAuthClientId"] = "id", ["Google:OAuthClientSecret"] = "secret", ["Google:OAuthRefreshToken"] = "rt",
            ["Google:Ga4PropertyId"] = "999",
        });
        a.Google.Respond = (_, url, _) => url.Contains("properties/999:runReport") ? (HttpStatusCode.OK, """
            {"rows":[
              {"dimensionValues":[{"value":"chatgpt.com"},{"value":"20261123"}],"metricValues":[{"value":"12"},{"value":"10"},{"value":"1"}]},
              {"dimensionValues":[{"value":"chatgpt.com"},{"value":"20261124"}],"metricValues":[{"value":"3"},{"value":"3"},{"value":"0"}]},
              {"dimensionValues":[{"value":"perplexity.ai"},{"value":"20261130"}],"metricValues":[{"value":"4"},{"value":"4"},{"value":"0"}]},
              {"dimensionValues":[{"value":"notchatgpt.com.evil"},{"value":"20261130"}],"metricValues":[{"value":"50"},{"value":"50"},{"value":"0"}]}
            ]}
            """, null) : (HttpStatusCode.NotFound, "{}", null);
        var (m, _) = await SignIn(a, StaffRole.Marketing);
        var referrals = await Json(await m.GetAsync("/api/marketing/visibility/ai/referrals?days=30"));
        Assert.Equal(19, referrals.GetProperty("total").GetInt64());
        var first = referrals.GetProperty("sources")[0];
        Assert.Equal("ChatGPT", first.GetProperty("assistant").GetString());
        Assert.Equal(15, first.GetProperty("sessions").GetInt64());
        var report = JsonDocument.Parse(a.Google.Requests.Single(r => r.Url.Contains("runReport")).Body).RootElement;
        Assert.Equal("sessionSource", report.GetProperty("dimensionFilter").GetProperty("filter").GetProperty("fieldName").GetString());

        // Trends of the hand-recorded answers.
        var promptId = Guid.NewGuid();
        await a.Db(async db =>
        {
            db.Set<VisibilityPrompt>().Add(new VisibilityPrompt { Id = promptId, Text = "Best physio software in Australia?", CreatedUtc = DateTime.UtcNow });
            db.Set<VisibilityCheck>().AddRange(
                new VisibilityCheck { PromptId = promptId, Engine = "ChatGPT", ResultText = "Kavanii, Cliniko", KavaniiMentioned = true, CompetitorsMentioned = "Cliniko", RecordedBy = "T", CheckedUtc = DateTime.UtcNow.AddDays(-8) },
                new VisibilityCheck { PromptId = promptId, Engine = "ChatGPT", ResultText = "Cliniko", KavaniiMentioned = false, CompetitorsMentioned = "Cliniko", RecordedBy = "T", CheckedUtc = DateTime.UtcNow.AddDays(-1) },
                new VisibilityCheck { PromptId = promptId, Engine = "Gemini", ResultText = "Kavanii", KavaniiMentioned = true, RecordedBy = "T", CheckedUtc = DateTime.UtcNow.AddDays(-1) });
            return await db.SaveChangesAsync();
        });
        var overview = await Json(await m.GetAsync("/api/marketing/visibility/ai"));
        var answers = overview.GetProperty("answers");
        Assert.Equal(3, answers.GetProperty("total").GetInt32());
        var chatgpt = answers.GetProperty("engines").EnumerateArray().Single(e => e.GetProperty("engine").GetString() == "ChatGPT");
        Assert.Equal(0.5, chatgpt.GetProperty("rate").GetDouble());
        Assert.Equal(2, answers.GetProperty("competitors")[0].GetProperty("mentions").GetInt32());
        Assert.Equal(6, overview.GetProperty("crawlers").GetArrayLength());
        Assert.Empty(await a.Db(db => AiVisibilitySignals.CandidatesAsync(db, DateTime.UtcNow, default)));
    }

    [Fact]
    public void LinkedIn_text_escapes_reserved_characters_and_keeps_hashtags()
    {
        Assert.Equal("Hi \\(all\\) \\@ us {hashtag|\\#|physio}, a\\#b", SocialPublisher.LinkedInText("Hi (all) @ us #physio, a#b"));
        Assert.Equal("ChatGPT", AiVisibilitySignals.AssistantFor("chatgpt.com"));
        Assert.Null(AiVisibilitySignals.AssistantFor("notchatgpt.com"));
        Assert.Equal("accounts/12", BusinessProfileSettings.Prefixed("12", "accounts/"));
        Assert.Null(BusinessProfileSettings.Prefixed("12/../x", "accounts/"));
    }
}
