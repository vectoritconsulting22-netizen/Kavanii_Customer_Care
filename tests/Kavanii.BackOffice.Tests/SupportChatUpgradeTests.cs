using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Shared helpers for the chat upgrade tests: knowledge base articles and website chat clients.</summary>
internal static class ChatTestKit
{
    public static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    /// <summary>A made-up word (letters only) so one test's article never answers another test's question.</summary>
    public static string Word() => "zq" + new string(Guid.NewGuid().ToString("N").Where(char.IsLetter).Take(6).ToArray()).PadRight(6, 'x');

    public static Task<Guid> SeedArticle(BackOfficeFactory factory, string title, string body, bool published = true,
        bool usableByAi = true, string audience = KbAudiences.Public, string? tags = null) => factory.WithDb(async db =>
    {
        var now = DateTime.UtcNow;
        var a = new KbArticle
        {
            Slug = "a-" + Guid.NewGuid().ToString("N")[..12], Title = title, Kind = KbKinds.Guide, Audience = audience,
            Status = published ? KbStatuses.Published : KbStatuses.Draft, CurrentVersion = 1,
            PublishedVersion = published ? 1 : null, PublishedTitle = published ? title : null, UsableByAi = usableByAi,
            Tags = tags, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<KbArticle>().Add(a);
        db.Set<KbArticleVersion>().Add(new KbArticleVersion
        {
            ArticleId = a.Id, Version = 1, Title = title, Body = body, Summary = "A short guide.", AuthorId = Guid.NewGuid(),
            AuthorName = "Test author", CreatedUtc = now,
        });
        await db.SaveChangesAsync();
        return a.Id;
    });

    public static async Task<(string Token, JsonElement Chat)> StartWebChat(BackOfficeFactory factory, string question,
        string name = "Vera Visitor", string email = "vera@example.test")
    {
        var response = await factory.Client().PostAsJsonAsync("/api/public/chat/start", new { name, email, question });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await Json(response);
        return (body.GetProperty("token").GetString()!, body.GetProperty("chat"));
    }

    public static HttpClient Visitor(BackOfficeFactory factory, string token)
    {
        var client = factory.Client();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public static IEnumerable<JsonElement> Messages(JsonElement chat) => chat.GetProperty("messages").EnumerateArray();

    public static bool FromAssistant(JsonElement m) => m.GetProperty("author").GetString() == ChatAssistant.Name;

    /// <summary>A signed-in Support agent set to Available; returns the client and their id.</summary>
    public static async Task<(HttpClient Client, Guid Id)> AvailableAgent(BackOfficeFactory factory)
    {
        var agent = await factory.SignedInClient(Kavanii.BackOffice.Api.Data.StaffRole.Support);
        var presence = await agent.PostAsJsonAsync("/api/support/presence", new { status = "available" });
        presence.EnsureSuccessStatusCode();
        var me = await Json(await agent.GetAsync("/api/auth/me"));
        return (agent, Guid.Parse(me.GetProperty("id").GetString()!));
    }

    public static void HighLimits(BackOfficeFactory factory)
    {
        factory.Settings[PublicChatRateLimit.StartsKey] = "10000";
        factory.Settings[PublicChatRateLimit.PermitsKey] = "10000";
    }
}

/// <summary>The website chat: start, poll, send, token isolation, masking, the assistant, hand-over and CSAT.</summary>
public sealed class SupportChatWebTests : IClassFixture<BackOfficeFactory>
{
    private readonly BackOfficeFactory factory;

    public SupportChatWebTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        ChatTestKit.HighLimits(factory);
    }

    [Fact]
    public async Task A_visitor_starts_polls_and_sends_and_one_token_never_opens_another_chat()
    {
        var (tokenA, chatA) = await ChatTestKit.StartWebChat(factory, "Hello, do you have a demo?", "Ada Visitor", "ada@example.test");
        var (tokenB, chatB) = await ChatTestKit.StartWebChat(factory, "Is there an app for phones?", "Bob Visitor", "bob@example.test");
        Assert.NotEqual(tokenA, tokenB);
        Assert.True(tokenA.Length >= 43);
        Assert.Contains("patient details", chatA.GetProperty("warning").GetString());

        // Only the hash is kept.
        var idA = Guid.Parse(chatA.GetProperty("chatId").GetString()!);
        var session = await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == idA));
        Assert.Equal(SupportPublicChatEndpoints.HashToken(tokenA), session.TokenHash);
        Assert.NotEqual(tokenA, session.TokenHash);

        // A website chat is a ticket with source web-chat and no practice.
        var ticket = await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == session.TicketId));
        Assert.Equal(TicketSources.WebChat, ticket.Source);
        Assert.Null(ticket.PracticeId);
        Assert.Equal("ada@example.test", ticket.RequesterEmail);

        var a = ChatTestKit.Visitor(factory, tokenA);
        var b = ChatTestKit.Visitor(factory, tokenB);
        var sent = await a.PostAsJsonAsync("/api/public/chat/messages", new { text = "Only Ada should see this." });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var sentId = (await ChatTestKit.Json(sent)).GetProperty("message").GetProperty("id").GetInt64();

        var pollA = await ChatTestKit.Json(await a.GetAsync("/api/public/chat/messages"));
        var pollB = await ChatTestKit.Json(await b.GetAsync("/api/public/chat/messages"));
        Assert.Equal(idA.ToString(), pollA.GetProperty("chatId").GetString());
        Assert.Equal(chatB.GetProperty("chatId").GetString(), pollB.GetProperty("chatId").GetString());
        Assert.Contains(ChatTestKit.Messages(pollA), m => m.GetProperty("text").GetString() == "Only Ada should see this.");
        Assert.DoesNotContain(ChatTestKit.Messages(pollB), m => m.GetProperty("text").GetString() == "Only Ada should see this.");
        Assert.DoesNotContain(ChatTestKit.Messages(pollB), m => m.GetProperty("author").GetString() == "Ada Visitor");

        // "after" returns only newer messages.
        var after = await ChatTestKit.Json(await a.GetAsync($"/api/public/chat/messages?after={sentId}"));
        Assert.All(ChatTestKit.Messages(after), m => Assert.True(m.GetProperty("id").GetInt64() > sentId));

        // No token, a made-up token, or a staff session get nothing.
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.Client().GetAsync("/api/public/chat/messages")).StatusCode);
        var forged = ChatTestKit.Visitor(factory, SupportPublicChatEndpoints.NewToken());
        Assert.Equal(HttpStatusCode.Unauthorized, (await forged.GetAsync("/api/public/chat/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await forged.PostAsJsonAsync("/api/public/chat/messages", new { text = "hi" })).StatusCode);
        var hashAsToken = ChatTestKit.Visitor(factory, session.TokenHash!);
        Assert.Equal(HttpStatusCode.Unauthorized, (await hashAsToken.GetAsync("/api/public/chat/messages")).StatusCode);

        // Bad starts.
        var bad = await factory.Client().PostAsJsonAsync("/api/public/chat/start", new { name = "X", email = "nope", question = "Hi" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task Medicare_numbers_are_masked_before_saving()
    {
        var (token, chat) = await ChatTestKit.StartWebChat(factory, "Her Medicare number is 2123 45670 1, can you look?");
        var first = ChatTestKit.Messages(chat).First(m => m.GetProperty("from").GetString() == "customer").GetProperty("text").GetString()!;
        Assert.Contains(PatientDataMask.Replacement, first);
        Assert.DoesNotContain("45670", first);

        var visitor = ChatTestKit.Visitor(factory, token);
        var sent = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages",
            new { text = "Sorry, it's 2123456701. Call me on 0412 345 678." }));
        Assert.True(sent.GetProperty("masked").GetBoolean());
        var text = sent.GetProperty("message").GetProperty("text").GetString()!;
        Assert.DoesNotContain("2123456701", text);
        Assert.Contains("0412 345 678", text);

        var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
        var stored = await factory.WithDb(async db =>
        {
            var ticketId = (await db.SupportChats.AsNoTracking().SingleAsync(c => c.Id == chatId)).TicketId;
            return await db.SupportMessages.AsNoTracking().Where(m => m.TicketId == ticketId).Select(m => m.Text).ToListAsync();
        });
        Assert.DoesNotContain(stored, t => t.Contains("2123456701") || t.Contains("45670"));

        Assert.Equal("Call [Medicare number removed] now", PatientDataMask.Mask("Call 3123-45670-1 now", out var masked));
        Assert.True(masked);
        Assert.Equal("IHI [Medicare number removed]", PatientDataMask.Mask("IHI 8003 6012 3456 7890", out _));
        Assert.Equal("Ring (02) 9876 5432", PatientDataMask.Mask("Ring (02) 9876 5432", out masked));
        Assert.False(masked);
    }

    [Fact]
    public async Task The_assistant_answers_from_a_published_ai_usable_article_and_hands_over_otherwise()
    {
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Setting up {word} locations", $"Open Settings, then {word} locations, then Add.");
        var draftWord = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Exporting {draftWord} spreadsheets", "Draft only.", published: false);
        var lockedWord = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Rostering {lockedWord} shifts", "Not for the assistant.", usableByAi: false);
        var staffWord = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Escalating {staffWord} incidents internally", "Staff only.",
            audience: KbAudiences.Staff);

        // A confident match: the assistant says it's automated and offers the article; the chat stays with it.
        var (token, chat) = await ChatTestKit.StartWebChat(factory, $"How do I set up {word} locations?");
        Assert.True(chat.GetProperty("withAssistant").GetBoolean());
        var answer = ChatTestKit.Messages(chat).Single(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
        Assert.StartsWith("I'm Kavanii's assistant (automated).", answer);
        Assert.Contains($"Setting up {word} locations", answer);

        // A thank-you or "that's not what I meant" keeps it with the assistant; two questions in a row that it can't
        // answer (it asks them to rephrase the first time) hand over.
        var visitor = ChatTestKit.Visitor(factory, token);
        var thanks = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages", new { text = "Thanks!" }));
        Assert.True(thanks.GetProperty("chat").GetProperty("withAssistant").GetBoolean());
        var notMeant = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages",
            new { text = "Actually that isn't what I meant at all." }));
        Assert.True(notMeant.GetProperty("chat").GetProperty("withAssistant").GetBoolean());
        var odd = ChatTestKit.Word();
        var once = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages", new { text = $"{odd} zorbing?" }));
        Assert.True(once.GetProperty("chat").GetProperty("withAssistant").GetBoolean());
        Assert.Contains(ChatTestKit.Messages(once.GetProperty("chat")), m => m.GetProperty("text").GetString()!.EndsWith(WebsiteChatRules.Clarify));
        var twice = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages", new { text = $"{odd} blorping?" }));
        Assert.False(twice.GetProperty("chat").GetProperty("withAssistant").GetBoolean());

        // The transcript stays on the ticket, with the staff notes.
        var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
        var (notes, session) = await factory.WithDb(async db =>
        {
            var s = await db.Set<SupportChatSession>().AsNoTracking().SingleAsync(x => x.ChatId == chatId);
            var all = await db.SupportMessages.AsNoTracking().Where(m => m.TicketId == s.TicketId).OrderBy(m => m.Id).ToListAsync();
            return (all, s);
        });
        Assert.Equal(ChatHandlers.Person, session.Handler);
        Assert.Equal(WebsiteChatRules.Unanswered, session.HandoverReason);
        Assert.Contains(notes, m => m.Visibility == MessageVisibility.Internal && m.Text.StartsWith("AI agent handed over: needs a person"));
        Assert.Contains(notes, m => m.Visibility == MessageVisibility.Internal && m.Text.Contains($"{odd} zorbing?"));
        Assert.Contains(notes, m => m.Text == $"How do I set up {word} locations?");
        Assert.Contains(notes, m => m.Channel == MessageChannels.Ai);
        Assert.Null((await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == session.TicketId))).FirstResponseUtc);

        // Draft, not-for-AI and staff-only articles are never used: the visitor is asked to rephrase instead.
        foreach (var question in new[]
                 {
                     $"How do I export {draftWord} spreadsheets?", $"Help with rostering {lockedWord} shifts",
                     $"Escalating {staffWord} incidents internally?", "Something nobody has written about",
                 })
        {
            var (_, other) = await ChatTestKit.StartWebChat(factory, question);
            Assert.True(other.GetProperty("withAssistant").GetBoolean());
            var said = ChatTestKit.Messages(other).Single(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
            Assert.EndsWith(WebsiteChatRules.Clarify, said);
        }

        // Cancelling is explained, and patient details are refused, without bringing in a person.
        var (_, billing) = await ChatTestKit.StartWebChat(factory, $"I want to cancel my subscription for {word} locations");
        Assert.True(billing.GetProperty("withAssistant").GetBoolean());
        Assert.Contains(ChatTestKit.Messages(billing), m => m.GetProperty("text").GetString()!.Contains("Settings → Subscription"));
        var (_, patient) = await ChatTestKit.StartWebChat(factory, $"Can you check a patient's record in {word} locations?");
        Assert.True(patient.GetProperty("withAssistant").GetBoolean());
        Assert.Contains(ChatTestKit.Messages(patient), m => m.GetProperty("text").GetString()!.Contains("don't share patient"));
    }

    [Fact]
    public async Task Talk_to_a_person_hands_over_by_text_or_by_the_button()
    {
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Printing {word} labels", "Choose Print.", tags: "printing");

        var (token, chat) = await ChatTestKit.StartWebChat(factory, $"Printing {word} labels?");
        Assert.True(chat.GetProperty("withAssistant").GetBoolean());
        var visitor = ChatTestKit.Visitor(factory, token);
        var asked = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages",
            new { text = "Can I talk to a person please?" }));
        Assert.False(asked.GetProperty("chat").GetProperty("withAssistant").GetBoolean());
        var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
        Assert.Equal(ChatAssistant.AskedForPerson,
            (await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == chatId))).HandoverReason);

        var (token2, chat2) = await ChatTestKit.StartWebChat(factory, $"Printing {word} labels please");
        Assert.True(chat2.GetProperty("withAssistant").GetBoolean());
        var button = await ChatTestKit.Json(await ChatTestKit.Visitor(factory, token2).PostAsync("/api/public/chat/person", null));
        Assert.False(button.GetProperty("withAssistant").GetBoolean());

        // Staff see it in Waiting with the reason, as a website visitor.
        var (agent, _) = await ChatTestKit.AvailableAgent(factory);
        var queue = await ChatTestKit.Json(await agent.GetAsync("/api/support/chats"));
        var row = queue.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetString() == chatId.ToString());
        Assert.Equal("website", row.GetProperty("source").GetString());
        Assert.Equal("person", row.GetProperty("handler").GetString());
        Assert.Equal("waiting", row.GetProperty("state").GetString());
        Assert.False(row.GetProperty("verified").GetBoolean());
        Assert.Equal(60, queue.GetProperty("firstReplySeconds").GetInt32());
    }

    [Fact]
    public async Task A_visitor_rates_the_chat_once_it_has_ended()
    {
        var (token, _) = await ChatTestKit.StartWebChat(factory, "Just a quick hello about nothing in particular");
        var visitor = ChatTestKit.Visitor(factory, token);
        Assert.Equal(HttpStatusCode.Conflict, (await visitor.PostAsJsonAsync("/api/public/chat/rating", new { score = 5 })).StatusCode);

        var ended = await ChatTestKit.Json(await visitor.PostAsync("/api/public/chat/end", null));
        Assert.Equal("ended", ended.GetProperty("state").GetString());
        Assert.True(ended.GetProperty("canRate").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict,
            (await visitor.PostAsJsonAsync("/api/public/chat/messages", new { text = "One more" })).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync("/api/public/chat/rating", new { score = 6 })).StatusCode);
        var rated = await visitor.PostAsJsonAsync("/api/public/chat/rating", new { score = 4, comment = "Quick and clear." });
        Assert.Equal(HttpStatusCode.OK, rated.StatusCode);
        var body = await ChatTestKit.Json(rated);
        Assert.Equal(4, body.GetProperty("rating").GetInt32());
        Assert.False(body.GetProperty("canRate").GetBoolean());

        var chatId = Guid.Parse(body.GetProperty("chatId").GetString()!);
        var ticket = await factory.WithDb(async db =>
        {
            var c = await db.SupportChats.AsNoTracking().SingleAsync(x => x.Id == chatId);
            return await db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == c.TicketId);
        });
        Assert.Equal(4, ticket.CsatScore);
        Assert.Equal("Quick and clear.", ticket.CsatComment);
    }

    [Fact]
    public async Task Staff_link_a_website_chat_to_a_customer_and_Kavanii_still_sees_source_chat()
    {
        var (_, chat) = await ChatTestKit.StartWebChat(factory, "I'm a customer, my login isn't working", "Owen Owner", "owen@example.test");
        var chatId = chat.GetProperty("chatId").GetString();
        var ticketId = (await factory.WithDb(db => db.SupportChats.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(chatId!)))).TicketId;
        var (agent, _) = await ChatTestKit.AvailableAgent(factory);

        var context = await ChatTestKit.Json(await agent.GetAsync($"/api/support/chats/{chatId}/context"));
        Assert.Equal(JsonValueKind.Null, context.GetProperty("customer").ValueKind);
        Assert.False(context.GetProperty("visitor").GetProperty("verified").GetBoolean());

        var account = await factory.SeedAccount();
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsJsonAsync($"/api/support/tickets/{ticketId}/practice",
            new { practiceId = account.PracticeId })).StatusCode);
        context = await ChatTestKit.Json(await agent.GetAsync($"/api/support/chats/{chatId}/context"));
        Assert.Equal(account.PracticeName, context.GetProperty("customer").GetProperty("name").GetString());
        Assert.Equal("KAV102", context.GetProperty("customer").GetProperty("planCode").GetString());
        Assert.True(context.GetProperty("visitor").GetProperty("verified").GetBoolean());

        // Call back: a task on the ticket.
        var callback = await agent.PostAsJsonAsync($"/api/support/tickets/{ticketId}/callbacks",
            new { phone = "0412 345 678", preferredTime = "after 2 pm" });
        Assert.Equal(HttpStatusCode.Created, callback.StatusCode);
        Assert.Single((await ChatTestKit.Json(await agent.GetAsync($"/api/support/chats/{chatId}/context")))
            .GetProperty("callbacks").EnumerateArray());

        // Kavanii's owner now sees the ticket with a source it knows.
        var owner = await factory.SupportServiceClient(Guid.NewGuid(), owner: true);
        var list = await ChatTestKit.Json(await owner.GetAsync($"/api/v1/practices/{account.PracticeId}/tickets"));
        var item = list.GetProperty("items").EnumerateArray().Single(t => t.GetProperty("id").GetString() == ticketId.ToString());
        Assert.Equal("chat", item.GetProperty("source").GetString());
    }
}

/// <summary>Capacity and Kavanii chats with the assistant off (the default).</summary>
public sealed class SupportChatRoutingTests : IClassFixture<BackOfficeFactory>
{
    private readonly BackOfficeFactory factory;

    public SupportChatRoutingTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        ChatTestKit.HighLimits(factory);
    }

    private async Task<string> StartKavaniiChat(string text)
    {
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var response = await client.PostAsJsonAsync($"/api/v1/practices/{Guid.NewGuid()}/chats", new { text, name = "Ada Lovelace" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ChatTestKit.Json(response);
        Assert.Equal("chat", body.GetProperty("mode").GetString());
        return body.GetProperty("chat").GetProperty("chatId").GetString()!;
    }

    [Fact]
    public async Task An_agent_takes_up_to_three_chats_at_once()
    {
        var (agent, _) = await ChatTestKit.AvailableAgent(factory);
        var ids = new List<string>();
        for (var i = 0; i < 4; i++) ids.Add(await StartKavaniiChat($"Question number {i} about appointments"));

        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/chats/{ids[i]}/accept", null)).StatusCode);
        var fourth = await agent.PostAsync($"/api/support/chats/{ids[3]}/accept", null);
        Assert.Equal(HttpStatusCode.Conflict, fourth.StatusCode);
        Assert.Contains("3 chats", (await fourth.Content.ReadAsStringAsync()));

        var queue = await ChatTestKit.Json(await agent.GetAsync("/api/support/chats"));
        Assert.Equal(3, queue.GetProperty("maxChatsPerAgent").GetInt32());
        Assert.Equal(3, queue.GetProperty("myActive").GetInt32());

        // Ending one makes room.
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/chats/{ids[0]}/end", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/chats/{ids[3]}/accept", null)).StatusCode);
    }

    [Fact]
    public async Task Kavanii_chats_go_straight_to_people_when_ChatAiFirst_is_off()
    {
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Booking {word} appointments", "Open the calendar.", audience: KbAudiences.Customers);
        var (agent, agentId) = await ChatTestKit.AvailableAgent(factory);

        var practice = Guid.NewGuid();
        var person = Guid.NewGuid();
        var client = await factory.SupportServiceClient(person);
        var response = await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats",
            new { text = $"Booking {word} appointments?", name = "Ada Lovelace" });
        var body = await ChatTestKit.Json(response);
        var chat = body.GetProperty("chat");
        var chatId = chat.GetProperty("chatId").GetString()!;
        Assert.Equal("waiting", chat.GetProperty("state").GetString());
        Assert.Single(ChatTestKit.Messages(chat));
        Assert.Equal("chat", body.GetProperty("ticket").GetProperty("source").GetString());

        // A follow-up gets no automated answer either, and nothing extra is stored.
        await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats/{chatId}/messages", new { text = "Hello?" });
        var polled = await ChatTestKit.Json(await client.GetAsync($"/api/v1/practices/{practice}/chats/{chatId}"));
        Assert.DoesNotContain(ChatTestKit.Messages(polled), ChatTestKit.FromAssistant);
        Assert.Equal(0, await factory.WithDb(db => db.Set<SupportChatSession>().CountAsync(s => s.ChatId == Guid.Parse(chatId))));

        // Waiting for a person, offered to an available agent, with the one-minute first reply timer.
        var queue = await ChatTestKit.Json(await agent.GetAsync("/api/support/chats"));
        var row = queue.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("id").GetString() == chatId);
        Assert.Equal("kavanii", row.GetProperty("source").GetString());
        Assert.Equal("person", row.GetProperty("handler").GetString());
        Assert.NotEqual(JsonValueKind.Null, row.GetProperty("offeredToId").ValueKind);
        var queued = row.GetProperty("queuedUtc").GetDateTime();
        Assert.Equal(queued.AddSeconds(60), row.GetProperty("firstReplyDueUtc").GetDateTime());

        // Transfer: the agent takes it, then hands it to a colleague who is available.
        Assert.Equal(HttpStatusCode.OK, (await agent.PostAsync($"/api/support/chats/{chatId}/accept", null)).StatusCode);
        var (_, otherId) = await ChatTestKit.AvailableAgent(factory);
        var moved = await agent.PostAsJsonAsync($"/api/support/chats/{chatId}/transfer", new { staffId = otherId });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var after = await factory.WithDb(db => db.SupportChats.AsNoTracking().SingleAsync(c => c.Id == Guid.Parse(chatId)));
        Assert.Equal(otherId, after.AgentId);
        Assert.NotEqual(agentId, after.AgentId);
    }
}

/// <summary>Support:ChatAiFirst = true: Kavanii chats get the assistant first too.</summary>
public sealed class SupportChatAiFirstTests : IClassFixture<BackOfficeFactory>
{
    private readonly BackOfficeFactory factory;

    public SupportChatAiFirstTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        factory.Settings[ChatAssistant.AiFirstKey] = "true";
    }

    [Fact]
    public async Task Kavanii_chats_get_the_assistant_first_when_the_setting_is_on()
    {
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(factory, $"Booking {word} appointments", "Open the calendar.", audience: KbAudiences.Customers);
        await ChatTestKit.AvailableAgent(factory);

        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var body = await ChatTestKit.Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats",
            new { text = $"Booking {word} appointments?", name = "Ada Lovelace" }));
        var chat = body.GetProperty("chat");
        var said = ChatTestKit.Messages(chat).Single(ChatTestKit.FromAssistant);
        Assert.Equal("system", said.GetProperty("from").GetString());
        Assert.Contains($"Booking {word} appointments", said.GetProperty("text").GetString());

        // "Talk to a person" hands over; Kavanii is told through the usual chat.message events.
        var chatId = chat.GetProperty("chatId").GetString();
        await client.PostAsJsonAsync($"/api/v1/practices/{practice}/chats/{chatId}/messages", new { text = "I'd like to speak to a person" });
        var session = await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == Guid.Parse(chatId!)));
        Assert.Equal(ChatHandlers.Person, session.Handler);
        Assert.True(await factory.WithDb(db => db.SupportOutbox.AnyAsync(o => o.TicketId == session.TicketId && o.PayloadJson.Contains("chat.message"))));
    }
}
