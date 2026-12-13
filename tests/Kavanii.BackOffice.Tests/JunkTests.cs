using System.Net;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Junk by hand: any agent moves a ticket to Junk (out of the queues, nothing sent) or back; only Platform owners
/// (support.tickets:delete) delete junk tickets for good, one by one or all at once.
/// </summary>
public sealed class JunkTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private async Task<Guid> CreateAsync(string subject = "Grow your practice with SEO")
    {
        using var scope = factory.Services.CreateScope();
        var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
        var ticket = new SupportTicket
        {
            Subject = subject, Source = TicketSources.Email, RequesterName = "Sender", RequesterEmail = "sender@example.test",
        };
        await desk.CreateAsync(ticket, new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = "Sender", Text = "Special offer for you", Channel = MessageChannels.Email,
        }, [], CancellationToken.None);
        return ticket.Id;
    }

    private Task<int> EmailsFor(Guid id) =>
        factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id && o.Kind == OutboxKinds.Email));

    private async Task<bool> InActiveList(HttpClient client, Guid id)
    {
        var page = await Json(await client.GetAsync("/api/support/tickets?pageSize=200"));
        return page.GetProperty("items").EnumerateArray().Any(r => r.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task An_agent_moves_a_ticket_to_junk_without_telling_the_sender_and_can_take_it_back()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var id = await CreateAsync();
        var emailsBefore = await EmailsFor(id);
        Assert.True(await InActiveList(agent, id));

        var junk = await Json(await agent.PostAsync($"/api/support/tickets/{id}/junk", null));
        Assert.Equal("junk", junk.GetProperty("status").GetString());
        Assert.False(await InActiveList(agent, id));
        Assert.Equal(emailsBefore, await EmailsFor(id)); // nothing sent
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == SupportAuditActions.Junk && e.Target!.Contains(id.ToString()))));
        // Doing it again changes nothing.
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/tickets/{id}/junk", null)).StatusCode);

        var back = await Json(await agent.PostAsync($"/api/support/tickets/{id}/not-junk", null));
        Assert.Contains(back.GetProperty("status").GetString(), new[] { "new", "assigned" });
        Assert.True(await InActiveList(agent, id));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == SupportAuditActions.NotJunk)));
    }

    [Fact]
    public async Task Only_platform_owners_delete_and_only_junk()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var id = await CreateAsync();

        // Not junk yet: refused, even for the owner.
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/support/tickets/{id}")).StatusCode);

        await agent.PostAsync($"/api/support/tickets/{id}/junk", null);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.DeleteAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsync("/api/support/tickets/junk/delete-all", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.False(await factory.WithDb(db => db.SupportTickets.AnyAsync(t => t.Id == id)));
        Assert.False(await factory.WithDb(db => db.SupportMessages.AnyAsync(m => m.TicketId == id)));
        Assert.False(await factory.WithDb(db => db.SupportTicketEvents.AnyAsync(e => e.TicketId == id)));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == SupportAuditActions.TicketDeleted && e.Target!.Contains(id.ToString()))));
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"/api/support/tickets/{id}")).StatusCode);
    }

    [Fact]
    public async Task Delete_all_junk_removes_junk_but_keeps_a_ticket_tied_to_a_chat()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var owner = await factory.SignedInClient(StaffRole.PlatformOwner);
        var plain = await CreateAsync("Junk one");
        var withChat = await CreateAsync("Junk with a chat");
        var real = await CreateAsync("A real question");
        await factory.WithDb(async db =>
        {
            db.SupportChats.Add(new SupportChat { TicketId = withChat, PracticeId = Guid.NewGuid(), KavaniiUserId = Guid.NewGuid() });
            return await db.SaveChangesAsync();
        });
        await agent.PostAsync($"/api/support/tickets/{plain}/junk", null);
        await agent.PostAsync($"/api/support/tickets/{withChat}/junk", null);

        var result = await Json(await owner.PostAsync("/api/support/tickets/junk/delete-all", null));
        Assert.True(result.GetProperty("deleted").GetInt32() >= 1);
        Assert.True(result.GetProperty("kept").GetInt32() >= 1);

        Assert.False(await factory.WithDb(db => db.SupportTickets.AnyAsync(t => t.Id == plain)));
        Assert.True(await factory.WithDb(db => db.SupportTickets.AnyAsync(t => t.Id == withChat)));
        Assert.True(await factory.WithDb(db => db.SupportTickets.AnyAsync(t => t.Id == real))); // not junk: untouched
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/support/tickets/{withChat}")).StatusCode);
    }

    [Fact]
    public void Deleting_is_a_platform_owner_permission_by_default()
    {
        Assert.Contains(Perms.TicketsDelete, Perms.Defaults(StaffRole.PlatformOwner));
        Assert.DoesNotContain(Perms.TicketsDelete, Perms.Defaults(StaffRole.Admin));
        Assert.DoesNotContain(Perms.TicketsDelete, Perms.Defaults(StaffRole.Support));
        Assert.Contains(Perms.TicketsDelete, Perms.All);
    }
}
