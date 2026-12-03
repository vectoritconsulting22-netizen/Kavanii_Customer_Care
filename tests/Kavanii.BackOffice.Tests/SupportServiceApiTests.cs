using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Contract 6.1 to 6.3: the calls Kavanii makes for tickets and chat.</summary>
public sealed class SupportServiceApiTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    internal static async Task<JsonElement> Json(HttpResponseMessage r) => await r.Content.ReadFromJsonAsync<JsonElement>();

    internal static readonly string PngBase64 = Convert.ToBase64String(
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52]);

    internal static object NewTicket(string subject = "Can't print invoices", object[]? attachments = null) => new
    {
        subject, description = "When I press Print nothing happens.", category = "technical", impact = "medium",
        name = "Ada Lovelace", email = "ada@example.test", practiceName = "City Physio", route = "/invoices/:id",
        module = "Billing", appVersion = "2026.11", browser = "Test browser", attachments = attachments ?? [],
    };

    private static HttpRequestMessage Post(string path, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        return request;
    }

    [Fact]
    public async Task Tickets_and_chat_need_their_scopes_and_a_token()
    {
        var practice = Guid.NewGuid();
        var anonymous = factory.Client(withHeader: false);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/v1/practices/{practice}/tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/chat/availability")).StatusCode);

        // The billing client has neither scope.
        var billing = await factory.BillingServiceClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.GetAsync($"/api/v1/practices/{practice}/tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await billing.GetAsync("/api/v1/chat/availability")).StatusCode);

        // A tickets-only token can't chat, and a chat-only token can't raise tickets.
        var ticketsOnly = await factory.SupportServiceClient(Guid.NewGuid(), scope: "tickets.write");
        Assert.Equal(HttpStatusCode.Forbidden, (await ticketsOnly.GetAsync("/api/v1/chat/availability")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await ticketsOnly.PostAsJsonAsync($"/api/v1/practices/{practice}/chats", new { text = "hi" })).StatusCode);
        var chatOnly = await factory.SupportServiceClient(Guid.NewGuid(), scope: "chat.write");
        Assert.Equal(HttpStatusCode.Forbidden,
            (await chatOnly.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", NewTicket())).StatusCode);
    }

    [Fact]
    public async Task The_person_header_is_required()
    {
        var client = factory.Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            await factory.ServiceToken(null, BackOfficeFactory.SupportClientId, BackOfficeFactory.SupportClientSecret));
        var response = await client.GetAsync($"/api/v1/practices/{Guid.NewGuid()}/tickets");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("invalid_request", body.GetProperty("error").GetString());
        Assert.Contains("X-Kavanii-User", body.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Staff_see_only_their_own_tickets_and_the_owner_sees_all_of_the_practice()
    {
        var practice = Guid.NewGuid();
        var ada = Guid.NewGuid();
        var grace = Guid.NewGuid();
        var adaClient = await factory.SupportServiceClient(ada);
        var graceClient = await factory.SupportServiceClient(grace);
        var owner = await factory.SupportServiceClient(Guid.NewGuid(), owner: true);

        var created = await adaClient.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", NewTicket());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticket = await Json(created);
        var id = ticket.GetProperty("id").GetString();
        Assert.StartsWith("KAV-", ticket.GetProperty("number").GetString());
        Assert.Equal("open", ticket.GetProperty("status").GetString());
        Assert.Equal("kavanii", ticket.GetProperty("source").GetString());
        Assert.True(ticket.GetProperty("mine").GetBoolean());
        Assert.Equal(ada.ToString(), ticket.GetProperty("raisedBy").GetProperty("userId").GetString());
        Assert.Equal("When I press Print nothing happens.", ticket.GetProperty("description").GetString());
        Assert.True(ticket.GetProperty("canReply").GetBoolean());

        var graceTicket = await Json(await graceClient.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            NewTicket("Grace's question")));

        // Ada sees hers only; Grace can't open, reply to or download from Ada's.
        var adaList = await Json(await adaClient.GetAsync($"/api/v1/practices/{practice}/tickets"));
        Assert.Equal(1, adaList.GetProperty("total").GetInt32());
        Assert.Equal(id, adaList.GetProperty("items")[0].GetProperty("id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await graceClient.GetAsync($"/api/v1/practices/{practice}/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await graceClient.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "Me too" })).StatusCode);

        // The owner sees both, and the list says which are theirs.
        var all = await Json(await owner.GetAsync($"/api/v1/practices/{practice}/tickets"));
        Assert.Equal(2, all.GetProperty("total").GetInt32());
        Assert.All(all.GetProperty("items").EnumerateArray(), t => Assert.False(t.GetProperty("mine").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/practices/{practice}/tickets/{id}")).StatusCode);
        var ownerReply = await owner.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{graceTicket.GetProperty("id").GetString()}/replies",
            new { text = "Owner adding detail", name = "The Owner" });
        Assert.Equal(HttpStatusCode.Created, ownerReply.StatusCode);
    }

    [Fact]
    public async Task One_practice_can_never_reach_another_practices_tickets()
    {
        var practiceA = Guid.NewGuid();
        var practiceB = Guid.NewGuid();
        var person = Guid.NewGuid();
        var inA = await factory.SupportServiceClient(person);
        var ticket = await Json(await inA.PostAsJsonAsync($"/api/v1/practices/{practiceA}/tickets", NewTicket()));
        var id = ticket.GetProperty("id").GetString();

        // Even the owner of practice B (and the same user id) gets 404 through B's path.
        var ownerB = await factory.SupportServiceClient(person, owner: true);
        Assert.Equal(HttpStatusCode.NotFound, (await ownerB.GetAsync($"/api/v1/practices/{practiceB}/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await ownerB.PostAsJsonAsync($"/api/v1/practices/{practiceB}/tickets/{id}/replies", new { text = "Hello" })).StatusCode);
        Assert.Equal(0, (await Json(await ownerB.GetAsync($"/api/v1/practices/{practiceB}/tickets"))).GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task The_same_idempotency_key_returns_the_same_ticket_and_makes_one()
    {
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var key = Guid.NewGuid().ToString();

        var first = await client.SendAsync(Post($"/api/v1/practices/{practice}/tickets", NewTicket(), key));
        var second = await client.SendAsync(Post($"/api/v1/practices/{practice}/tickets", NewTicket(), key));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var a = await Json(first);
        var b = await Json(second);
        Assert.Equal(a.GetProperty("id").GetString(), b.GetProperty("id").GetString());
        Assert.Equal(a.GetProperty("number").GetString(), b.GetProperty("number").GetString());
        Assert.Equal(1, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.PracticeId == practice)));

        // The same key in another practice is a different request.
        var elsewhere = await client.SendAsync(Post($"/api/v1/practices/{Guid.NewGuid()}/tickets", NewTicket(), key));
        Assert.Equal(HttpStatusCode.Created, elsewhere.StatusCode);

        // Replies too.
        var id = a.GetProperty("id").GetString();
        var replyKey = Guid.NewGuid().ToString();
        Assert.Equal(HttpStatusCode.Created,
            (await client.SendAsync(Post($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "More detail" }, replyKey))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.SendAsync(Post($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "More detail" }, replyKey))).StatusCode);
        var detail = await Json(await client.GetAsync($"/api/v1/practices/{practice}/tickets/{id}"));
        Assert.Equal(2, detail.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public async Task Staff_no_longer_choose_an_impact_and_kavanii_is_told_the_reply_time()
    {
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var created = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", new
        {
            subject = "Reminder texts", description = "Our reminder texts didn't go out this morning.", category = "other",
            name = "Ada Lovelace", email = "ada@example.test",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticket = await Json(created);
        Assert.Equal(JsonValueKind.Null, ticket.GetProperty("impact").ValueKind);
        Assert.Equal(JsonValueKind.String, ticket.GetProperty("replyByUtc").ValueKind);
        Assert.True(ticket.TryGetProperty("priority", out _));

        var bad = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", new
        {
            subject = "Reminder texts", description = "Our reminder texts didn't go out this morning.", impact = "huge",
            name = "Ada Lovelace", email = "ada@example.test",
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Bad_fields_and_files_are_refused_plainly()
    {
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var shortText = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            new { subject = "Hi", description = "short", category = "technical", impact = "low" });
        Assert.Equal(HttpStatusCode.BadRequest, shortText.StatusCode);
        Assert.Equal("invalid_request", (await Json(shortText)).GetProperty("error").GetString());

        // A text file named .png is refused by its signature.
        var fake = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            NewTicket(attachments: [new { fileName = "screen.png", contentBase64 = SupportText.Base64("not really a picture") }]));
        Assert.Equal(HttpStatusCode.BadRequest, fake.StatusCode);
        Assert.Equal("invalid_attachment", (await Json(fake)).GetProperty("error").GetString());

        var four = Enumerable.Range(0, 4).Select(i => (object)new { fileName = $"s{i}.png", contentBase64 = PngBase64 }).ToArray();
        var tooMany = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", NewTicket(attachments: four));
        Assert.Equal("invalid_attachment", (await Json(tooMany)).GetProperty("error").GetString());
        Assert.Equal(0, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.PracticeId == practice)));
    }

    [Fact]
    public async Task A_png_is_kept_with_a_safe_name_and_downloadable_by_who_may_see_the_ticket()
    {
        var practice = Guid.NewGuid();
        var me = await factory.SupportServiceClient(Guid.NewGuid());
        var created = await me.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            NewTicket(attachments: [new { fileName = "..\\..\\my screen<1>.txt", contentBase64 = PngBase64 }]));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var ticket = await Json(created);
        var file = ticket.GetProperty("messages")[0].GetProperty("attachments")[0];
        Assert.Equal("my screen-1.png", file.GetProperty("fileName").GetString());
        Assert.Equal("image/png", file.GetProperty("contentType").GetString());
        var path = $"/api/v1/practices/{practice}/tickets/{ticket.GetProperty("id").GetString()}/attachments/{file.GetProperty("id").GetString()}";

        var download = await me.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("image/png", download.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Convert.FromBase64String(PngBase64), await download.Content.ReadAsByteArrayAsync());

        var someoneElse = await factory.SupportServiceClient(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await someoneElse.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task A_reply_reopens_a_waiting_ticket_and_a_closed_ticket_refuses_replies()
    {
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var id = (await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", NewTicket())))
            .GetProperty("id").GetGuid();

        await SetStatus(id, TicketStatuses.Pending);
        var reply = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "Here you go" }));
        Assert.Equal("open", reply.GetProperty("status").GetString());

        await SetStatus(id, TicketStatuses.Closed);
        var closed = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "Hello?" });
        Assert.Equal(HttpStatusCode.Conflict, closed.StatusCode);
        Assert.Equal("ticket_closed", (await Json(closed)).GetProperty("error").GetString());
        Assert.False((await Json(await client.GetAsync($"/api/v1/practices/{practice}/tickets/{id}"))).GetProperty("canReply").GetBoolean());
    }

    [Fact]
    public async Task Internal_notes_never_reach_kavanii()
    {
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var id = (await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", NewTicket())))
            .GetProperty("id").GetGuid();
        var agent = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Secret staff note about the practice", @internal = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Try pressing Print again." })).StatusCode);

        var raw = await (await client.GetAsync($"/api/v1/practices/{practice}/tickets/{id}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Secret staff note", raw);
        Assert.Contains("Try pressing Print again.", raw);
        Assert.Contains("from Kavanii support", raw);
    }

    private Task SetStatus(Guid id, string status) => factory.WithDb(async db =>
    {
        var t = await db.SupportTickets.SingleAsync(x => x.Id == id);
        t.Status = status;
        return await db.SaveChangesAsync();
    });
}

/// <summary>Contract 6.3: availability, chat, the fallback to a ticket, polling and ending.</summary>
public sealed class SupportChatTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private Task NobodyAvailable() => factory.WithDb(async db =>
    {
        await db.SupportAgentPresence.ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, AgentStatuses.Away));
        return 0;
    });

    [Fact]
    public async Task With_nobody_available_the_message_becomes_a_ticket()
    {
        await NobodyAvailable();
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());

        var availability = await Json(await client.GetAsync("/api/v1/chat/availability"));
        Assert.False(availability.GetProperty("available").GetBoolean());
        Assert.Equal(0, availability.GetProperty("agentsOnline").GetInt32());
        Assert.True(availability.GetProperty("withinHours").GetBoolean());
        Assert.Equal("UTC", availability.GetProperty("hours").GetProperty("timeZone").GetString());

        var started = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats",
            new { text = "How do I add a second location?", name = "Ada Lovelace", email = "ada@example.test" });
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var body = await Json(started);
        Assert.Equal("ticket", body.GetProperty("mode").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("chat").ValueKind);
        var ticket = body.GetProperty("ticket");
        Assert.Equal("chat", ticket.GetProperty("source").GetString());
        Assert.Equal("open", ticket.GetProperty("status").GetString());
        Assert.Contains("second location", ticket.GetProperty("subject").GetString());
        Assert.Equal(0, await factory.WithDb(db => db.SupportChats.CountAsync(c => c.PracticeId == practice)));
    }

    [Fact]
    public async Task An_agent_offline_for_over_two_minutes_doesnt_count()
    {
        await NobodyAvailable();
        var agent = await factory.SeedStaff(StaffRole.Support);
        await factory.MakeAvailable(agent.Id);
        await factory.WithDb(async db =>
        {
            var p = await db.SupportAgentPresence.SingleAsync(x => x.StaffUserId == agent.Id);
            p.LastSeenUtc = DateTime.UtcNow.AddMinutes(-3);
            return await db.SaveChangesAsync();
        });
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        Assert.False((await Json(await client.GetAsync("/api/v1/chat/availability"))).GetProperty("available").GetBoolean());

        // Billing staff never count, even when marked Available.
        var billing = await factory.SeedStaff(StaffRole.Billing);
        await factory.MakeAvailable(billing.Id);
        Assert.Equal(0, (await Json(await client.GetAsync("/api/v1/chat/availability"))).GetProperty("agentsOnline").GetInt32());
    }

    [Fact]
    public async Task A_live_chat_polls_new_messages_and_ends_as_a_ticket()
    {
        await NobodyAvailable();
        var staff = await factory.SeedStaff(StaffRole.Support);
        await factory.MakeAvailable(staff.Id);
        var practice = Guid.NewGuid();
        var person = Guid.NewGuid();
        var client = await factory.SupportServiceClient(person);
        Assert.True((await Json(await client.GetAsync("/api/v1/chat/availability"))).GetProperty("available").GetBoolean());

        var key = Guid.NewGuid().ToString();
        var request = () =>
        {
            var r = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/practices/{practice}/chats")
            {
                Content = JsonContent.Create(new { text = "Can someone help with invoices?", name = "Ada Lovelace" }),
            };
            r.Headers.Add("Idempotency-Key", key);
            return r;
        };
        var started = await client.SendAsync(request());
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var body = await Json(started);
        Assert.Equal("chat", body.GetProperty("mode").GetString());
        var chat = body.GetProperty("chat");
        var chatId = chat.GetProperty("chatId").GetString();
        Assert.Equal("waiting", chat.GetProperty("state").GetString());
        var firstId = chat.GetProperty("messages")[0].GetProperty("id").GetInt64();

        // A retry of the start returns the same chat.
        var again = await client.SendAsync(request());
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(chatId, (await Json(again)).GetProperty("chat").GetProperty("chatId").GetString());

        // The agent takes it and answers.
        var agent = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/chats/{chatId}/accept", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await agent.PostAsJsonAsync($"/api/support/chats/{chatId}/messages", new { text = "Hi Ada, I can help." })).StatusCode);

        // Polling after the first message gets only the new ones.
        var polled = await Json(await client.GetAsync($"/api/v1/practices/{practice}/chats/{chatId}?after={firstId}"));
        Assert.Equal("active", polled.GetProperty("state").GetString());
        var newer = polled.GetProperty("messages").EnumerateArray().ToList();
        Assert.All(newer, m => Assert.True(m.GetProperty("id").GetInt64() > firstId));
        Assert.Contains(newer, m => m.GetProperty("from").GetString() == "support" &&
                                    m.GetProperty("text").GetString() == "Hi Ada, I can help.");
        Assert.Contains(newer, m => m.GetProperty("from").GetString() == "system");
        Assert.NotNull(polled.GetProperty("agentName").GetString());

        // The person writes back, then ends it; after that the chat refuses messages but the ticket stays.
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats/{chatId}/messages", new { text = "Thanks!" })).StatusCode);
        var ended = await Json(await client.PostAsync($"/api/v1/practices/{practice}/chats/{chatId}/end", null));
        Assert.Equal("ended", ended.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/practices/{practice}/chats/{chatId}/end", null)).StatusCode);
        var late = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats/{chatId}/messages", new { text = "One more thing" });
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("chat_ended", (await Json(late)).GetProperty("error").GetString());

        var ticketId = chat.GetProperty("ticketId").GetString();
        var ticket = await Json(await client.GetAsync($"/api/v1/practices/{practice}/tickets/{ticketId}"));
        Assert.Equal(chatId, ticket.GetProperty("chatId").GetString());
        Assert.Contains(ticket.GetProperty("messages").EnumerateArray(), m => m.GetProperty("text").GetString() == "Thanks!");

        // Someone else in the practice can't see the chat; the owner can.
        var other = await factory.SupportServiceClient(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/v1/practices/{practice}/chats/{chatId}")).StatusCode);
        var owner = await factory.SupportServiceClient(Guid.NewGuid(), owner: true);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/practices/{practice}/chats/{chatId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/v1/practices/{Guid.NewGuid()}/chats/{chatId}")).StatusCode);
    }

    [Fact]
    public async Task Leave_a_message_makes_a_ticket_even_when_someone_is_available()
    {
        var staff = await factory.SeedStaff(StaffRole.Admin);
        await factory.MakeAvailable(staff.Id);
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var body = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats",
            new { text = "No rush: how do I export?", leaveMessage = true }));
        Assert.Equal("ticket", body.GetProperty("mode").GetString());
    }
}
