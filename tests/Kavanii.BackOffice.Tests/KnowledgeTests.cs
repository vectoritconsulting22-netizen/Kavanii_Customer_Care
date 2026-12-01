using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Knowledge base: versions, approvals, who can read and write, known issues, drafts from tickets, search.</summary>
public sealed class KnowledgeTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Client, Guid Id)> SignIn(StaffRole role)
    {
        var client = await factory.SignedInClient(role);
        var me = await Json(await client.GetAsync("/api/auth/me"));
        return (client, me.GetProperty("id").GetGuid());
    }

    private static string Unique(string prefix) => $"{prefix} {Guid.NewGuid().ToString("N")[..8]}";

    private static object Article(string title, string body = "Step one.", string kind = "guide", string? module = null,
        Guid? ownerId = null, string? changeNote = null, string audience = "staff") =>
        new { title, body, kind, module, ownerId, changeNote, audience, tags = new[] { "Printing", "invoices" }, usableByAi = true };

    private static Guid IdOf(JsonElement detail) => detail.GetProperty("article").GetProperty("id").GetGuid();

    private static async Task<Guid> Publish(HttpClient author, HttpClient approver, object request)
    {
        var id = IdOf(await Json(await author.PostAsJsonAsync("/api/knowledge", request)));
        await Json(await author.PostAsync($"/api/knowledge/{id}/submit", null));
        await Json(await approver.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { comment = "Fine." }));
        return id;
    }

    [Fact]
    public async Task Editing_the_words_makes_a_new_version_and_details_alone_do_not()
    {
        var (agent, _) = await SignIn(StaffRole.Support);
        var title = Unique("Printing invoices");
        var created = await Json(await agent.PostAsJsonAsync("/api/knowledge", Article(title, "First words.")));
        var id = IdOf(created);
        Assert.Equal(1, created.GetProperty("article").GetProperty("currentVersion").GetInt32());
        Assert.Equal("draft", created.GetProperty("article").GetProperty("status").GetString());
        Assert.Equal(["printing", "invoices"], created.GetProperty("article").GetProperty("tags").EnumerateArray().Select(x => x.GetString()));

        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PutAsJsonAsync($"/api/knowledge/{id}",
            Article(title, new string('x', KbLimits.Body + 1)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PutAsJsonAsync($"/api/knowledge/{id}",
            new { title, body = "x", externalHelpUrl = "javascript:alert(1)" })).StatusCode);

        var edited = await Json(await agent.PutAsJsonAsync($"/api/knowledge/{id}",
            Article(title, "Second words.", changeNote: "Clearer steps")));
        Assert.Equal(2, edited.GetProperty("article").GetProperty("currentVersion").GetInt32());
        Assert.Equal("Second words.", edited.GetProperty("current").GetProperty("body").GetString());
        Assert.Equal(2, edited.GetProperty("versions").GetArrayLength());

        var same = await Json(await agent.PutAsJsonAsync($"/api/knowledge/{id}", Article(title, "Second words.", module: "Invoices")));
        Assert.Equal(2, same.GetProperty("article").GetProperty("currentVersion").GetInt32());
        Assert.Equal("Invoices", same.GetProperty("article").GetProperty("module").GetString());

        var v1 = await Json(await agent.GetAsync($"/api/knowledge/{id}/versions/1"));
        Assert.Equal("First words.", v1.GetProperty("body").GetString());

        // A published article keeps serving its published version while the next one is drafted.
        var (admin, _) = await SignIn(StaffRole.Admin);
        await Json(await agent.PostAsync($"/api/knowledge/{id}/submit", null));
        await Json(await admin.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { }));
        var next = await Json(await agent.PutAsJsonAsync($"/api/knowledge/{id}", Article(title, "Third words.")));
        Assert.Equal("draft", next.GetProperty("article").GetProperty("status").GetString());
        Assert.Equal(2, next.GetProperty("article").GetProperty("publishedVersion").GetInt32());
        Assert.Equal("Second words.", next.GetProperty("published").GetProperty("body").GetString());
    }

    [Fact]
    public async Task Only_the_owner_or_an_Admin_approves_and_nobody_approves_their_own_version_but_a_Platform_Owner()
    {
        var (author, authorId) = await SignIn(StaffRole.Support);
        var (other, _) = await SignIn(StaffRole.Support);
        var (admin, _) = await SignIn(StaffRole.Admin);
        var (owner, _) = await SignIn(StaffRole.PlatformOwner);

        var id = IdOf(await Json(await author.PostAsJsonAsync("/api/knowledge", Article(Unique("SMS reminders")))));
        // Approving needs a review first.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { })).StatusCode);
        var submitted = await Json(await author.PostAsync($"/api/knowledge/{id}/submit", null));
        Assert.Equal("in-review", submitted.GetProperty("article").GetProperty("status").GetString());
        Assert.False(submitted.GetProperty("canApprove").GetBoolean());

        // The author owns it but wrote this version.
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { })).StatusCode);
        // Another Support person isn't the owner.
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { })).StatusCode);
        // Changes requested need a comment, then go back to draft.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync($"/api/knowledge/{id}/request-changes", new { })).StatusCode);
        var sentBack = await Json(await admin.PostAsJsonAsync($"/api/knowledge/{id}/request-changes", new { comment = "Add screenshots." }));
        Assert.Equal("draft", sentBack.GetProperty("article").GetProperty("status").GetString());
        Assert.Equal("changes-requested", sentBack.GetProperty("approvals")[0].GetProperty("decision").GetString());

        await Json(await author.PostAsync($"/api/knowledge/{id}/submit", null));
        var published = await Json(await admin.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { }));
        Assert.Equal("published", published.GetProperty("article").GetProperty("status").GetString());
        Assert.Equal(1, published.GetProperty("article").GetProperty("publishedVersion").GetInt32());
        Assert.True(published.GetProperty("article").GetProperty("aiUsable").GetBoolean());
        Assert.NotEqual(JsonValueKind.Null, published.GetProperty("article").GetProperty("reviewDueUtc").ValueKind);

        // The owner (not the author of the new version) can approve it.
        var v2 = await Json(await other.PutAsJsonAsync($"/api/knowledge/{id}", Article(Unique("SMS reminders"), "New words.", ownerId: authorId)));
        Assert.Equal(2, v2.GetProperty("article").GetProperty("currentVersion").GetInt32());
        await Json(await other.PostAsync($"/api/knowledge/{id}/submit", null));
        await Json(await author.PostAsJsonAsync($"/api/knowledge/{id}/approve", new { }));

        // A Platform Owner may approve their own.
        var own = IdOf(await Json(await owner.PostAsJsonAsync("/api/knowledge", Article(Unique("Price change")))));
        await Json(await owner.PostAsync($"/api/knowledge/{own}/submit", null));
        Assert.Equal(HttpStatusCode.OK, (await owner.PostAsJsonAsync($"/api/knowledge/{own}/approve", new { })).StatusCode);

        // An Admin may not approve their own.
        var adminOwn = IdOf(await Json(await admin.PostAsJsonAsync("/api/knowledge", Article(Unique("Staff rota")))));
        await Json(await admin.PostAsync($"/api/knowledge/{adminOwn}/submit", null));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/knowledge/{adminOwn}/approve", new { })).StatusCode);

        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking()
            .Where(e => e.Action.StartsWith("knowledge.") && e.Target!.Contains(id.ToString())).ToListAsync());
        Assert.Contains(audit, e => e.Action == KbAuditActions.Approve);
        Assert.DoesNotContain(audit, e => (e.Detail ?? "").Contains("New words."));
    }

    [Fact]
    public async Task Technical_staff_read_published_articles_but_cannot_write()
    {
        var (agent, _) = await SignIn(StaffRole.Support);
        var (admin, _) = await SignIn(StaffRole.Admin);
        var (tech, _) = await SignIn(StaffRole.Technical);
        var (sales, _) = await SignIn(StaffRole.Sales);
        var word = Guid.NewGuid().ToString("N")[..10];

        var published = await Publish(agent, admin, Article($"Published {word}"));
        var draft = IdOf(await Json(await agent.PostAsJsonAsync("/api/knowledge", Article($"Draft {word}"))));

        var list = await Json(await tech.GetAsync($"/api/knowledge?search={word}"));
        var ids = list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(published, ids);
        Assert.DoesNotContain(draft, ids);
        Assert.Equal(HttpStatusCode.OK, (await tech.GetAsync($"/api/knowledge/{published}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await tech.GetAsync($"/api/knowledge/{draft}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync("/api/knowledge", Article("Nope"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PutAsJsonAsync($"/api/knowledge/{published}", Article("Nope"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/knowledge/review-due")).StatusCode);

        // Sales read everything but can't write either.
        Assert.Equal(HttpStatusCode.OK, (await sales.GetAsync($"/api/knowledge/{draft}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PostAsync($"/api/knowledge/{draft}/submit", null)).StatusCode);
    }

    [Fact]
    public async Task Known_issues_are_listed_by_module_while_active_and_published()
    {
        var (agent, _) = await SignIn(StaffRole.Support);
        var (admin, _) = await SignIn(StaffRole.Admin);
        var module = "Module " + Guid.NewGuid().ToString("N")[..6];

        var issue = await Publish(agent, admin, Article(Unique("Calendar slow"), kind: "known-issue", module: module));
        var elsewhere = await Publish(agent, admin, Article(Unique("Invoices slow"), kind: "known-issue", module: "Elsewhere"));
        var unpublished = IdOf(await Json(await agent.PostAsJsonAsync("/api/knowledge",
            Article(Unique("Not yet"), kind: "known-issue", module: module))));

        var list = await Json(await agent.GetAsync($"/api/knowledge/known-issues?module={Uri.EscapeDataString(module.ToUpperInvariant())}"));
        var ids = list.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([issue], ids);
        Assert.Equal("active", list.GetProperty("items")[0].GetProperty("issueState").GetString());
        Assert.DoesNotContain(elsewhere, ids);
        Assert.DoesNotContain(unpublished, ids);

        await Json(await agent.PostAsJsonAsync($"/api/knowledge/{issue}/issue-state", new { state = "resolved" }));
        var after = await Json(await agent.GetAsync($"/api/knowledge/known-issues?module={Uri.EscapeDataString(module)}"));
        Assert.Equal(0, after.GetProperty("items").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PostAsJsonAsync($"/api/knowledge/{elsewhere}/issue-state",
            new { state = "maybe" })).StatusCode);
        var guide = IdOf(await Json(await agent.PostAsJsonAsync("/api/knowledge", Article(Unique("Plain guide")))));
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PostAsJsonAsync($"/api/knowledge/{guide}/issue-state",
            new { state = "resolved" })).StatusCode);
    }

    [Fact]
    public void The_drafter_removes_emails_phone_numbers_Medicare_like_numbers_and_names()
    {
        var text = TemplateKnowledgeDrafter.Scrub(
            "Grace Hopper (grace.hopper@example.test) rang from 0412 345 678 and +61 2 9876 5432 about Medicare 2123 45670 1 and 21234567801.",
            ["Grace Hopper"]);
        Assert.DoesNotContain("@", text);
        Assert.DoesNotContain("0412", text);
        Assert.DoesNotContain("9876", text);
        Assert.DoesNotContain("45670", text);
        Assert.DoesNotContain("21234567801", text);
        Assert.DoesNotContain("Grace", text);
        Assert.DoesNotContain("Hopper", text);
        Assert.Contains("[email removed]", text);
        Assert.Contains("[number removed]", text);

        var draft = new TemplateKnowledgeDrafter().Draft([
            new KnowledgeTicketSource("KAV-1001", "Invoice PDF prints blank", "Cleared the browser cache because the PDF viewer was stale. Ring 0400 111 222.", "Invoices",
                ["Hi Grace,\nPlease clear your cache and try again.\nKind regards,\nSam"], ["Grace Hopper"]),
            new KnowledgeTicketSource("KAV-1002", "Blank invoice PDF for ada@example.test", "Cleared the cache.", "Invoices",
                [], ["Ada Lovelace"]),
        ]);
        Assert.Contains("invoice", draft.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## Problem", draft.Body);
        Assert.Contains("## Cause", draft.Body);
        Assert.Contains("## Fix", draft.Body);
        Assert.DoesNotContain("Grace", draft.Body);
        Assert.DoesNotContain("ada@example.test", draft.Body);
        Assert.DoesNotContain("0400", draft.Body);
        Assert.Equal("Invoices", draft.Module);
    }

    [Fact]
    public async Task A_draft_from_resolved_tickets_needs_approval_before_the_AI_agent_can_use_it()
    {
        var (agent, _) = await SignIn(StaffRole.Support);
        var stamp = Random.Shared.NextInt64(10_000_000, 90_000_000);
        var solved1 = new SupportTicket
        {
            Number = stamp, Subject = "Appointment reminders not sending", Status = "solved", RequesterName = "Grace Hopper",
            RequesterEmail = "grace@example.test", Phone = "0412 345 678", Module = "Appointments",
            Resolution = "SMS credits had run out because auto top-up was off. Turned auto top-up on.",
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        var solved2 = new SupportTicket
        {
            Number = stamp + 1, Subject = "Reminders not sending to patients", Status = "closed", RequesterName = "Ada Lovelace",
            Module = "Appointments", Resolution = "Topped up SMS credits for Ada Lovelace on 0400 999 888.",
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        var open = new SupportTicket
        {
            Number = stamp + 2, Subject = "Still open", Status = "open", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
        };
        await factory.WithDb(async db =>
        {
            db.SupportTickets.AddRange(solved1, solved2, open);
            db.SupportMessages.Add(new SupportMessage
            {
                TicketId = solved1.Id, From = MessageFrom.Support, Visibility = MessageVisibility.Public, AuthorName = "Sam",
                Text = "Hi Grace,\nYour SMS credits ran out. Email grace@example.test has the receipt.\nRegards,\nSam",
                CreatedUtc = DateTime.UtcNow,
            });
            db.SupportMessages.Add(new SupportMessage
            {
                TicketId = solved1.Id, From = MessageFrom.Support, Visibility = MessageVisibility.Internal, AuthorName = "Sam",
                Text = "Internal only: secret note", CreatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PostAsJsonAsync("/api/knowledge/drafts/from-tickets",
            new { ticketIds = new[] { solved1.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PostAsJsonAsync("/api/knowledge/drafts/from-tickets",
            new { ticketIds = new[] { solved1.Id, open.Id } })).StatusCode);

        var draft = await Json(await agent.PostAsJsonAsync("/api/knowledge/drafts/from-tickets",
            new { ticketIds = new[] { solved1.Id, solved2.Id } }));
        var article = draft.GetProperty("article");
        Assert.Equal("draft", article.GetProperty("status").GetString());
        Assert.True(article.GetProperty("isAiDraft").GetBoolean());
        Assert.Equal(2, article.GetProperty("aiSourceTicketCount").GetInt32());
        Assert.False(article.GetProperty("aiUsable").GetBoolean());
        Assert.Equal("Appointments", article.GetProperty("module").GetString());
        Assert.Equal(2, draft.GetProperty("tickets").GetArrayLength());
        var body = draft.GetProperty("current").GetProperty("body").GetString()!;
        Assert.Contains("auto top-up", body);
        Assert.DoesNotContain("Grace", body);
        Assert.DoesNotContain("Lovelace", body);
        Assert.DoesNotContain("grace@example.test", body);
        Assert.DoesNotContain("0400", body);
        Assert.DoesNotContain("secret note", body);
        Assert.Contains("reminders", article.GetProperty("title").GetString()!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Archived_articles_do_not_come_up_in_search()
    {
        var (agent, _) = await SignIn(StaffRole.Support);
        var word = Guid.NewGuid().ToString("N")[..10];
        var kept = IdOf(await Json(await agent.PostAsJsonAsync("/api/knowledge", Article("Kept", $"Body mentions {word} here."))));
        var gone = IdOf(await Json(await agent.PostAsJsonAsync("/api/knowledge", Article($"Gone {word}"))));
        await Json(await agent.PostAsync($"/api/knowledge/{gone}/archive", null));

        var found = await Json(await agent.GetAsync($"/api/knowledge?search={word.ToUpperInvariant()}&status=all"));
        var ids = found.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(kept, ids);
        Assert.DoesNotContain(gone, ids);

        var archived = await Json(await agent.GetAsync($"/api/knowledge?search={word}&status=archived"));
        Assert.Contains(archived.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == gone);
        Assert.Equal(HttpStatusCode.Conflict, (await agent.PutAsJsonAsync($"/api/knowledge/{gone}", Article("Again"))).StatusCode);
    }
}
