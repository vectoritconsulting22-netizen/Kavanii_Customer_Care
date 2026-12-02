using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Growth settings (OpenAI, website/GitHub, Twilio, email, Google... saved encrypted in the app and applied at once) and
/// publishing approved blog posts and landing pages to the website through GitHub.
/// </summary>
public sealed class GrowthSettingsTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    private static JsonElement Field(JsonElement settings, string key) =>
        settings.GetProperty("groups").EnumerateArray().SelectMany(g => g.GetProperty("fields").EnumerateArray())
            .Single(f => f.GetProperty("key").GetString() == key);

    private static JsonElement Group(JsonElement settings, string id) =>
        settings.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("id").GetString() == id);

    [Fact]
    public async Task Admins_save_settings_encrypted_and_they_apply_straight_away_without_ever_coming_back()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var before = await Json(await admin.GetAsync("/api/marketing/settings"));
        Assert.True(before.GetProperty("canEdit").GetBoolean());
        Assert.False(Group(before, "openai").GetProperty("connected").GetBoolean());
        Assert.Equal("none", Field(before, "Ai:OpenAI:ApiKey").GetProperty("source").GetString());

        var saved = await admin.PutAsJsonAsync("/api/marketing/settings", new
        {
            values = new Dictionary<string, string>
            {
                ["Ai:OpenAI:ApiKey"] = "sk-test-secret-123",
                ["Ai:OpenAI:Model"] = "gpt-5-mini",
                ["Twilio:AccountSid"] = "AC123",
                ["Website:GitHub:Repository"] = "kavanii/website",
            },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var after = await Json(saved);
        var key = Field(after, "Ai:OpenAI:ApiKey");
        Assert.Equal("app", key.GetProperty("source").GetString());
        Assert.Equal(JsonValueKind.Null, key.GetProperty("value").ValueKind); // secrets never come back
        Assert.DoesNotContain("sk-test-secret-123", after.GetRawText());
        Assert.Equal("gpt-5-mini", Field(after, "Ai:OpenAI:Model").GetProperty("value").GetString());
        Assert.True(Group(after, "openai").GetProperty("connected").GetBoolean());

        // Applied at once: configuration, AI options and Twilio's options monitor all see it.
        Assert.Equal("sk-test-secret-123", factory.Services.GetRequiredService<AiOptions>().OpenAiApiKey);
        Assert.True(factory.Services.GetRequiredService<OpenAiProvider>().IsConfigured);
        Assert.Equal("AC123", factory.Services.GetRequiredService<IOptionsMonitor<TwilioOptions>>().CurrentValue.AccountSid);

        // Stored encrypted; the audit names the settings, never the values.
        var row = await factory.WithDb(db => db.Set<StoredSetting>().SingleAsync(s => s.Key == "Ai:OpenAI:ApiKey"));
        Assert.DoesNotContain("sk-test", row.Protected);
        var audit = await factory.WithDb(db => db.AuditEvents.Where(a => a.Action == "marketing.settings").Select(a => a.Detail).ToListAsync());
        Assert.Contains(audit, d => d!.Contains("Ai:OpenAI:ApiKey"));
        Assert.DoesNotContain(audit, d => d!.Contains("sk-test"));

        // Another server picks it up from the database.
        var fresh = new StoredSettingsStore();
        await fresh.LoadAsync(factory.Services);
        Assert.Contains("Ai:OpenAI:ApiKey", fresh.Keys, StringComparer.OrdinalIgnoreCase);

        // An empty value removes what was saved here.
        var cleared = await Json(await admin.PutAsJsonAsync("/api/marketing/settings",
            new { values = new Dictionary<string, string> { ["Ai:OpenAI:ApiKey"] = "" } }));
        Assert.Equal("none", Field(cleared, "Ai:OpenAI:ApiKey").GetProperty("source").GetString());
        Assert.Null(factory.Services.GetRequiredService<AiOptions>().OpenAiApiKey);
    }

    [Fact]
    public async Task Only_catalogue_settings_with_valid_values_are_saved_and_only_by_admins()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var marketing = await factory.SignedInClient(StaffRole.Marketing);

        // Marketing can see what's connected, not change it.
        var view = await Json(await marketing.GetAsync("/api/marketing/settings"));
        Assert.False(view.GetProperty("canEdit").GetBoolean());
        var denied = await marketing.PutAsJsonAsync("/api/marketing/settings",
            new { values = new Dictionary<string, string> { ["Website:GitHub:Branch"] = "main" } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        foreach (var (k, v) in new Dictionary<string, string>
                 {
                     ["Session:SigningKey"] = "x", // not a Growth setting: never saved from here
                     ["Website:GitHub:Repository"] = "just-a-name",
                     ["Website:SiteUrl"] = "kavanii.com.au",
                     ["Website:AutoPublish"] = "yes",
                     ["Website:GitHub:Mode"] = "push",
                     ["Website:BlogPath"] = "../secrets",
                     ["Google:ServiceAccountJson"] = "not json",
                     ["Ai:OpenAI:ApiKey"] = "abc",
                     ["Twilio:AccountSid"] = "AC1\nAC2",
                 })
        {
            var r = await admin.PutAsJsonAsync("/api/marketing/settings", new { values = new Dictionary<string, string> { [k] = v } });
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"{k}={v} was accepted");
        }
        Assert.Equal(0, await factory.WithDb(db => db.Set<StoredSetting>().CountAsync()));
    }

    // ---------- Website publishing (fake GitHub) ----------

    /// <summary>A pretend GitHub: remembers files put on branches, refs made and pull requests opened.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public ConcurrentDictionary<string, string> Files { get; } = new(); // "branch:path" -> content
        public List<string> Calls { get; } = [];
        public List<string> PullRequests { get; } = [];
        public HttpStatusCode? FailWith { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add($"{request.Method} {path}");
            if (FailWith is { } fail) return new HttpResponseMessage(fail) { Content = new StringContent("{}") };
            Assert.Equal("Bearer ghp_test", request.Headers.Authorization!.ToString());
            var body = request.Content is null ? null : JsonNode(await request.Content.ReadAsStringAsync(ct));

            if (path == "/repos/kavanii/website" && request.Method == HttpMethod.Get)
                return Ok(new { full_name = "kavanii/website", permissions = new { push = true } });
            if (path.StartsWith("/repos/kavanii/website/branches/")) return Ok(new { name = "main" });
            if (path == "/repos/kavanii/website/git/ref/heads/main") return Ok(new { @object = new { sha = "base123" } });
            if (path == "/repos/kavanii/website/git/refs") return Ok(new { @ref = body!.Value.GetProperty("ref").GetString() });
            if (path == "/repos/kavanii/website/pulls")
            {
                PullRequests.Add(body!.Value.GetProperty("head").GetString()!);
                return Ok(new { html_url = "https://github.com/kavanii/website/pull/7" });
            }
            if (path.StartsWith("/repos/kavanii/website/contents/"))
            {
                var file = Uri.UnescapeDataString(path["/repos/kavanii/website/contents/".Length..]);
                if (request.Method == HttpMethod.Get)
                {
                    var branch = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query)["ref"];
                    return Files.ContainsKey($"{branch}:{file}")
                        ? Ok(new { sha = "existing-sha" })
                        : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
                }
                var b = body!.Value;
                Files[$"{b.GetProperty("branch").GetString()}:{file}"] =
                    Encoding.UTF8.GetString(Convert.FromBase64String(b.GetProperty("content").GetString()!));
                return Ok(new { commit = new { html_url = "https://github.com/kavanii/website/commit/abc" } });
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
        }

        private static JsonElement? JsonNode(string text) => text.Length == 0 ? null : JsonDocument.Parse(text).RootElement.Clone();

        private static HttpResponseMessage Ok(object body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    private static async Task ConnectWebsite(HttpClient admin, string mode = "commit", bool auto = false)
    {
        var r = await admin.PutAsJsonAsync("/api/marketing/settings", new
        {
            values = new Dictionary<string, string>
            {
                ["Website:GitHub:Token"] = "ghp_test",
                ["Website:GitHub:Repository"] = "kavanii/website",
                ["Website:GitHub:Mode"] = mode,
                ["Website:SiteUrl"] = "https://kavanii.com.au",
                ["Website:AutoPublish"] = auto ? "true" : "false",
            },
        });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    private static async Task<Guid> ApprovedBlog(HttpClient author, HttpClient approver, string title)
    {
        var created = await author.PostAsJsonAsync("/api/marketing/content", new
        {
            type = "blog", title, targetKeyword = "physio software",
            body = $"# {title}\n\nFewer no-shows start with reminders patients actually read.\n\n## Why it works\n\nSimple, timely messages.",
        });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await Json(created)).GetProperty("draft").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsJsonAsync($"/api/marketing/content/{id}/submit", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await approver.PostAsJsonAsync($"/api/marketing/content/{id}/approve", new { })).StatusCode);
        return id;
    }

    [Fact]
    public async Task Approved_blog_posts_publish_to_github_as_markdown_with_front_matter()
    {
        var github = new FakeGitHub();
        using var factory = new BackOfficeFactory { GitHubHandler = github };
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var approver = await factory.SignedInClient(StaffRole.Marketing);

        // Without the website connected, a blog needs its address (the old way).
        var id0 = await ApprovedBlog(author, approver, "Before the website was connected");
        Assert.Equal(HttpStatusCode.Conflict, (await author.PostAsJsonAsync($"/api/marketing/content/{id0}/publish", new { url = (string?)null })).StatusCode);

        await ConnectWebsite(admin);
        var test = await Json(await admin.PostAsync("/api/marketing/settings/test/website", null));
        Assert.True(test.GetProperty("ok").GetBoolean());

        var id = await ApprovedBlog(author, approver, "Fewer no-shows: what works");
        var r = await author.PostAsJsonAsync($"/api/marketing/content/{id}/publish", new { url = (string?)null });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var result = await Json(r);
        var draft = result.GetProperty("detail").GetProperty("draft");
        Assert.Equal("published", draft.GetProperty("status").GetString());
        Assert.Equal("https://kavanii.com.au/blog/fewer-no-shows-what-works", draft.GetProperty("publishedUrl").GetString());
        Assert.Contains("Published to the website", result.GetProperty("message").GetString());

        var md = github.Files["main:content/blog/fewer-no-shows-what-works.md"];
        Assert.StartsWith("---\ntitle: \"Fewer no-shows: what works\"\n", md);
        Assert.Contains("keyword: \"physio software\"", md);
        Assert.Contains("description: \"Fewer no-shows start with reminders patients actually read.\"", md);
        Assert.DoesNotContain("# Fewer no-shows: what works", md); // the heading became the front matter title
        Assert.Contains("## Why it works", md);
    }

    [Fact]
    public async Task Auto_publish_sends_approved_posts_and_pull_request_mode_opens_a_pull_request()
    {
        var github = new FakeGitHub();
        using var factory = new BackOfficeFactory { GitHubHandler = github };
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var author = await factory.SignedInClient(StaffRole.Marketing);
        var approver = await factory.SignedInClient(StaffRole.Marketing);
        await ConnectWebsite(admin, mode: "pull-request", auto: true);

        var id = await ApprovedBlog(author, approver, "Online bookings for podiatry");
        var draft = await Json(await author.GetAsync($"/api/marketing/content/{id}"));
        Assert.Equal("published", draft.GetProperty("draft").GetProperty("status").GetString());
        Assert.Single(github.PullRequests);
        var branch = github.PullRequests[0];
        Assert.StartsWith("backoffice/online-bookings-for-podiatry-", branch);
        Assert.True(github.Files.ContainsKey($"{branch}:content/blog/online-bookings-for-podiatry.md"));
        Assert.DoesNotContain(github.Files.Keys, k => k.StartsWith("main:")); // nothing straight to main

        // GitHub failing: the approval stands and says why it wasn't published.
        github.FailWith = HttpStatusCode.Unauthorized;
        var failed = await ApprovedBlog(author, approver, "Telehealth tips");
        var after = await Json(await author.GetAsync($"/api/marketing/content/{failed}"));
        Assert.Equal("approved", after.GetProperty("draft").GetProperty("status").GetString());
        var test = await Json(await admin.PostAsync("/api/marketing/settings/test/website", null));
        Assert.False(test.GetProperty("ok").GetBoolean());
        Assert.Contains("refused the token", test.GetProperty("message").GetString());
    }

    [Fact]
    public void Markdown_front_matter_is_quoted_and_slugs_are_safe()
    {
        var doc = new WebsiteDocument(WebsiteDocumentKinds.Blog, "Say \"hello\"\nto: reminders", "A: b", null, "Body", new DateTime(2026, 12, 3),
            "Kavanii", null);
        var md = WebsitePublisher.Markdown(doc, WebsitePublisher.Slug(doc.Title), null);
        Assert.Contains("title: \"Say \\\"hello\\\" to: reminders\"", md);
        Assert.Contains("date: 2026-12-03", md);
        Assert.Equal("say-hello-to-reminders", WebsitePublisher.Slug(doc.Title));
        Assert.Equal("cafe-de-paris", WebsitePublisher.Slug("Café de Paris!"));
        Assert.Equal("post", WebsitePublisher.Slug("!!!"));
        Assert.Null(WebsiteSettings.Folder("../x"));
        Assert.Equal("content/blog", WebsiteSettings.Folder("/content/blog/"));
    }
}
