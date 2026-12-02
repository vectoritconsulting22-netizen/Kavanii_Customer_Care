using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Importing Ask Kavanii's help catalogue into the knowledge base.</summary>
public sealed class AskKavaniiImportTests
{
    private const string Url = "/api/knowledge/import/ask-kavanii";

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static int Count(JsonElement result, string name) => result.GetProperty(name).GetInt32();

    /// <summary>A small catalogue in Ask Kavanii's shape.</summary>
    private static object Catalogue(string version, params object[] guides) => new
    {
        version, appVersion = "2026.11", reviewed = "2026-11-30",
        articles = guides,
        screens = new[]
        {
            new { route = "/appointment", tab = (string?)null, label = "Appointments", module = "Appointments",
                purpose = "See and manage the appointment book.", questions = new[] { "How do I book?" },
                articles = new[] { "appt-book" } },
        },
        tasks = new[]
        {
            new { key = "task-book", title = "Book an appointment", description = "Book a patient in.", article = "appt-book",
                link = "/appointment", audience = new[] { "owner", "reception" }, requiredAddon = (string?)null },
        },
        notAvailable = new[] { new { words = new[] { "prescri" }, reply = "Kavanii can't write prescriptions yet." } },
    };

    private static object Guide(string key, string title, string summary = "Click Appointments, then a free time.") => new
    {
        key, title, module = "Appointments", routes = new[] { "/appointment" }, roles = new[] { "Owner", "Practice Manager" },
        summary,
        steps = new[]
        {
            new { title = "Open Appointments", body = "Click Appointments in the menu.", helpId = "x" },
            new { title = "Click a time", body = "Click a free time in the practitioner's column.", helpId = (string?)null },
        },
        tip = "Drag an appointment to move it.",
        faqs = new[] { new { question = "Can I book outside hours?", answer = "Only if the location allows it." } },
        questions = new[] { "How do I make a booking?" },
        keywords = new[] { "booking", "appointment", "Schedule!" },
        related = new[] { "appt-other" },
        link = new { label = "Open Appointments", route = "/appointment" },
        requiredAddon = "KAV-TELEHEALTH",
        evidence = new[] { "src/app/x.html" },
    };

    [Fact]
    public void The_bundled_catalogue_makes_valid_articles()
    {
        var catalogue = AskKavanii.Bundled();
        var articles = AskKavanii.Articles(catalogue);

        Assert.True(catalogue.Articles!.Count >= 300, $"Only {catalogue.Articles.Count} guides.");
        Assert.True(articles.Count > catalogue.Articles.Count, "Screen, task and not-available articles are added.");
        Assert.Equal(articles.Count, articles.Select(a => a.Slug).Distinct().Count());
        var tagShape = new Regex("^[a-z0-9][a-z0-9 _\\-]*$");
        Assert.All(articles, a =>
        {
            Assert.StartsWith(AskKavanii.SlugPrefix, a.Slug);
            Assert.InRange(a.Slug.Length, 1, KbLimits.Slug);
            Assert.InRange(a.Title.Length, 1, KbLimits.Title);
            Assert.InRange(a.Body.Length, 1, KbLimits.Body);
            Assert.True(a.Summary is null || a.Summary.Length <= KbLimits.Summary);
            Assert.True(a.Module.Length <= KbLimits.Module);
            var tags = a.Tags.Split(',');
            Assert.Contains(AskKavanii.Tag, tags);
            Assert.True(tags.Length <= KnowledgeEndpoints.MaxTags && a.Tags.Length <= KbLimits.Tags);
            Assert.All(tags, t => Assert.Matches(tagShape, t));
        });
        Assert.Contains(articles, a => a.Slug == AskKavanii.SlugPrefix + "not-available");
        Assert.Contains(articles, a => a.Slug == AskKavanii.SlugPrefix + "popular-tasks");
        Assert.Contains(articles, a => a.Slug == AskKavanii.SlugPrefix + "screens-appointments");
    }

    [Fact]
    public void A_guide_becomes_readable_markdown()
    {
        var json = JsonSerializer.SerializeToElement(Catalogue("1", Guide("appt-book", "Book an appointment"),
            Guide("appt-other", "Move an appointment")));
        var article = AskKavanii.Articles(AskKavanii.Parse(json)).Single(a => a.Slug == "ask-kavanii-appt-book");

        Assert.Equal("Book an appointment", article.Title);
        Assert.Equal("Appointments", article.Module);
        Assert.Equal("Click Appointments, then a free time.", article.Summary);
        Assert.StartsWith("## How to do it", article.Body);
        Assert.Contains("1. **Open Appointments.** Click Appointments in the menu.", article.Body);
        Assert.Contains("2. **Click a time.** Click a free time", article.Body);
        Assert.Contains("> **Tip:** Drag an appointment to move it.", article.Body);
        Assert.Contains("**Can I book outside hours?**\nOnly if the location allows it.", article.Body);
        Assert.Contains("Who can do this: Owner and Practice Manager only.", article.Body);
        Assert.Contains("The practice needs the Telehealth add-on turned on.", article.Body);
        Assert.Contains("Where in Kavanii: Appointments (`/appointment`).", article.Body);
        Assert.Contains("Related guides: Move an appointment.", article.Body);
        Assert.Contains("- How do I make a booking?", article.Body);
        Assert.DoesNotContain("src/app", article.Body); // the evidence is for Kavanii's developers, not readers
        Assert.Equal("ask-kavanii,appointments,booking,appointment,schedule", article.Tags);
    }

    [Fact]
    public async Task An_admin_previews_then_imports_published_articles_the_ai_agent_can_use()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var bundledCount = AskKavanii.Articles(AskKavanii.Bundled()).Count;

        var preview = await Json(await admin.GetAsync(Url));
        Assert.True(preview.GetProperty("dryRun").GetBoolean());
        Assert.Equal(bundledCount, Count(preview, "created"));
        using (var scope = factory.Services.CreateScope())
            Assert.False(await scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>().Set<KbArticle>()
                .AnyAsync(a => a.Slug.StartsWith(AskKavanii.SlugPrefix)));

        var result = await Json(await admin.PostAsJsonAsync(Url, new { publish = true }));
        Assert.Equal(bundledCount, Count(result, "created"));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var imported = await db.Set<KbArticle>().Where(a => a.Slug.StartsWith(AskKavanii.SlugPrefix)).ToListAsync();
            Assert.Equal(bundledCount, imported.Count);
            Assert.All(imported, a =>
            {
                Assert.Equal(KbStatuses.Published, a.Status);
                Assert.Equal(KbAudiences.Customers, a.Audience);
                Assert.True(KnowledgeEndpoints.AiUsable(a));
            });
            var version = await db.Set<KbArticleVersion>().FirstAsync();
            Assert.Equal(AskKavanii.AuthorId, version.AuthorId);
            Assert.Equal(bundledCount, await db.Set<KbApproval>().CountAsync());

            // The support chat's assistant now finds Ask Kavanii's guide for an everyday question.
            var match = await new KnowledgeChatAgent(db).FindArticleAsync(
                "How do I set a practitioner's working hours?", websiteVisitor: false, CancellationToken.None);
            Assert.NotNull(match);
            Assert.StartsWith(AskKavanii.SlugPrefix, match.Slug);
        }

        var again = await Json(await admin.PostAsJsonAsync(Url, new { publish = true }));
        Assert.Equal(0, Count(again, "created"));
        Assert.Equal(0, Count(again, "updated"));
        Assert.Equal(bundledCount, Count(again, "unchanged"));
    }

    [Fact]
    public async Task A_later_import_updates_and_archives_its_own_articles_but_keeps_staff_edits()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var first = Catalogue("1", Guide("appt-book", "Book an appointment"), Guide("appt-move", "Move an appointment"),
            Guide("appt-gone", "An old guide"));
        Assert.Equal(6, Count(await Json(await admin.PostAsJsonAsync(Url, new { publish = true, catalogue = first })), "created"));

        // Support edits one guide in the Back Office.
        var support = await factory.SignedInClient(StaffRole.Support);
        var moveId = await IdOf(factory, "ask-kavanii-appt-move");
        await Json(await support.PutAsJsonAsync($"/api/knowledge/{moveId}", new
        {
            title = "Move an appointment", body = "Our own clearer words.", kind = "guide", audience = "customers",
            module = "Appointments", usableByAi = true,
        }));

        var second = Catalogue("2", Guide("appt-book", "Book an appointment", "A new quick answer."),
            Guide("appt-move", "Move an appointment", "Changed upstream too."));
        var result = await Json(await admin.PostAsJsonAsync(Url, new { publish = true, catalogue = second }));
        Assert.Equal(1, Count(result, "updated"));
        Assert.Equal(1, Count(result, "keptEdits"));
        Assert.Equal(1, Count(result, "archived"));
        Assert.Equal(["Move an appointment"], result.GetProperty("keptEditTitles").EnumerateArray().Select(x => x.GetString()));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var book = await db.Set<KbArticle>().SingleAsync(a => a.Slug == "ask-kavanii-appt-book");
        Assert.Equal(2, book.CurrentVersion);
        Assert.Equal(2, book.PublishedVersion);
        Assert.Equal("A new quick answer.",
            (await db.Set<KbArticleVersion>().SingleAsync(v => v.ArticleId == book.Id && v.Version == 2)).Summary);
        var move = await db.Set<KbArticle>().SingleAsync(a => a.Slug == "ask-kavanii-appt-move");
        Assert.Equal("Our own clearer words.",
            (await db.Set<KbArticleVersion>().SingleAsync(v => v.ArticleId == move.Id && v.Version == move.CurrentVersion)).Body);
        Assert.Equal(KbStatuses.Archived, (await db.Set<KbArticle>().SingleAsync(a => a.Slug == "ask-kavanii-appt-gone")).Status);
    }

    [Fact]
    public async Task Drafts_only_when_asked_and_only_admins_may_import()
    {
        using var factory = new BackOfficeFactory();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var support = await factory.SignedInClient(StaffRole.Support);
        var catalogue = Catalogue("1", Guide("appt-book", "Book an appointment"));

        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync(Url, new { catalogue })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync(Url, new { catalogue = new { version = "x", articles = Array.Empty<object>() } })).StatusCode);

        await Json(await admin.PostAsJsonAsync(Url, new { publish = false, catalogue }));
        using (var scope = factory.Services.CreateScope())
        {
            var a = await scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>().Set<KbArticle>()
                .SingleAsync(x => x.Slug == "ask-kavanii-appt-book");
            Assert.Equal(KbStatuses.Draft, a.Status);
            Assert.Null(a.PublishedVersion);
        }

        // Publishing later publishes the same version without making a new one.
        var result = await Json(await admin.PostAsJsonAsync(Url, new { publish = true, catalogue }));
        Assert.Equal(4, Count(result, "updated"));
        using var after = factory.Services.CreateScope();
        var article = await after.ServiceProvider.GetRequiredService<BackOfficeDbContext>().Set<KbArticle>()
            .SingleAsync(x => x.Slug == "ask-kavanii-appt-book");
        Assert.Equal(1, article.CurrentVersion);
        Assert.Equal(1, article.PublishedVersion);
    }

    private static async Task<Guid> IdOf(BackOfficeFactory factory, string slug)
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>().Set<KbArticle>()
            .SingleAsync(a => a.Slug == slug)).Id;
    }
}
