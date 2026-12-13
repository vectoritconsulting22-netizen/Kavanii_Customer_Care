using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The Support Command Centre (D1–D8): each agent's own read and unread state, counts for every channel, the event log
/// consoles catch up from, SLA warnings once per deadline, and notification settings.
/// </summary>
public sealed class CommandCentreTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    /// <summary>A ticket made the way each channel makes one (through the desk), with the customer's first message.</summary>
    private async Task<Guid> CreateAsync(string source, string subject = "Reminders not sending", string? first = "Help please")
    {
        using var scope = factory.Services.CreateScope();
        var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
        var ticket = new SupportTicket
        {
            Subject = subject, Source = source, RequesterName = "Practice manager", RequesterEmail = "pm@example.test",
        };
        var message = first is null ? null : new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = "Practice manager", Text = first,
            Channel = source == TicketSources.Email ? MessageChannels.Email : MessageChannels.Kavanii,
        };
        await desk.CreateAsync(ticket, message, [], CancellationToken.None);
        return ticket.Id;
    }

    private async Task CustomerWritesAsync(Guid ticketId, string text = "Any news?")
    {
        using var scope = factory.Services.CreateScope();
        var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
        var ticket = await desk.Db.SupportTickets.FirstAsync(t => t.Id == ticketId);
        await desk.AddCustomerMessageAsync(ticket, text, "Practice manager", MessageChannels.Email, [], null, null,
            CancellationToken.None);
    }

    private static async Task<string?> UnreadOf(HttpClient client, Guid ticketId)
    {
        var page = await Json(await client.GetAsync("/api/support/tickets?status=all&pageSize=200"));
        var row = page.GetProperty("items").EnumerateArray().First(r => r.GetProperty("id").GetGuid() == ticketId);
        var unread = row.GetProperty("unread");
        return unread.ValueKind == JsonValueKind.Null ? null : unread.GetString();
    }

    [Fact]
    public async Task A_new_ticket_is_new_for_each_agent_until_that_agent_opens_it()
    {
        var priya = await factory.SignedInClient(StaffRole.Support);
        var sam = await factory.SignedInClient(StaffRole.Support);
        var id = await CreateAsync(TicketSources.Email);

        Assert.Equal("new", await UnreadOf(priya, id));
        Assert.Equal("new", await UnreadOf(sam, id));

        // Looking at the ticket (or expanding its channel) doesn't count; opening it in the page does.
        Assert.Equal(HttpStatusCode.OK, (await priya.GetAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.Equal("new", await UnreadOf(priya, id));
        var read = await Json(await priya.PostAsync($"/api/support/tickets/{id}/read", null));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("unread").ValueKind);

        Assert.Null(await UnreadOf(priya, id));
        Assert.Equal("new", await UnreadOf(sam, id)); // Sam's state is his own

        // Reading never changes the ticket.
        var detail = await Json(await sam.GetAsync($"/api/support/tickets/{id}"));
        Assert.NotEqual("closed", detail.GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_customer_reply_after_reading_shows_as_a_new_reply_and_mark_unread_sticks()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var id = await CreateAsync(TicketSources.Email);
        await agent.PostAsync($"/api/support/tickets/{id}/read", null);
        Assert.Null(await UnreadOf(agent, id));

        await Task.Delay(20); // the reply must be later than the read
        await CustomerWritesAsync(id);
        Assert.Equal("reply", await UnreadOf(agent, id));
        var replies = await Json(await agent.GetAsync("/api/support/tickets?status=all&unread=reply&pageSize=200"));
        Assert.Contains(replies.GetProperty("items").EnumerateArray(), r => r.GetProperty("id").GetGuid() == id);

        await agent.PostAsync($"/api/support/tickets/{id}/read", null);
        var unread = await Json(await agent.PostAsync($"/api/support/tickets/{id}/unread", null));
        Assert.Equal("unread", unread.GetProperty("unread").GetString());
        // Kept on the server: a fresh request (another tab, after signing in again) sees the same.
        Assert.Equal("unread", await UnreadOf(agent, id));
    }

    [Fact]
    public async Task Mark_all_as_read_clears_everything_for_that_agent_only_and_is_audited()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var other = await factory.SignedInClient(StaffRole.Support);
        var a = await CreateAsync(TicketSources.Email);
        var b = await CreateAsync(TicketSources.Kavanii);
        await agent.PostAsync($"/api/support/tickets/{a}/read", null);
        await agent.PostAsync($"/api/support/tickets/{a}/unread", null);

        var done = await Json(await agent.PostAsync("/api/support/tickets/read-all", null));
        Assert.True(done.GetProperty("marked").GetInt32() >= 2);
        Assert.Null(await UnreadOf(agent, a));
        Assert.Null(await UnreadOf(agent, b));
        Assert.Equal("new", await UnreadOf(other, b));

        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action == SupportAuditActions.ReadAll)));
        // Single reads aren't audited (D7).
        Assert.False(await factory.WithDb(db => db.AuditEvents.AnyAsync(e => e.Action.Contains("read") &&
                                                                          e.Action != SupportAuditActions.ReadAll)));
    }

    [Fact]
    public async Task The_summary_counts_every_ticket_by_channel_not_just_one_page()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var webChat = new List<Guid>();
        for (var i = 0; i < 3; i++) webChat.Add(await CreateAsync(TicketSources.WebChat, $"Website question {i}"));
        await CreateAsync(TicketSources.Phone, "Called about invoices");
        await agent.PostAsync($"/api/support/tickets/{webChat[0]}/read", null);

        // A one-row page: the counts still cover everything that matches.
        var page = await Json(await agent.GetAsync("/api/support/tickets?source=web-chat&pageSize=1"));
        Assert.Equal(1, page.GetProperty("items").GetArrayLength());

        var summary = await Json(await agent.GetAsync("/api/support/tickets/summary"));
        var channels = summary.GetProperty("channels").EnumerateArray().ToDictionary(c => c.GetProperty("source").GetString()!);
        var web = channels["web-chat"];
        Assert.True(web.GetProperty("total").GetInt32() >= 3);
        Assert.Equal(2, web.GetProperty("new").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, web.GetProperty("latestUtc").ValueKind);
        Assert.True(channels.ContainsKey("phone")); // any channel with tickets gets a header

        var cards = summary.GetProperty("cards");
        Assert.True(cards.GetProperty("new").GetInt32() >= 3);
        Assert.True(cards.GetProperty("all").GetInt32() >= cards.GetProperty("new").GetInt32());

        // The same filters as the list: only new ones, for this agent.
        var fresh = await Json(await agent.GetAsync("/api/support/tickets/summary?unread=new&source=web-chat"));
        Assert.Equal(2, fresh.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.GetAsync("/api/support/tickets/summary?sla=late")).StatusCode);
    }

    [Fact]
    public async Task Events_say_what_happened_in_order_and_a_console_catches_up_from_the_last_it_saw()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var start = (await Json(await agent.GetAsync("/api/support/tickets/summary"))).GetProperty("lastEventId").GetInt64();

        var id = await CreateAsync(TicketSources.Email, "Patient Medicare 2123 45670 1 can't book");
        await CustomerWritesAsync(id);

        var page = await Json(await agent.GetAsync($"/api/support/events?after={start}"));
        var mine = page.GetProperty("items").EnumerateArray().Where(e => e.GetProperty("ticketId").GetGuid() == id).ToList();
        Assert.Single(mine, e => e.GetProperty("kind").GetString() == "created");
        Assert.Contains(mine, e => e.GetProperty("kind").GetString() == "customer-reply");
        Assert.All(mine, e => Assert.Equal("email", e.GetProperty("source").GetString()));
        // D5: what a notification may show has patient identifiers masked.
        Assert.All(mine, e => Assert.DoesNotContain("2123 45670 1", e.GetProperty("subject").GetString()));
        var ids = mine.Select(e => e.GetProperty("id").GetInt64()).ToList();
        Assert.Equal(ids.OrderBy(x => x), ids);

        // Asking again from the last one seen returns nothing twice.
        var again = await Json(await agent.GetAsync($"/api/support/events?after={ids.Max()}"));
        Assert.DoesNotContain(again.GetProperty("items").EnumerateArray(), e => ids.Contains(e.GetProperty("id").GetInt64()));
        Assert.False(again.GetProperty("reset").GetBoolean());
    }

    [Fact]
    public async Task Sla_warnings_are_sent_once_per_deadline()
    {
        var id = await CreateAsync(TicketSources.Kavanii);
        await factory.WithDb(async db =>
        {
            var t = await db.SupportTickets.FirstAsync(x => x.Id == id);
            t.Status = TicketStatuses.New;
            t.FirstResponseUtc = null;
            t.SlaPausedUtc = null;
            t.SlaResponseDueUtc = DateTime.UtcNow.AddMinutes(-5);
            return await db.SaveChangesAsync();
        });

        for (var run = 0; run < 2; run++)
        {
            using var scope = factory.Services.CreateScope();
            await TicketSlaWatch.RunAsync(scope.ServiceProvider, CancellationToken.None);
        }
        Assert.Equal(1, await factory.WithDb(db => db.SupportTicketEvents.CountAsync(e =>
            e.TicketId == id && e.Kind == TicketLiveEvents.SlaBreached)));
    }

    [Fact]
    public async Task Settings_are_each_agents_own_and_checked_and_billing_gets_no_pop_ups_by_default()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var start = await Json(await agent.GetAsync("/api/support/me/settings"));
        Assert.True(start.GetProperty("canAct").GetBoolean());
        Assert.True(start.GetProperty("notifications").GetProperty("sound").GetBoolean());

        var saved = await agent.PutAsJsonAsync("/api/support/me/settings",
            new { sound = false, desktop = true, channels = new[] { "email", "web-chat" }, assigned = true, unassigned = false,
                  slaWarnings = true, escalations = true, replies = false, sort = "sla" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var back = (await Json(await agent.GetAsync("/api/support/me/settings"))).GetProperty("notifications");
        Assert.False(back.GetProperty("sound").GetBoolean());
        Assert.Equal("sla", back.GetProperty("sort").GetString());
        Assert.Equal(2, back.GetProperty("channels").GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PutAsJsonAsync("/api/support/me/settings", new { channels = new[] { "fax" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PutAsJsonAsync("/api/support/me/settings", new { sort = "random" })).StatusCode);

        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.False((await Json(await billing.GetAsync("/api/support/me/settings"))).GetProperty("canAct").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await billing.GetAsync("/api/support/tickets/summary")).StatusCode);

        var anonymous = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/support/tickets/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/support/events")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsync($"/api/support/tickets/{Guid.NewGuid()}/read", null)).StatusCode);
    }

    [Fact]
    public async Task The_list_sorts_by_sla_or_priority_and_can_put_unread_first()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var older = await CreateAsync(TicketSources.Chat, "Older unread");
        var newer = await CreateAsync(TicketSources.Chat, "Newer, read");
        await agent.PostAsync($"/api/support/tickets/{newer}/read", null);

        var page = await Json(await agent.GetAsync("/api/support/tickets?source=chat&unreadFirst=true&pageSize=200"));
        var ids = page.GetProperty("items").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.True(ids.IndexOf(older) < ids.IndexOf(newer));

        foreach (var sort in TicketQueries.Sorts)
            Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync($"/api/support/tickets?sort={sort}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agent.GetAsync("/api/support/tickets?sort=random")).StatusCode);
    }
}
