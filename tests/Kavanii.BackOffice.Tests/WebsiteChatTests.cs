using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Support → Website chat: settings, the public config, publishing to the website, and the sales path.</summary>
public sealed class WebsiteChatTests : IClassFixture<BackOfficeFactory>
{
    private readonly BackOfficeFactory factory;

    public WebsiteChatTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        ChatTestKit.HighLimits(factory);
    }

    // ---------- Settings rules ----------

    [Fact]
    public void Settings_are_checked()
    {
        Assert.Null(WebsiteChat.Validate(WebsiteChat.ColourKey, "#0f6e6e"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.ColourKey, "teal"));
        Assert.Null(WebsiteChat.Validate(WebsiteChat.PositionKey, "left"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.PositionKey, "top"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.TitleKey, new string('x', 41)));
        Assert.Null(WebsiteChat.Validate(WebsiteChat.OriginsKey, "https://kavanii.com.au, http://localhost:4321"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.OriginsKey, "http://kavanii.com.au"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.OriginsKey, "https://kavanii.com.au/pricing"));
        Assert.Null(WebsiteChat.Validate(WebsiteChat.PublicUrlKey, "https://support.kavanii.com.au"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.PublicUrlKey, "https://support.kavanii.com.au/api"));
        Assert.Null(WebsiteChat.Validate(WebsiteChat.ScriptPathKey, "public/kavanii-chat.js"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.ScriptPathKey, "public/kavanii-chat.css"));
        Assert.Null(WebsiteChat.Validate(WebsiteChat.BookingUrlKey, "https://calendly.com/kavanii/demo"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.BookingUrlKey, "http://calendly.com/kavanii/demo"));
        Assert.NotNull(WebsiteChat.Validate(WebsiteChat.BookingUrlKey, "javascript:alert(1)"));
        Assert.NotNull(WebsiteChat.Validate("Some:OtherKey", "x"));
    }

    [Fact]
    public void The_script_tag_goes_before_the_last_body_close_once()
    {
        var layout = "<html>\n  <body>\n    <main></main>\n  </body>\n</html>\n";
        var updated = WebsiteChat.AddToLayout(layout, "/kavanii-chat.js")!;
        Assert.Contains("    <script src=\"/kavanii-chat.js\" defer></script>\n  </body>", updated);
        Assert.Equal(updated, WebsiteChat.AddToLayout(updated, "/kavanii-chat.js"));
        Assert.Equal("<p>x</p><script src=\"/c.js\" defer></script></body>", WebsiteChat.AddToLayout("<p>x</p></body>", "/c.js"));
        Assert.Null(WebsiteChat.AddToLayout("<div>no body</div>", "/c.js"));
        Assert.Equal("/kavanii-chat.js", WebsiteChat.ScriptUrl("public/kavanii-chat.js"));
        Assert.Equal("/js/chat.js", WebsiteChat.ScriptUrl("static/js/chat.js"));
    }

    [Fact]
    public void The_origin_check_reads_the_allowed_list()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WebsiteChat.OriginsKey] = "https://kavanii.com.au/, https://www.kavanii.com.au",
        }).Build();
        Assert.True(WebsiteChat.OriginAllowed(config, "https://kavanii.com.au"));
        Assert.True(WebsiteChat.OriginAllowed(config, "https://WWW.kavanii.com.au"));
        Assert.False(WebsiteChat.OriginAllowed(config, "https://evil.example"));
    }

    // ---------- Sales questions ----------

    [Theory]
    [InlineData("Can I book a demo?", true, true)]
    [InlineData("I'd like to talk to someone in sales", true, true)]
    // Prices are answered (the chat becomes a sales enquiry), not handed over.
    [InlineData("How much is Kavanii? What's the pricing for 3 practitioners?", true, false)]
    [InlineData("We're thinking of switching to Kavanii from another system", true, true)]
    [InlineData("What's the pricing for 3 practitioners?", false, false)]
    [InlineData("I want to cancel my subscription", true, false)]
    [InlineData("Can I see a demo with a patient's record?", true, false)]
    [InlineData("How do I print labels?", true, false)]
    // The welcome's standard buttons.
    [InlineData("Explore Kavanii features", true, false)]
    [InlineData("View pricing and plans", true, false)]
    [InlineData("Book a personalised demo", true, true)]
    [InlineData("Start my free trial", true, true)]
    [InlineData("Talk to our team", true, true)]
    public async Task Sales_questions_are_spotted(string text, bool websiteVisitor, bool sales)
    {
        var decision = await factory.WithDb(db =>
            new KnowledgeChatAgent(db).RespondAsync(new ChatAgentRequest(text, 0, websiteVisitor), default));
        Assert.Equal(sales, decision.Sales);
        if (sales) Assert.True(decision.HandOver);
    }

    [Fact]
    public async Task A_sales_chat_offers_the_booking_link_then_goes_to_an_online_salesperson()
    {
        const string booking = "https://calendly.com/kavanii-test/demo";
        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsJsonAsync("/api/support/website-chat", new { enabled = true, bookingUrl = booking })).StatusCode);

        // Nobody in sales online: the booking link, no "nobody is free" line, and the ticket is tagged sales.
        var (_, first) = await ChatTestKit.StartWebChat(factory, "Hi, can I book a demo for our clinic?");
        Assert.False(first.GetProperty("withAssistant").GetBoolean());
        var fromAssistant = ChatTestKit.Messages(first).Where(ChatTestKit.FromAssistant).ToList();
        var said = fromAssistant[0].GetProperty("text").GetString()!;
        Assert.Contains(booking, said);
        // While nobody from sales is online, the assistant asks one question about the practice (chat intelligence).
        Assert.Equal(2, fromAssistant.Count);
        Assert.Contains("what kind of practice", fromAssistant[1].GetProperty("text").GetString()!);
        Assert.Contains("sales team isn't online", said);
        Assert.DoesNotContain("Nobody is free", said);
        var firstTicket = await Ticket(first);
        Assert.Contains(SalesChat.Tag, firstTicket.Tags);
        Assert.Null(firstTicket.AssigneeId);

        // A support agent online isn't a salesperson.
        await ChatTestKit.AvailableAgent(factory);
        var (_, second) = await ChatTestKit.StartWebChat(factory, "I'd like to talk to your sales team");
        Assert.Contains(booking, ChatTestKit.Messages(second).First(ChatTestKit.FromAssistant).GetProperty("text").GetString());

        // A salesperson online (the "sales" skill): the chat is theirs and the visitor is told they're joining.
        var (_, salesId) = await ChatTestKit.AvailableAgent(factory);
        await factory.WithDb(async db =>
        {
            db.Set<StaffSkill>().Add(new StaffSkill { StaffId = salesId, Skill = SalesChat.Skill });
            return await db.SaveChangesAsync();
        });
        var (_, third) = await ChatTestKit.StartWebChat(factory, "What's your pricing? We're switching to Kavanii soon.");
        var joined = ChatTestKit.Messages(third).Single(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
        Assert.Contains("from our sales team", joined);
        Assert.DoesNotContain(booking, joined);
        var thirdTicket = await Ticket(third);
        Assert.Equal(salesId, thirdTicket.AssigneeId);
        var chatId = Guid.Parse(third.GetProperty("chatId").GetString()!);
        var session = await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == chatId));
        Assert.Equal(ChatHandlers.Person, session.Handler);
        Assert.StartsWith(ChatAssistant.SalesReason, session.HandoverReason);

        // Someone with the Sales role (and the desk permission to take chats) counts too.
        var salesRole = await factory.SeedStaff(StaffRole.Sales);
        await factory.WithDb(async db =>
        {
            var u = await db.StaffUsers.SingleAsync(s => s.Id == salesRole.Id);
            u.Permissions = Perms.Encode([.. Perms.Defaults(StaffRole.Sales), Perms.TicketsView, Perms.TicketsEdit]);
            db.SupportAgentPresence.Add(new SupportAgentPresence
            {
                StaffUserId = u.Id, Status = AgentStatuses.Available, LastSeenUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
            return await db.SaveChangesAsync();
        });
        var online = await factory.WithDb(db => SalesChat.OnlineSalesAsync(db, DateTime.UtcNow, default));
        Assert.Contains(online, p => p.Id == salesRole.Id);
        Assert.Contains(online, p => p.Id == salesId);
    }

    [Fact]
    public async Task Welcome_buttons_answer_book_a_demo_or_find_the_team()
    {
        // Its own server: other tests here leave salespeople and agents online.
        await using var factory = new BackOfficeFactory();
        Task<SupportTicket> Ticket(JsonElement chat) => factory.WithDb(async db =>
        {
            var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
            var session = await db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == chatId);
            return await db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == session.TicketId);
        });

        async Task<(string Token, JsonElement Chat)> Pick(string label)
        {
            var response = await factory.Client().PostAsJsonAsync("/api/public/chat/start",
                new { name = "Bea Button", email = "bea@example.test", question = label, quickReply = true });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var body = await ChatTestKit.Json(response);
            return (body.GetProperty("token").GetString()!, body.GetProperty("chat"));
        }

        // Pricing: the saved answer and its link, and the chat counts as a sales enquiry (still with the assistant).
        var (token, pricing) = await Pick("View pricing and plans");
        var answer = ChatTestKit.Messages(pricing).First(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
        Assert.Contains("$40 a month + GST", answer);
        Assert.EndsWith("https://kavanii.com.au/pricing", answer);
        Assert.True(pricing.GetProperty("withAssistant").GetBoolean());
        Assert.Contains(SalesChat.Tag, (await Ticket(pricing)).Tags);

        // Later in the same chat: "Book a personalised demo" goes to sales (nobody online here, so they're told).
        var sent = await ChatTestKit.Visitor(factory, token).PostAsJsonAsync("/api/public/chat/messages",
            new { text = "Book a personalised demo", quickReply = true });
        var afterDemo = (await ChatTestKit.Json(sent)).GetProperty("chat");
        Assert.False(afterDemo.GetProperty("withAssistant").GetBoolean());
        Assert.Contains(ChatTestKit.Messages(afterDemo), m => m.GetProperty("text").GetString()!.Contains("sales team isn't online"));

        // Talk to our team with nobody online: the assistant takes their details for a call back.
        var (_, team) = await Pick("Talk to our team");
        Assert.Contains(ChatTestKit.Messages(team), m => m.GetProperty("text").GetString() == SupportPublicChatEndpoints.TeamOffline);
        Assert.False(team.GetProperty("withAssistant").GetBoolean());
        Assert.Contains(SalesChat.Tag, (await Ticket(team)).Tags);

        // With someone online, the team button hands the chat to a person instead.
        await ChatTestKit.AvailableAgent(factory);
        var (_, online) = await Pick("Talk to our team");
        Assert.DoesNotContain(ChatTestKit.Messages(online), m => m.GetProperty("text").GetString() == SupportPublicChatEndpoints.TeamOffline);
        Assert.False(online.GetProperty("withAssistant").GetBoolean());

        // The same words typed (not a button) get the usual assistant, not the saved answer.
        var (_, typed) = await ChatTestKit.StartWebChat(factory, "Explore Kavanii features");
        Assert.DoesNotContain(ChatTestKit.Messages(typed), m => m.GetProperty("text").GetString()!.Contains("https://kavanii.com.au/features"));
    }

    [Fact]
    public void The_old_standard_title_and_greeting_show_the_new_ones()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WebsiteChat.TitleKey] = "Chat with Kavanii",
            [WebsiteChat.GreetingKey] = "Ask us anything about Kavanii. Our assistant answers first, and a person from Kavanii support can take over.",
        }).Build();
        Assert.Equal(WebsiteChat.DefaultTitle, WebsiteChat.Title(config));
        Assert.Equal(WebsiteChat.DefaultGreeting, WebsiteChat.Greeting(config));
        Assert.Equal("Our own title", WebsiteChat.Title(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [WebsiteChat.TitleKey] = "Our own title" }).Build()));
        // Old plain-line buttons still work, as ordinary questions.
        Assert.All(WebsiteChatQuickReplies.From("One\nTwo"), q => Assert.Equal(QuickReplyKinds.Ask, q.Kind));
    }

    private Task<SupportTicket> Ticket(JsonElement chat)
    {
        var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
        return factory.WithDb(async db =>
        {
            var session = await db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == chatId);
            return await db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == session.TicketId);
        });
    }

    // ---------- Staff page and public config ----------

    [Fact]
    public async Task Admin_saves_the_settings_and_the_widget_reads_them()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var bad = await admin.PutAsJsonAsync("/api/support/website-chat", new { colour = "teal", bookingUrl = "http://x.test" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("colour", await bad.Content.ReadAsStringAsync());

        var saved = await admin.PutAsJsonAsync("/api/support/website-chat", new
        {
            enabled = true, title = "Talk to Kavanii", colour = "#123456", greeting = "Hello there", position = "left",
            origins = new[] { "https://kavanii.test/" }, bookingUrl = "https://calendly.com/kavanii/intro",
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var dto = await ChatTestKit.Json(saved);
        Assert.Equal("https://calendly.com/kavanii/intro", dto.GetProperty("bookingUrl").GetString());
        Assert.Equal("https://kavanii.test", dto.GetProperty("origins")[0].GetString());
        Assert.True(dto.GetProperty("canEdit").GetBoolean());

        var config = await ChatTestKit.Json(await factory.Client().GetAsync("/api/public/chat/config"));
        Assert.Equal("Talk to Kavanii", config.GetProperty("title").GetString());
        Assert.Equal("#123456", config.GetProperty("colour").GetString());
        Assert.Equal("left", config.GetProperty("position").GetString());
        Assert.False(config.TryGetProperty("bookingUrl", out _));
        // Nothing saved: the standard welcome and its buttons.
        Assert.StartsWith("\U0001F44B Hi! Welcome to Kavanii.", config.GetProperty("welcome").GetString());
        Assert.Equal(WebsiteChatQuickReplies.Defaults.Select(q => q.Label),
            config.GetProperty("quickReplies").EnumerateArray().Select(q => q.GetString()));

        // The welcome and buttons: too many, or an answer with no reply, is refused; an empty list means none.
        var tooMany = await admin.PutAsJsonAsync("/api/support/website-chat",
            new { quickReplies = Enumerable.Range(1, 9).Select(n => new { label = $"Question {n}", kind = "ask" }).ToArray() });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        var noReply = await admin.PutAsJsonAsync("/api/support/website-chat",
            new { quickReplies = new[] { new { label = "Prices", kind = "answer" } } });
        Assert.Equal(HttpStatusCode.BadRequest, noReply.StatusCode);
        const string welcome = "Hello!\r\nWhat brings you here?";
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/support/website-chat", new
        {
            welcome,
            quickReplies = new object[]
            {
                new { label = " See pricing ", kind = "answer", reply = "From $40 a month.", link = "https://kavanii.test/pricing", sales = true },
                new { label = "", kind = "ask" },
                new { label = "Book a demo", kind = "demo" },
            },
        })).StatusCode);
        var custom = await ChatTestKit.Json(await factory.Client().GetAsync("/api/public/chat/config"));
        Assert.Equal("Hello!\nWhat brings you here?", custom.GetProperty("welcome").GetString());
        Assert.Equal(["See pricing", "Book a demo"], custom.GetProperty("quickReplies").EnumerateArray().Select(q => q.GetString()));
        var staffView = await ChatTestKit.Json(await admin.GetAsync("/api/support/website-chat"));
        var pricing = staffView.GetProperty("quickReplies")[0];
        Assert.Equal("answer", pricing.GetProperty("kind").GetString());
        Assert.Equal("https://kavanii.test/pricing", pricing.GetProperty("link").GetString());
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsJsonAsync("/api/support/website-chat", new { quickReplies = Array.Empty<object>() })).StatusCode);
        var none = await ChatTestKit.Json(await factory.Client().GetAsync("/api/public/chat/config"));
        Assert.Equal(0, none.GetProperty("quickReplies").GetArrayLength());

        // Support can look but not change.
        var support = await factory.SignedInClient(StaffRole.Support);
        var seen = await ChatTestKit.Json(await support.GetAsync("/api/support/website-chat"));
        Assert.False(seen.GetProperty("canEdit").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PutAsJsonAsync("/api/support/website-chat", new { enabled = false })).StatusCode);

        // Switched off: the widget hides and new chats are refused.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/support/website-chat", new { enabled = false })).StatusCode);
        var off = await ChatTestKit.Json(await factory.Client().GetAsync("/api/public/chat/config"));
        Assert.False(off.GetProperty("enabled").GetBoolean());
        var refused = await factory.Client().PostAsJsonAsync("/api/public/chat/start",
            new { name = "Vera", email = "vera@example.test", question = "Hello?" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/support/website-chat", new { enabled = true })).StatusCode);
    }

    // ---------- Publishing ----------

    private sealed class FakeGitHub(string layout) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var url = request.RequestUri!.AbsoluteUri;
            lock (Requests) Requests.Add((request.Method, url, body));
            if (request.Method == HttpMethod.Get && url.Contains("/contents/src/layouts/Base.astro", StringComparison.Ordinal))
                return Ok(new { sha = "layout-sha", content = Convert.ToBase64String(Encoding.UTF8.GetBytes(layout)) });
            if (request.Method == HttpMethod.Get) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") };
            return Ok(new { commit = new { html_url = "https://github.com/kavanii/site/commit/abc" } });
        }

        private static HttpResponseMessage Ok(object value) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
    }

    private sealed class KeepAlive(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public async Task Publishing_writes_the_loader_and_the_layout_and_allows_the_site()
    {
        var github = new FakeGitHub("<html>\n<body>\n  <slot />\n</body>\n</html>\n");
        var app = factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Website:GitHub:Token"] = "gh-token", ["Website:GitHub:Repository"] = "kavanii/site",
                ["Website:SiteUrl"] = "https://site.kavanii.test",
                [WebsiteChat.PublicUrlKey] = "https://bo.kavanii.test",
                [WebsiteChat.LayoutPathKey] = "src/layouts/Base.astro",
            }));
            b.ConfigureTestServices(s =>
                s.AddHttpClient(WebsitePublisher.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new KeepAlive(github)));
        });
        var admin = await SignIn(app);

        var response = await admin.PostAsync("/api/support/website-chat/publish", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await ChatTestKit.Json(response);
        Assert.True(result.GetProperty("layoutChanged").GetBoolean());
        Assert.Equal("/kavanii-chat.js", result.GetProperty("scriptUrl").GetString());

        var puts = github.Requests.Where(r => r.Method == HttpMethod.Put).ToList();
        var loader = puts.Single(p => p.Url.Contains("/contents/public/kavanii-chat.js", StringComparison.Ordinal));
        Assert.Contains("https://bo.kavanii.test/widget/chat-widget.js", Decode(loader.Body));
        var layout = puts.Single(p => p.Url.Contains("/contents/src/layouts/Base.astro", StringComparison.Ordinal));
        Assert.Contains("<script src=\"/kavanii-chat.js\" defer></script>\n</body>", Decode(layout.Body));

        var dto = await ChatTestKit.Json(await admin.GetAsync("/api/support/website-chat"));
        Assert.Contains(dto.GetProperty("origins").EnumerateArray(), o => o.GetString() == "https://site.kavanii.test");
    }

    private static string Decode(string putBody) =>
        Encoding.UTF8.GetString(Convert.FromBase64String(JsonDocument.Parse(putBody).RootElement.GetProperty("content").GetString()!));

    private async Task<HttpClient> SignIn(WebApplicationFactory<Program> app)
    {
        var staff = await factory.SeedStaff(StaffRole.Admin);
        var client = app.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        var mfa = await client.PostAsJsonAsync("/api/auth/mfa", new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) });
        mfa.EnsureSuccessStatusCode();
        return client;
    }
}
