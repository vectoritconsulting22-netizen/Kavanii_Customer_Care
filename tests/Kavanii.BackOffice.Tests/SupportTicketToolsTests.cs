using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Ticket properties, Reply all, resolution, time entries, history and macros.</summary>
public sealed class SupportTicketToolsTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private async Task<Guid> RaiseAsync()
    {
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        return (await Json(await client.PostAsJsonAsync($"/api/v1/practices/{Guid.NewGuid()}/tickets",
            SupportServiceApiTests.NewTicket()))).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Properties_are_checked_saved_and_audited()
    {
        var id = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);

        var before = await Json(await agent.GetAsync($"/api/support/tickets/{id}"));
        Assert.Equal("none", before.GetProperty("priority").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { priority = "asap" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { ccEmails = new[] { "not an email" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { tags = new[] { "<b>" } })).StatusCode);

        var saved = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new
        {
            priority = "High", classification = "problem", tags = new[] { "Printing", "invoices", "printing" },
            phone = "0400 000 000", productName = "Invoices", ccEmails = new[] { "Grace@Example.test" },
            priorityReason = "Two practices can't print invoices.",
        }));
        Assert.Equal("high", saved.GetProperty("priority").GetString());
        // From now on the priority is the agent's, with their reason; it's no longer waiting for a check.
        var info = saved.GetProperty("priorityInfo");
        Assert.Equal("agent", info.GetProperty("source").GetString());
        Assert.False(info.GetProperty("checkNeeded").GetBoolean());
        Assert.Equal("Two practices can't print invoices.", info.GetProperty("reasons")[0].GetString());
        Assert.Equal("problem", saved.GetProperty("classification").GetString());
        Assert.Equal(["printing", "invoices"], saved.GetProperty("tags").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal("grace@example.test", saved.GetProperty("ccEmails")[0].GetString());
        Assert.Equal("Invoices", saved.GetProperty("productName").GetString());

        // Leaving a field out keeps it; an empty value clears it.
        var cleared = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { phone = "" }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("phone").ValueKind);
        Assert.Equal("high", cleared.GetProperty("priority").GetString());

        // The queue filters by priority and by a whole tag.
        var high = await Json(await agent.GetAsync("/api/support/tickets?status=all&priority=high&tag=printing"));
        Assert.Contains(high.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);
        var partTag = await Json(await agent.GetAsync("/api/support/tickets?status=all&tag=print"));
        Assert.DoesNotContain(partTag.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { priority = "low" })).StatusCode);

        var history = await Json(await agent.GetAsync($"/api/support/tickets/{id}/history"));
        Assert.Contains(history.GetProperty("items").EnumerateArray(),
            h => h.GetProperty("action").GetString() == SupportAuditActions.Properties &&
                 h.GetProperty("detail").GetString()!.Contains("priority none to high") &&
                 h.GetProperty("detail").GetString()!.Contains("reason: Two practices"));
    }

    [Fact]
    public async Task Reply_all_copies_the_secondary_contacts_and_a_plain_reply_does_not()
    {
        var id = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties",
            new { ccEmails = new[] { "grace@example.test", "ada@example.test" } });

        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Just you.", replyAll = false })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Everyone.", replyAll = true })).StatusCode);

        var emails = (await factory.WithDb(db => db.SupportOutbox.AsNoTracking()
                .Where(o => o.TicketId == id && o.Kind == OutboxKinds.Email).OrderBy(o => o.Id).ToListAsync()))
            .Select(o => JsonSerializer.Deserialize<OutboundEmail>(o.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!)
            .ToList();
        Assert.Equal(2, emails.Count);
        Assert.Null(emails[0].Cc);
        // The requester is never copied to themselves.
        Assert.Equal(["grace@example.test"], emails[1].Cc!);
    }

    [Fact]
    public async Task Resolution_and_time_entries_are_kept_and_only_your_own_time_can_be_removed()
    {
        var id = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);

        var resolved = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/resolution",
            new { text = "Printer driver reinstalled." }));
        Assert.Equal("Printer driver reinstalled.", resolved.GetProperty("resolution").GetString());
        Assert.NotEqual(JsonValueKind.Null, resolved.GetProperty("resolutionBy").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/time-entries", new { minutes = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/time-entries",
            new { minutes = 5, workDate = DateTime.UtcNow.AddDays(5).ToString("yyyy-MM-dd") })).StatusCode);
        var entry = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/time-entries",
            new { minutes = 25, note = "Remote session" }));
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/time-entries", new { minutes = 5 });

        var list = await Json(await agent.GetAsync($"/api/support/tickets/{id}/time-entries"));
        Assert.Equal(30, list.GetProperty("totalMinutes").GetInt32());
        Assert.Equal(30, (await Json(await agent.GetAsync($"/api/support/tickets/{id}"))).GetProperty("timeMinutes").GetInt32());

        var other = await factory.SignedInClient(StaffRole.Support);
        var entryId = entry.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await other.DeleteAsync($"/api/support/tickets/{id}/time-entries/{entryId}")).StatusCode);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/support/tickets/{id}/time-entries/{entryId}")).StatusCode);
        Assert.Equal(5, (await Json(await agent.GetAsync($"/api/support/tickets/{id}/time-entries"))).GetProperty("totalMinutes").GetInt32());
    }

    [Fact]
    public async Task Macros_are_checked_named_uniquely_and_can_be_turned_off()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var name = "Driver fix " + Guid.NewGuid().ToString("N")[..6];

        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync("/api/support/macros", new { name, text = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync("/api/support/macros", new { name, text = "Hi", setStatus = "closed" })).StatusCode);

        var created = await Json(await agent.PostAsJsonAsync("/api/support/macros",
            new { name, text = "Hi {{requester.firstName}}, please reinstall the driver.", setStatus = "pending" }));
        var macroId = created.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict,
            (await agent.PostAsJsonAsync("/api/support/macros", new { name = name.ToUpperInvariant(), text = "Again" })).StatusCode);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        var seen = await Json(await billing.GetAsync("/api/support/macros"));
        Assert.Contains(seen.GetProperty("items").EnumerateArray(), m => m.GetProperty("id").GetGuid() == macroId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsJsonAsync("/api/support/macros", new { name = "x", text = "y" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await agent.PutAsJsonAsync($"/api/support/macros/{macroId}",
            new { name, text = "Updated", setStatus = (string?)null, isActive = false })).StatusCode);
        var active = await Json(await agent.GetAsync("/api/support/macros"));
        Assert.DoesNotContain(active.GetProperty("items").EnumerateArray(), m => m.GetProperty("id").GetGuid() == macroId);
        var all = await Json(await agent.GetAsync("/api/support/macros?all=true"));
        Assert.Contains(all.GetProperty("items").EnumerateArray(), m => m.GetProperty("id").GetGuid() == macroId);
    }
}
