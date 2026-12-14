using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Help;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>The help catalogue itself: complete, consistent and in step with the menu (D2).</summary>
public sealed class HelpCatalogueTests
{
    private static readonly HelpCatalogue Catalogue = HelpCatalogue.LoadEmbedded();

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Kavanii.BackOffice.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, .. parts]));
    }

    [Fact]
    public void The_catalogue_loads_with_no_problems()
    {
        Assert.Empty(Catalogue.Problems);
        Assert.True(Catalogue.Screens.Count > 50);
        Assert.True(Catalogue.Guides.Count > 150);
        Assert.All(Catalogue.Guides, g => Assert.False(string.IsNullOrWhiteSpace(g.Summary), g.Key));
        Assert.All(Catalogue.Screens, s => Assert.False(string.IsNullOrWhiteSpace(s.Purpose), s.Route));
    }

    [Fact]
    public void Every_menu_page_has_help()
    {
        var shell = RepoFile("web", "src", "pages", "Shell.tsx");
        var start = shell.IndexOf("const pages:", StringComparison.Ordinal);
        var end = shell.IndexOf("\n];", start, StringComparison.Ordinal);
        var ids = Regex.Matches(shell[start..end], @"\{ id: '([a-z-]+)'").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("billing", ids);
        Assert.All(ids, id => Assert.True(Catalogue.Screen(id) is not null, $"No help screen for the '{id}' page."));
    }

    [Fact]
    public void Every_growth_tab_has_help()
    {
        var areas = RepoFile("web", "src", "pages", "marketingAreas.ts");
        var tabs = Regex.Matches(areas, @"\{ id: '([a-z-]+)', label:").Select(m => m.Groups[1].Value).ToList();
        Assert.Contains("scorecard", tabs);
        Assert.All(tabs, t => Assert.True(Catalogue.Screen("marketing/" + t) is not null, $"No help screen for Growth tab '{t}'."));
    }

    [Fact]
    public void Every_guide_is_reachable_from_a_screen_or_search()
    {
        var listed = Catalogue.Screens.SelectMany(s => s.Guides).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.All(Catalogue.Guides, g => Assert.True(listed.Contains(g.Key) || g.Questions.Length > 0, g.Key));
    }

    [Fact]
    public void An_address_finds_its_closest_screen()
    {
        Assert.Equal("billing/accounts", Catalogue.ScreenFor("billing/accounts/3f2a9c1e-0000-0000-0000-000000000000")?.Route);
        Assert.Equal("customers", Catalogue.ScreenFor("#/customers/abc/notes")?.Route);
        Assert.Equal("marketing/scorecard", Catalogue.ScreenFor("marketing/scorecard")?.Route);
        Assert.Null(Catalogue.ScreenFor("nowhere"));
        Assert.Null(Catalogue.ScreenFor(""));
    }

    [Fact]
    public void Search_finds_the_task_people_describe()
    {
        Assert.Contains(Catalogue.Search("how do I refund a payment"), g => g.Area == "Billing");
        Assert.Contains(Catalogue.Search("take a website chat"), g => g.Area == "Support");
        Assert.Contains(Catalogue.Search("add a new staff member"), g => g.Key.StartsWith("adm-", StringComparison.Ordinal));
        Assert.Empty(Catalogue.Search("the and of"));
    }

    [Fact]
    public void Broken_references_are_reported()
    {
        var bad = HelpCatalogue.Load([("bad.json", """
            { "screens": [ { "route": "x", "label": "X", "purpose": "p", "permissions": ["no.such:view"], "guides": ["missing"] } ],
              "guides": [ { "key": "g", "title": "G", "screen": "y", "summary": "s", "steps": ["a"], "related": ["nope"] },
                          { "key": "g", "title": "G again", "screen": "x", "summary": "s", "steps": ["a"] } ],
              "terms": [ { "term": "MRR", "meaning": "m", "screen": "z" }, { "term": "mrr", "meaning": "m" } ] }
            """), ("broken.json", "{ not json")]);
        Assert.Contains(bad.Problems, p => p.Contains("'missing'"));
        Assert.Contains(bad.Problems, p => p.Contains("screen 'y'"));
        Assert.Contains(bad.Problems, p => p.Contains("'nope'"));
        Assert.Contains(bad.Problems, p => p.Contains("Guide 'g' is written twice"));
        Assert.Contains(bad.Problems, p => p.Contains("no.such:view"));
        Assert.Contains(bad.Problems, p => p.Contains("Term 'MRR' is written 2 times"));
        Assert.Contains(bad.Problems, p => p.Contains("broken.json isn't valid JSON"));
    }
}

/// <summary>The Help API: catalogue per person, Ask from the guide only, feedback, gaps and retention (D3–D6).</summary>
public sealed class HelpApiTests
{
    private static FakeAiProvider Australian() => new(AiOptions.Bedrock, australianHosted: true);

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string RefundGuide(AiHost host) =>
        host.Get<HelpCatalogue>().Search("refund a payment").First(g => g.Area == "Billing").Key;

    [Fact]
    public async Task The_catalogue_marks_what_each_person_can_open_and_names_the_access_needed()
    {
        using var host = new AiHost(null, Australian());
        var technical = await host.SignedIn(StaffRole.Technical);
        var body = await Json(await technical.GetAsync("/api/help/catalogue"));

        Assert.True(body.GetProperty("askAvailable").GetBoolean());
        Assert.False(body.GetProperty("seesGaps").GetBoolean());
        var screens = body.GetProperty("screens").EnumerateArray().ToList();
        var own = screens.Single(s => s.GetProperty("route").GetString() == "technical");
        Assert.True(own.GetProperty("canOpen").GetBoolean());
        var billing = screens.Single(s => s.GetProperty("route").GetString() == "billing");
        Assert.False(billing.GetProperty("canOpen").GetBoolean());
        Assert.NotEmpty(billing.GetProperty("needs").EnumerateArray());
    }

    [Fact]
    public async Task Ask_answers_from_the_guide_and_links_only_screens_the_person_can_open()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        var key = RefundGuide(host);
        AiProviderRequest? sent = null;
        model.Script.Enqueue(r =>
        {
            sent = r;
            return model.Text(JsonSerializer.Serialize(new
            {
                answered = true, answer = "Refunds are made from the account's invoices.",
                steps = new[] { "Open the account.", "Select **Refund**." }, note = (string?)null,
                sources = new[] { key, "made-up-guide" },
            }));
        });

        var technical = await host.SignedIn(StaffRole.Technical);
        var body = await Json(await technical.PostAsJsonAsync("/api/help/ask",
            new { question = "How do I refund jane@example.com?", route = "billing/accounts/123" }));

        Assert.Equal("answered", body.GetProperty("outcome").GetString());
        Assert.Equal(2, body.GetProperty("steps").GetArrayLength());
        Assert.Equal([key], body.GetProperty("sources").EnumerateArray().Select(s => s.GetString()));
        // Technical staff can't open Billing, so no link to it (D4); the model was told they lack the access.
        Assert.Empty(body.GetProperty("links").EnumerateArray());
        Assert.NotNull(sent);
        Assert.True(sent!.Sensitive);
        Assert.Contains("can_do=\"no\"", sent.System);
        Assert.DoesNotContain("jane@example.com", sent.Messages[0].Text);

        var stored = await host.WithDb(db => db.Set<HelpQuestion>().SingleAsync());
        Assert.Equal("answered", stored.Outcome);
        Assert.Equal("billing/accounts", stored.Screen);
        Assert.DoesNotContain("jane@example.com", stored.Question);
    }

    [Fact]
    public async Task A_question_the_guide_doesnt_cover_is_not_guessed_and_shows_in_gaps()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        model.Script.Enqueue(_ => model.Text(
            """{"answered":false,"answer":null,"steps":[],"note":null,"sources":[]}"""));
        var admin = await host.SignedIn(StaffRole.Admin);
        var body = await Json(await admin.PostAsJsonAsync("/api/help/ask",
            new { question = "How do I refund a payment twice?", route = "billing" }));
        Assert.Equal("not-covered", body.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("answer").ValueKind);

        var gaps = await Json(await admin.GetAsync("/api/help/gaps"));
        Assert.Equal(1, gaps.GetProperty("notCovered").GetInt32());
        var group = Assert.Single(gaps.GetProperty("groups").EnumerateArray());
        Assert.Equal("billing", group.GetProperty("screen").GetString());

        var support = await host.SignedIn(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/help/gaps")).StatusCode);
    }

    [Fact]
    public async Task Without_Australian_AI_ask_falls_back_to_search_and_sends_nothing()
    {
        var offshore = new FakeAiProvider(AiOptions.Anthropic, australianHosted: false);
        using var host = new AiHost(s => s["Ai:DefaultProvider"] = "anthropic", offshore);
        var admin = await host.SignedIn(StaffRole.Admin);

        var catalogue = await Json(await admin.GetAsync("/api/help/catalogue"));
        Assert.False(catalogue.GetProperty("askAvailable").GetBoolean());

        var body = await Json(await admin.PostAsJsonAsync("/api/help/ask", new { question = "refund a payment", route = "" }));
        Assert.Equal("search-only", body.GetProperty("outcome").GetString());
        Assert.NotEmpty(body.GetProperty("sources").EnumerateArray());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("error").GetString()));
        Assert.Empty(offshore.Requests);
    }

    [Fact]
    public async Task Only_the_person_who_asked_can_rate_the_answer()
    {
        var model = Australian();
        using var host = new AiHost(null, model);
        var key = RefundGuide(host);
        model.Script.Enqueue(_ => model.Text(JsonSerializer.Serialize(new
        {
            answered = true, answer = "Like this.", steps = Array.Empty<string>(), note = (string?)null, sources = new[] { key },
        })));
        var admin = await host.SignedIn(StaffRole.Admin);
        var id = (await Json(await admin.PostAsJsonAsync("/api/help/ask", new { question = "refund a payment", route = "billing" })))
            .GetProperty("id").GetString();

        var other = await host.SignedIn(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsJsonAsync($"/api/help/answers/{id}/feedback", new { helpful = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PostAsJsonAsync($"/api/help/answers/{id}/feedback", new { helpful = false, note = "Call 0412 345 678" })).StatusCode);

        var stored = await host.WithDb(db => db.Set<HelpQuestion>().SingleAsync());
        Assert.Equal(-1, stored.Rating);
        Assert.DoesNotContain("0412 345 678", stored.FeedbackNote);
        var gaps = await Json(await admin.GetAsync("/api/help/gaps"));
        Assert.Equal(1, gaps.GetProperty("notHelpful").GetInt32());
    }

    [Fact]
    public async Task Questions_are_kept_90_days()
    {
        using var host = new AiHost(null, Australian());
        var now = DateTime.UtcNow;
        await host.WithDb(async db =>
        {
            db.Add(new HelpQuestion { StaffId = Guid.NewGuid(), Question = "old", CreatedUtc = now.AddDays(-91) });
            db.Add(new HelpQuestion { StaffId = Guid.NewGuid(), Question = "new", CreatedUtc = now.AddDays(-89) });
            return await db.SaveChangesAsync();
        });
        Assert.Equal(1, await host.WithDb(db => HelpEndpoints.PurgeAsync(db, now, CancellationToken.None)));
        Assert.Equal("new", (await host.WithDb(db => db.Set<HelpQuestion>().SingleAsync())).Question);
    }

    [Fact]
    public async Task Help_is_for_signed_in_staff_only_and_questions_are_limited_in_length()
    {
        using var host = new AiHost(null, Australian());
        Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client().GetAsync("/api/help/catalogue")).StatusCode);
        var admin = await host.SignedIn(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync("/api/help/ask", new { question = new string('x', 501), route = "" })).StatusCode);
    }
}
