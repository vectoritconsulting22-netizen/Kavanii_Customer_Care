using System.Net;
using System.Net.Http.Headers;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Campaign Studio: briefs and the approval gate, content packages, checks, versions, tracking, media library.</summary>
public sealed class StudioTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static readonly byte[] TinyPng = MediaRules.Png(2, 3, (_, _) => (10, 20, 30));

    // ---------- Helpers ----------

    private sealed class StudioAi : IAiClient
    {
        public List<AiRequest> Requests { get; } = [];
        public Func<AiRequest, string> Answer { get; set; } = _ => "{}";
        public bool IsConfigured => true;

        public Task<AiResult> CompleteAsync(AiRequest request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(new AiResult(true, Answer(request), null, "fake"));
        }
    }

    private (WebApplicationFactory<Program> App, StudioAi Ai) WithAi(Dictionary<string, string?>? settings = null)
    {
        var ai = new StudioAi();
        var app = factory.WithWebHostBuilder(b =>
        {
            if (settings is not null) b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(settings));
            b.ConfigureTestServices(s => s.AddSingleton<IAiClient>(ai));
        });
        return (app, ai);
    }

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
                Email = $"studio-{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test", Name = $"Studio {role}",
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
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    private static async Task<Guid> CreateProgram(HttpClient client, string[] channels, string? landing = "https://kavanii.com.au/start")
    {
        var r = await client.PostAsJsonAsync("/api/marketing/programs", new
        {
            name = "Winter no-shows " + Guid.NewGuid().ToString("N")[..6], objective = "More demo bookings",
            offer = "Kavanii reminders", audience = "Physio practice owners", budget = 1500m, startDate = "2027-06-01",
            endDate = "2027-06-30", callToAction = "Book a demo", landingUrl = landing, channels,
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("campaign").GetProperty("id").GetGuid();
    }

    /// <summary>Creates, submits (as <paramref name="author"/>) and approves (as <paramref name="approver"/>).</summary>
    private static async Task<Guid> ApprovedProgram(HttpClient author, HttpClient approver, string[] channels,
        string? landing = "https://kavanii.com.au/start")
    {
        var id = await CreateProgram(author, channels, landing);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/programs/{id}/submit", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsync($"/api/marketing/programs/{id}/approve", null)).StatusCode);
        return id;
    }

    private static async Task<Guid> Upload(HttpClient client, byte[] data, string alt = "A physio talking to a patient at reception")
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var r = await client.PostAsync($"/api/marketing/media?alt={Uri.EscapeDataString(alt)}&name=photo.png", content);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await Json(r)).GetProperty("image").GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> Item(HttpClient client, Guid id) =>
        await Json(await client.GetAsync($"/api/marketing/studio/items/{id}"));

    private static Guid ItemFor(JsonElement detail, string channel) =>
        detail.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("channel").GetString() == channel)
            .GetProperty("id").GetGuid();

    private static string Code(JsonElement problem) => problem.GetProperty("code").GetString()!;

    // ---------- Briefs ----------

    [Fact]
    public async Task Brief_fields_are_validated()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        async Task<HttpStatusCode> Post(object body) => (await m.PostAsJsonAsync("/api/marketing/programs", body)).StatusCode;
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", budget = -1m }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", startDate = "2027-02-01", endDate = "2027-01-01" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", landingUrl = "javascript:alert(1)" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", landingUrl = "ftp://kavanii.com.au" }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", channels = new[] { "tiktok" } }));
        Assert.Equal(HttpStatusCode.BadRequest, await Post(new { name = "X", ownerId = Guid.NewGuid() }));
        Assert.Equal(HttpStatusCode.OK, await Post(new { name = "X", budget = 0m, channels = new[] { "sms", "LinkedIn" } }));
    }

    [Fact]
    public async Task Brief_lifecycle_needs_a_channel_and_a_second_person_unless_admin()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var none = await Json(await author.PostAsJsonAsync("/api/marketing/programs", new { name = "No channels" }));
        var noneId = none.GetProperty("campaign").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/programs/{noneId}/submit", null)).StatusCode);

        var id = await CreateProgram(author, ["linkedin"]);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync($"/api/marketing/programs/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/programs/{id}/submit", null)).StatusCode);
        var self = await author.PostAsync($"/api/marketing/programs/{id}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Contains("Someone other than", (await Json(self)).GetProperty("title").GetString());

        // Rejected, edited, resubmitted, approved by someone else.
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsJsonAsync($"/api/marketing/programs/{id}/reject", new { reason = "Add a budget" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/programs/{id}/submit", null)).StatusCode);
        var approved = await Json(await other.PostAsync($"/api/marketing/programs/{id}/approve", null));
        Assert.Equal("approved", approved.GetProperty("campaign").GetProperty("status").GetString());

        // Editing an approved brief sends it back to draft.
        var edited = await Json(await author.PutAsJsonAsync($"/api/marketing/programs/{id}",
            new { name = "Renamed", channels = new[] { "linkedin" } }));
        Assert.Equal("draft", edited.GetProperty("campaign").GetProperty("status").GetString());

        // Admins may approve their own.
        var adminId = await CreateProgram(admin, ["email"]);
        await admin.PostAsync($"/api/marketing/programs/{adminId}/submit", null);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/marketing/programs/{adminId}/approve", null)).StatusCode);

        var audit = await factory.WithDb(db => db.AuditEvents.Where(a => a.Action == StudioAuditActions.Program && a.Target == $"campaign {id}")
            .Select(a => a.Detail).ToListAsync());
        Assert.Contains("submit", audit);
        Assert.Contains("approve", audit);
        Assert.Contains("reject", audit);
    }

    [Fact]
    public async Task Campaign_gate_checks_existence_approval_pause_and_channel()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        async Task<CampaignGateResult> Check(Guid id, string? channel)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<ICampaignGate>().CheckAsync(id, channel, default);
        }

        var missing = await Check(Guid.NewGuid(), null);
        Assert.Equal((false, 404, "That campaign wasn't found."), (missing.Allowed, missing.Status, missing.Reason));

        var draft = await CreateProgram(author, ["email"]);
        var notApproved = await Check(draft, null);
        Assert.Equal((false, 403, "This campaign hasn't been approved yet."), (notApproved.Allowed, notApproved.Status, notApproved.Reason));

        var id = await ApprovedProgram(author, other, ["email", "sms"]);
        var ok = await Check(id, "email");
        Assert.True(ok.Allowed);
        Assert.Equal(200, ok.Status);
        Assert.NotNull(ok.CampaignName);
        var wrong = await Check(id, "linkedin");
        Assert.Equal((false, 403, "This campaign doesn't include linkedin."), (wrong.Allowed, wrong.Status, wrong.Reason));

        await author.PostAsJsonAsync($"/api/marketing/programs/{id}/pause", new { reason = "Budget review" });
        var paused = await Check(id, "email");
        Assert.Equal((false, 409, "This campaign is paused."), (paused.Allowed, paused.Status, paused.Reason));
        await author.PostAsync($"/api/marketing/programs/{id}/resume", null);
        Assert.True((await Check(id, "sms")).Allowed);

        var admin = await factory.SignedInClient(StaffRole.Admin);
        await admin.PostAsync($"/api/marketing/programs/{id}/archive", null);
        Assert.Equal(404, (await Check(id, null)).Status);
    }

    [Fact]
    public async Task Package_needs_an_approved_unpaused_campaign()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var body = new
        {
            copySource = "user", imageSource = "none",
            items = new[] { new { channel = "linkedin", headline = "Fewer no-shows", body = "Reminders that work." } },
        };
        var draft = await CreateProgram(author, ["linkedin"]);
        var refused = await author.PostAsJsonAsync($"/api/marketing/programs/{draft}/package", body);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("campaign_not_approved", Code(await Json(refused)));

        var id = await ApprovedProgram(author, other, ["linkedin"]);
        await author.PostAsJsonAsync($"/api/marketing/programs/{id}/pause", new { });
        var paused = await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", body);
        Assert.Equal(HttpStatusCode.Conflict, paused.StatusCode);
        Assert.Equal("paused", Code(await Json(paused)));

        await author.PostAsync($"/api/marketing/programs/{id}/resume", null);
        var wrongChannel = await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new
        {
            copySource = "user", imageSource = "none", items = new[] { new { channel = "sms", body = "Hi" } },
        });
        Assert.Equal(HttpStatusCode.Forbidden, wrongChannel.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", body)).StatusCode);
        // One package: the same channel again is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", body)).StatusCode);
    }

    [Fact]
    public async Task User_copy_is_verbatim_checked_versioned_tracked_and_queued_as_a_simulation()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var id = await ApprovedProgram(author, other, ["linkedin", "instagram", "sms"]);
        const string linkedIn = "  Practice owners: cut no-shows with automatic reminders.\n\nSee how it works.  ";
        var r = await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new
        {
            copySource = "user", imageSource = "none",
            items = new object[]
            {
                new { channel = "linkedin", headline = "Fewer no-shows", body = linkedIn, hashtags = "physio, practicemanagement" },
                new { channel = "instagram", body = "The best reminders in Australia!" },
                new { channel = "sms", shortBody = new string('x', 161) },
            },
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var detail = (await Json(r)).GetProperty("detail");
        var li = ItemFor(detail, "linkedin");
        var ig = ItemFor(detail, "instagram");
        var sms = ItemFor(detail, "sms");

        var liDetail = await Item(author, li);
        Assert.Equal(linkedIn, liDetail.GetProperty("item").GetProperty("body").GetString());
        Assert.Equal("#physio #practicemanagement", liDetail.GetProperty("item").GetProperty("hashtags").GetString());
        Assert.Equal("user", liDetail.GetProperty("item").GetProperty("mode").GetString());
        Assert.False(liDetail.GetProperty("hasErrors").GetBoolean());

        // Tracking.
        var link = liDetail.GetProperty("trackedLink").GetString()!;
        Assert.StartsWith("https://kavanii.com.au/start?", link);
        Assert.Contains("utm_source=linkedin", link);
        Assert.Contains("utm_medium=organic_social", link);
        Assert.Contains("utm_campaign=winter-no-shows-", link);
        Assert.Contains($"utm_content={li.ToString("N")[..8]}-v1", link);

        // Checks: claims, Instagram image, SMS length.
        var igChecks = (await Item(author, ig)).GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToList();
        Assert.Contains("claims", igChecks);
        Assert.Contains("image-missing", igChecks);
        var smsChecks = (await Item(author, sms)).GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("id").GetString()).ToList();
        Assert.Contains("sms-length", smsChecks);

        // Errors block approval (single and whole package); warnings don't.
        await author.PostAsync($"/api/marketing/programs/{id}/package/submit", null);
        var blocked = await other.PostAsync($"/api/marketing/studio/items/{ig}/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("checks_failed", Code(await Json(blocked)));
        var package = await other.PostAsync($"/api/marketing/programs/{id}/package/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, package.StatusCode);
        Assert.Equal("in-review", (await Item(author, li)).GetProperty("item").GetProperty("status").GetString());

        // The submitter can't approve their own; someone else can.
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/studio/items/{li}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/studio/items/{li}/approve", null)).StatusCode);

        // User-written copy can't be regenerated.
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/studio/items/{li}/regenerate", null)).StatusCode);

        // An edit returns approved content to review with a new version; the editor can't approve it.
        var edited = await Json(await other.PutAsJsonAsync($"/api/marketing/studio/items/{li}",
            new { headline = "Fewer no-shows this winter", body = linkedIn, hashtags = "#physio" }));
        Assert.Equal("in-review", edited.GetProperty("item").GetProperty("status").GetString());
        Assert.Equal(2, edited.GetProperty("item").GetProperty("version").GetInt32());
        var kinds = edited.GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("kind").GetString()).ToList();
        Assert.Contains("created", kinds);
        Assert.Contains("submitted", kinds);
        Assert.Contains("approved", kinds);
        Assert.Contains("edited", kinds);
        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync($"/api/marketing/studio/items/{li}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsync($"/api/marketing/studio/items/{li}/approve", null)).StatusCode);

        // Schedule: the past is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PostAsJsonAsync($"/api/marketing/studio/items/{li}/schedule",
            new { scheduledUtc = DateTime.UtcNow.AddHours(-1) })).StatusCode);
        var when = DateTime.UtcNow.AddDays(2);
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsJsonAsync($"/api/marketing/studio/items/{li}/schedule",
            new { scheduledUtc = when })).StatusCode);

        // Queue: only approved, and paused campaigns block it.
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsync($"/api/marketing/studio/items/{ig}/queue", null)).StatusCode);
        await author.PostAsJsonAsync($"/api/marketing/programs/{id}/pause", new { });
        var pausedQueue = await author.PostAsync($"/api/marketing/studio/items/{li}/queue", null);
        Assert.Equal(HttpStatusCode.Conflict, pausedQueue.StatusCode);
        Assert.Equal("paused", Code(await Json(pausedQueue)));
        await author.PostAsync($"/api/marketing/programs/{id}/resume", null);
        var queued = await Json(await author.PostAsync($"/api/marketing/studio/items/{li}/queue", null));
        Assert.Equal("queued", queued.GetProperty("detail").GetProperty("item").GetProperty("status").GetString());
        Assert.Contains("nothing was posted", queued.GetProperty("message").GetString());
        var auditRow = await factory.WithDb(db => db.AuditEvents.SingleAsync(a => a.Action == StudioAuditActions.Queue && a.Status == "success" && a.Target == $"content {li}"));
        Assert.Contains("simulated outbound, nothing sent", auditRow.Detail);
        Assert.Contains("utm_content=", auditRow.Detail);
        Assert.Contains("mode user", auditRow.Detail);
        Assert.DoesNotContain("cut no-shows", auditRow.Detail); // never the body
        // Queued content can't be changed.
        Assert.Equal(HttpStatusCode.Conflict, (await author.PutAsJsonAsync($"/api/marketing/studio/items/{li}", new { body = "x" })).StatusCode);
    }

    [Fact]
    public async Task Ai_copy_needs_ai_and_gets_the_disclaimer_and_regenerate_keeps_image_and_link()
    {
        // Without AI nothing is created.
        var plainAuthor = await factory.SignedInClient(StaffRole.Marketing);
        var plainOther = await factory.SignedInClient(StaffRole.Marketing);
        var plain = await ApprovedProgram(plainAuthor, plainOther, ["linkedin"]);
        var noAi = await plainAuthor.PostAsJsonAsync($"/api/marketing/programs/{plain}/package", new { copySource = "ai", imageSource = "none" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, noAi.StatusCode);
        Assert.Contains("write the copy yourself", (await Json(noAi)).GetProperty("title").GetString());
        Assert.Equal(0, await factory.WithDb(db => db.Set<StudioItem>().CountAsync(i => i.ProgramId == plain)));

        var (app, ai) = WithAi();
        var n = 0;
        ai.Answer = req => req.System.Contains("Don't rewrite")
            ? "- Try a question in the headline."
            : JsonSerializer.Serialize(new
            {
                headline = $"Fewer no-shows v{++n}", body = "Automatic reminders help your patients turn up.",
                shortBody = "Reminders that help.", hashtags = new[] { "physio", "#clinics" }, cta = "Book a demo",
            });
        var author = await SignIn(app, StaffRole.Marketing);
        var other = await SignIn(app, StaffRole.Marketing);
        Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync("/api/marketing/studio/settings",
            new { disclaimer = "Kavanii Pty Ltd. Terms apply.", maxHashtags = 5 })).StatusCode);
        try
        {
            var id = await ApprovedProgram(author, other, ["linkedin", "facebook"]);
            var image = await Upload(author, MediaRules.Png(4, 4, (x, y) => ((byte)x, (byte)y, 99)));
            var made = await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package",
                new { copySource = "ai", imageSource = "user", imageId = image });
            Assert.Equal(HttpStatusCode.OK, made.StatusCode);
            Assert.Contains(ai.Requests, r => r.Purpose == AiPurposes.MarketingStudio && r.System.Contains("unverifiable claims"));
            Assert.All(ai.Requests, r => Assert.Contains("patient information", r.System));
            var li = ItemFor((await Json(made)).GetProperty("detail"), "linkedin");
            var item = (await Item(author, li)).GetProperty("item");
            Assert.EndsWith("Kavanii Pty Ltd. Terms apply.", item.GetProperty("body").GetString());
            Assert.Equal("#physio #clinics", item.GetProperty("hashtags").GetString());
            Assert.Equal("hybrid", item.GetProperty("mode").GetString());

            // Duplicate text across channels is a warning only.
            var checks = (await Item(author, li)).GetProperty("checks").EnumerateArray().ToList();
            Assert.Contains(checks, c => c.GetProperty("id").GetString() == "duplicate" && c.GetProperty("level").GetString() == "warning");

            await author.PutAsJsonAsync($"/api/marketing/studio/items/{li}", new
            {
                headline = item.GetProperty("headline").GetString(), body = item.GetProperty("body").GetString(),
                landingUrl = "https://kavanii.com.au/reminders?ref=x&utm_source=old",
            });
            var regenerated = await Json(await author.PostAsync($"/api/marketing/studio/items/{li}/regenerate", null));
            var after = regenerated.GetProperty("item");
            Assert.Equal(image, after.GetProperty("imageId").GetGuid());
            Assert.Equal("https://kavanii.com.au/reminders?ref=x&utm_source=old", after.GetProperty("landingUrl").GetString());
            Assert.Equal(3, after.GetProperty("version").GetInt32());
            var tracked = regenerated.GetProperty("trackedLink").GetString()!;
            Assert.Contains("ref=x", tracked);
            Assert.DoesNotContain("utm_source=old", tracked);
            Assert.Contains($"-v3", tracked);
            Assert.Contains(regenerated.GetProperty("versions").EnumerateArray(), v => v.GetProperty("kind").GetString() == "regenerated");

            // User copy with "ask AI for suggestions": the copy is kept as written.
            var userCampaign = await ApprovedProgram(author, other, ["email"]);
            var withSuggest = await Json(await author.PostAsJsonAsync($"/api/marketing/programs/{userCampaign}/package", new
            {
                copySource = "user", imageSource = "default", aiSuggest = true,
                items = new[] { new { channel = "email", headline = "Hello", body = "My own words." } },
            }));
            var emailItem = (await Item(author, ItemFor(withSuggest.GetProperty("detail"), "email"))).GetProperty("item");
            Assert.Equal("My own words.", emailItem.GetProperty("body").GetString());
            Assert.Equal("- Try a question in the headline.", emailItem.GetProperty("aiSuggestion").GetString());
            Assert.Equal("default", emailItem.GetProperty("imageSource").GetString());
            // User copy without the disclaimer is flagged.
            var emailChecks = (await Item(author, emailItem.GetProperty("id").GetGuid())).GetProperty("checks").EnumerateArray();
            Assert.Contains(emailChecks, c => c.GetProperty("id").GetString() == "disclaimer" && c.GetProperty("level").GetString() == "error");
        }
        finally
        {
            await author.PutAsJsonAsync("/api/marketing/studio/settings", new { maxHashtags = 5 });
        }
    }

    [Fact]
    public async Task Governance_forbidden_terms_are_errors()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var id = await ApprovedProgram(author, other, ["facebook"]);
        Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync("/api/marketing/studio/settings",
            new { forbiddenTerms = "cure\nmiracle", maxHashtags = 2 })).StatusCode);
        try
        {
            var check = await Json(await author.PostAsJsonAsync("/api/marketing/studio/check", new
            {
                programId = id,
                item = new { channel = "facebook", body = "A miracle for your front desk", hashtags = "#a #b #c" },
            }));
            var ids = check.GetProperty("checks").EnumerateArray().Select(c => (c.GetProperty("id").GetString(), c.GetProperty("level").GetString())).ToList();
            Assert.Contains(("forbidden", "error"), ids);
            Assert.Contains(("hashtags-many", "warning"), ids);
            Assert.True(check.GetProperty("hasErrors").GetBoolean());
            // Sales can read the settings but not change them.
            var sales = await factory.SignedInClient(StaffRole.Sales);
            Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/studio/settings")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/studio/settings", new { maxHashtags = 3 })).StatusCode);
        }
        finally
        {
            await author.PutAsJsonAsync("/api/marketing/studio/settings", new { maxHashtags = 5 });
        }
    }

    [Fact]
    public async Task Archive_is_admin_only_and_cancels_pending_approvals()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var admin = await factory.SignedInClient(StaffRole.PlatformOwner);
        var id = await ApprovedProgram(author, other, ["linkedin"]);
        var detail = await Json(await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new
        {
            copySource = "user", imageSource = "none", items = new[] { new { channel = "linkedin", body = "Hello practices" } },
        }));
        var li = ItemFor(detail.GetProperty("detail"), "linkedin");
        await author.PostAsync($"/api/marketing/studio/items/{li}/submit", null);

        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsync($"/api/marketing/programs/{id}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/marketing/programs/{id}/archive", null)).StatusCode);
        Assert.Equal("cancelled", (await Item(author, li)).GetProperty("item").GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await author.PutAsJsonAsync($"/api/marketing/programs/{id}", new { name = "X" })).StatusCode);
        // History is kept: it's still readable, just not listed by default.
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/marketing/programs/{id}")).StatusCode);
        var list = await Json(await author.GetAsync("/api/marketing/programs"));
        Assert.DoesNotContain(list.GetProperty("items").EnumerateArray(), p => p.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task Sales_can_view_studio_but_not_change_it()
    {
        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/programs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/studio/items")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync("/api/marketing/media")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsJsonAsync("/api/marketing/programs", new { name = "X" })).StatusCode);
        var content = new ByteArrayContent(TinyPng);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync("/api/marketing/media?alt=x", content)).StatusCode);
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/marketing/programs")).StatusCode);
    }

    // ---------- Media ----------

    [Fact]
    public async Task Uploads_are_sniffed_from_bytes_and_need_alt_text()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        async Task<HttpResponseMessage> Send(byte[] data, string? alt = "Alt text")
        {
            var content = new ByteArrayContent(data);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png"); // the browser's claim is ignored
            return await m.PostAsync("/api/marketing/media" + (alt is null ? "" : $"?alt={Uri.EscapeDataString(alt)}"), content);
        }

        var svg = await Send(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, svg.StatusCode);
        Assert.Contains("SVG", (await Json(svg)).GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Send(Encoding.UTF8.GetBytes("MZ this is an exe"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Send(Encoding.UTF8.GetBytes("<html><body>hi</body></html>"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(TinyPng, alt: null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(TinyPng, alt: "   ")).StatusCode);
        var big = new byte[MediaRules.MaxBytes + 1];
        TinyPng.CopyTo(big, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send(big)).StatusCode);

        // GIF, JPEG and WebP by magic number, with dimensions.
        var gif = new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a', 0x20, 0x00, 0x10, 0x00, 0, 0, 0 };
        var gifImage = (await Json(await Send(gif))).GetProperty("image");
        Assert.Equal("image/gif", gifImage.GetProperty("contentType").GetString());
        Assert.Equal(32, gifImage.GetProperty("width").GetInt32());
        Assert.Equal(16, gifImage.GetProperty("height").GetInt32());
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x40, 0x00, 0x80, 0x03, 0, 0, 0, 0, 0, 0, 0, 0 };
        var jpegImage = (await Json(await Send(jpeg))).GetProperty("image");
        Assert.Equal("image/jpeg", jpegImage.GetProperty("contentType").GetString());
        Assert.Equal(128, jpegImage.GetProperty("width").GetInt32());
        Assert.Equal(64, jpegImage.GetProperty("height").GetInt32());
        var webp = new byte[30];
        "RIFF"u8.CopyTo(webp);
        "WEBPVP8X"u8.CopyTo(webp.AsSpan(8));
        webp[24] = 99; // width - 1
        webp[27] = 49; // height - 1
        var webpImage = (await Json(await Send(webp))).GetProperty("image");
        Assert.Equal("image/webp", webpImage.GetProperty("contentType").GetString());
        Assert.Equal(100, webpImage.GetProperty("width").GetInt32());

        // PNG, stored once per identical file.
        var png = MediaRules.Png(7, 5, (x, _) => ((byte)(x * 30), 1, 2));
        var first = await Json(await Send(png));
        var second = await Json(await Send(png, "Different alt"));
        Assert.True(second.GetProperty("duplicate").GetBoolean());
        Assert.Equal(first.GetProperty("image").GetProperty("id").GetGuid(), second.GetProperty("image").GetProperty("id").GetGuid());
        Assert.Equal(7, first.GetProperty("image").GetProperty("width").GetInt32());
        Assert.Equal("upload", first.GetProperty("image").GetProperty("source").GetString());
        var hash = MediaRules.Hash(png);
        Assert.Equal(1, await factory.WithDb(db => db.Set<MarketingImage>().CountAsync(i => i.Sha256 == hash)));
    }

    [Fact]
    public async Task Images_are_served_only_to_staff_with_nosniff_and_a_locked_down_csp()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var id = await Upload(m, MediaRules.Png(3, 3, (_, _) => (1, 2, 3)));
        var r = await m.GetAsync($"/api/marketing/media/{id}/file");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        var csp = r.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("default-src 'none'", csp);
        Assert.Contains("sandbox", csp);
        var anonymous = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/marketing/media/{id}/file")).StatusCode);
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync($"/api/marketing/media/{id}/file")).StatusCode);
    }

    [Fact]
    public async Task Default_and_in_use_images_cannot_be_deleted_and_where_used_is_listed()
    {
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var other = await factory.SignedInClient(StaffRole.Marketing);

        // Built-in default: a 1200x630 PNG.
        var builtIn = (await Json(await author.GetAsync("/api/marketing/media/default"))).GetProperty("image");
        Assert.Equal(1200, builtIn.GetProperty("width").GetInt32());
        Assert.Equal(630, builtIn.GetProperty("height").GetInt32());
        Assert.True(builtIn.GetProperty("isBuiltIn").GetBoolean());
        var builtInBytes = await (await author.GetAsync(builtIn.GetProperty("url").GetString())).Content.ReadAsByteArrayAsync();
        Assert.Equal("image/png", MediaRules.Sniff(builtInBytes).ContentType);

        var chosen = await Upload(author, MediaRules.Png(5, 5, (x, y) => ((byte)(x + y), 7, 7)));
        var spare = await Upload(author, MediaRules.Png(5, 6, (x, y) => ((byte)(x + y), 8, 8)));
        var setDefault = await Json(await author.PostAsJsonAsync("/api/marketing/media/default", new { imageId = chosen }));
        try
        {
            Assert.Equal(chosen, setDefault.GetProperty("image").GetProperty("id").GetGuid());
            var defaultDelete = await author.DeleteAsync($"/api/marketing/media/{chosen}");
            Assert.Equal(HttpStatusCode.Conflict, defaultDelete.StatusCode);
            Assert.Equal("is_default", Code(await Json(defaultDelete)));

            var id = await ApprovedProgram(author, other, ["instagram"]);
            await author.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new
            {
                copySource = "user", imageSource = "user", imageId = spare,
                items = new[] { new { channel = "instagram", body = "Winter is coming. So are reminders." } },
            });
            var inUse = await author.DeleteAsync($"/api/marketing/media/{spare}");
            Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
            Assert.Equal("in_use", Code(await Json(inUse)));
            var usage = (await Json(await author.GetAsync($"/api/marketing/media/{spare}"))).GetProperty("usage").EnumerateArray().ToList();
            Assert.Contains(usage, u => u.GetProperty("kind").GetString() == "content" && u.GetProperty("channel").GetString() == "instagram");
            Assert.Contains(usage, u => u.GetProperty("kind").GetString() == "campaign");

            // Changing the package image returns approved items to review and frees the old one.
            var item = (await Json(await author.GetAsync($"/api/marketing/studio/items?programId={id}"))).GetProperty("items")[0].GetProperty("id").GetGuid();
            await author.PostAsync($"/api/marketing/studio/items/{item}/submit", null);
            Assert.Equal(HttpStatusCode.OK, (await other.PostAsync($"/api/marketing/studio/items/{item}/approve", null)).StatusCode);
            await author.PutAsJsonAsync($"/api/marketing/programs/{id}/image", new { imageId = chosen });
            var changed = (await Item(author, item)).GetProperty("item");
            Assert.Equal("in-review", changed.GetProperty("status").GetString());
            Assert.Equal(chosen, changed.GetProperty("imageId").GetGuid());
            Assert.Equal(HttpStatusCode.NoContent, (await author.DeleteAsync($"/api/marketing/media/{spare}")).StatusCode);
        }
        finally
        {
            var reset = await Json(await author.PostAsync("/api/marketing/media/default/reset", null));
            Assert.True(reset.GetProperty("image").GetProperty("isBuiltIn").GetBoolean());
        }
        Assert.Contains(await factory.WithDb(db => db.AuditEvents.Where(a => a.Action == StudioAuditActions.Media).Select(a => a.Detail).ToListAsync()),
            d => d == "set default");
    }

    [Fact]
    public async Task Ai_graphics_say_not_set_up_and_create_nothing_until_configured()
    {
        var m = await factory.SignedInClient(StaffRole.Marketing);
        var before = await factory.WithDb(db => db.Set<MarketingImage>().CountAsync());
        var r = await m.PostAsJsonAsync("/api/marketing/media/generate", new { prompt = "A calm reception desk" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.StatusCode);
        var problem = await Json(r);
        Assert.Equal("image_generator_not_configured", Code(problem));
        Assert.Contains(ImageGenerators.ProviderSetting, problem.GetProperty("title").GetString());
        Assert.Equal(ImageGenerators.ProviderSetting, problem.GetProperty("missingSettings")[0].GetString());

        // A package asking for an AI graphic makes nothing either.
        var other = await factory.SignedInClient(StaffRole.Marketing);
        var id = await ApprovedProgram(m, other, ["linkedin"]);
        var package = await m.PostAsJsonAsync($"/api/marketing/programs/{id}/package", new
        {
            copySource = "user", imageSource = "ai", items = new[] { new { channel = "linkedin", body = "Hello" } },
        });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, package.StatusCode);
        Assert.Equal(0, await factory.WithDb(db => db.Set<StudioItem>().CountAsync(i => i.ProgramId == id)));
        Assert.Equal(before, await factory.WithDb(db => db.Set<MarketingImage>().CountAsync()));

        // Sample mode (demos): a clearly-labelled placeholder.
        var (app, _) = WithAi(new() { [ImageGenerators.ProviderSetting] = "sample" });
        var sm = await SignIn(app, StaffRole.Marketing);
        var made = await Json(await sm.PostAsJsonAsync("/api/marketing/media/generate", new { prompt = "Reception desk " + Guid.NewGuid() }));
        var image = made.GetProperty("image");
        Assert.True(image.GetProperty("isSample").GetBoolean());
        Assert.Equal("ai", image.GetProperty("source").GetString());
        Assert.StartsWith("Sample placeholder", image.GetProperty("altText").GetString());
    }

    // ---------- Rules (unit) ----------

    private static (MarketingProgram, StudioItem) Seo(Action<StudioItem>? change = null)
    {
        var p = new MarketingProgram { Name = "SEO push", Channels = "seo-article", Status = ProgramStatuses.Approved };
        var i = new StudioItem
        {
            ProgramId = p.Id, Channel = StudioChannels.SeoArticle, Headline = "Practice software for physios",
            TargetKeyword = "physio software", PageTitle = "Physio software that keeps clinics running",
            MetaDescription = "How physio software helps with bookings, notes and reminders.",
            Body = "Choosing physio software matters.\n\n## Bookings\n\n" + string.Join(' ', Enumerable.Repeat("word", 320)),
            InternalLinks = "/features" + (char)10 + "/pricing",
        };
        change?.Invoke(i);
        return (p, i);
    }

    [Fact]
    public void Seo_checks_cover_title_meta_keyword_headings_and_thin_content()
    {
        var settings = new StudioSettings();
        var (p, good) = Seo();
        Assert.Empty(StudioRules.Check(good, p, settings, null, []));

        var (_, bad) = Seo(i =>
        {
            i.PageTitle = new string('t', 61);
            i.MetaDescription = null;
            i.Body = "Short intro without it.";
            i.InternalLinks = null;
        });
        var ids = StudioRules.Check(bad, p, settings, null, []).ToDictionary(c => c.Id, c => c.Level);
        Assert.Equal(StudioCheck.Error, ids["seo-title-length"]);
        Assert.Equal(StudioCheck.Error, ids["seo-meta"]);
        Assert.Equal(StudioCheck.Warning, ids["seo-keyword-title"]);
        Assert.Equal(StudioCheck.Warning, ids["seo-keyword-intro"]);
        Assert.Equal(StudioCheck.Warning, ids["seo-headings"]);
        Assert.Equal(StudioCheck.Warning, ids["seo-thin"]);
        Assert.Equal(StudioCheck.Warning, ids["seo-links"]);
        var serp = StudioRules.Serp(bad, p)!;
        Assert.True(serp.Title.Length <= StudioRules.SeoTitleMax);
    }

    [Theory]
    [InlineData("The best software", true)]
    [InlineData("We're the #1 choice", true)]
    [InlineData("Guaranteed results", true)]
    [InlineData("Cheapest in town", true)]
    [InlineData("A leading platform", true)]
    [InlineData("100% uptime", true)]
    [InlineData("Better reminders for your clinic", false)]
    [InlineData("Follow #10daysofphysio", false)]
    public void Unverifiable_claims_are_errors(string text, bool flagged)
    {
        var p = new MarketingProgram { Name = "X", LandingUrl = "https://kavanii.com.au" };
        var item = new StudioItem { ProgramId = p.Id, Channel = StudioChannels.Facebook, Body = text };
        var claims = StudioRules.Check(item, p, new StudioSettings(), null, []).Where(c => c.Id == "claims").ToList();
        Assert.Equal(flagged, claims.Count == 1);
        if (flagged) Assert.Equal(StudioCheck.Error, claims[0].Level);
    }

    [Fact]
    public void Channel_rules_cover_links_hashtags_alt_text_and_ads()
    {
        var settings = new StudioSettings { MaxHashtags = 3 };
        var p = new MarketingProgram { Name = "X" };
        var ad = new StudioItem { ProgramId = p.Id, Channel = StudioChannels.Ads, Headline = new string('h', 31), Body = "Desc", ShortBody = new string('s', 91), Hashtags = "#x" };
        var adChecks = StudioRules.Check(ad, p, settings, null, []).ToDictionary(c => c.Id, c => c.Level);
        Assert.Equal(StudioCheck.Error, adChecks["headline-length"]);
        Assert.Equal(StudioCheck.Error, adChecks["short-length"]);
        Assert.Equal(StudioCheck.Error, adChecks["link-missing"]);
        Assert.Equal(StudioCheck.Warning, adChecks["hashtags-unused"]);

        var ig = new StudioItem
        {
            ProgramId = p.Id, Channel = StudioChannels.Instagram, Body = "Hi",
            Hashtags = string.Join(' ', Enumerable.Range(1, 31).Select(n => $"#t{n}")),
        };
        var igChecks = StudioRules.Check(ig, p, settings, new StudioImageFacts(Guid.NewGuid(), ""), []).ToDictionary(c => c.Id, c => c.Level);
        Assert.Equal(StudioCheck.Error, igChecks["hashtags-too-many"]);
        Assert.Equal(StudioCheck.Error, igChecks["alt-text"]);
        Assert.False(igChecks.ContainsKey("image-missing"));

        var sms = new StudioItem { ProgramId = p.Id, Channel = StudioChannels.Sms, ShortBody = new string('a', 160) };
        Assert.DoesNotContain(StudioRules.Check(sms, p, settings, null, []), c => c.Id == "sms-length");

        // Paid social and other media.
        var paid = new StudioItem { ProgramId = p.Id, Channel = StudioChannels.Facebook, Paid = true };
        Assert.Equal("paid_social", StudioRules.UtmMedium(paid));
        Assert.Equal("cpc", StudioRules.UtmMedium(ad));
        Assert.Equal("email", StudioRules.UtmMedium(new StudioItem { Channel = StudioChannels.Email }));
        Assert.Equal("organic", StudioRules.UtmMedium(new StudioItem { Channel = StudioChannels.SeoArticle }));
        Assert.Equal("web", StudioRules.UtmMedium(new StudioItem { Channel = StudioChannels.LandingPage }));
    }

    [Fact]
    public void Built_in_and_sample_images_are_valid_pngs()
    {
        var sniff = MediaRules.Sniff(MediaRules.DefaultImage);
        Assert.Equal("image/png", sniff.ContentType);
        Assert.Equal(1200, sniff.Width);
        Assert.Equal(630, sniff.Height);
        Assert.True(MediaRules.DefaultImage.Length < MediaRules.MaxBytes);
        Assert.Equal("image/png", MediaRules.Sniff(MediaRules.SampleImage("x")).ContentType);
        Assert.False(MediaRules.Sniff("<svg/>"u8).Ok);
        Assert.Equal("user", StudioModes.For("user", "default"));
        Assert.Equal("hybrid", StudioModes.For("ai", "user"));
        Assert.Equal("hybrid", StudioModes.For("user", "ai"));
        Assert.Equal("full-ai", StudioModes.For("ai", "ai"));
    }
}
