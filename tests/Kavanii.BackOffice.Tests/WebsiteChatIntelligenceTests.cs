using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Support;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kavanii.BackOffice.Tests;

/// <summary>The rules behind website chat intelligence: practice types, chat facts, clinical text, scores and bands.</summary>
public sealed class ChatIntelligenceRuleTests
{
    [Fact]
    public void A_message_about_the_practice_is_read_for_sales_facts()
    {
        var f = ChatSignals.Read(
            "We're a physio clinic with 4 physios across two clinics, currently on Cliniko. We need online booking and " +
            "SMS reminders asap and want to move our data. How much is it? Call me on 02 9876 5432.");
        Assert.Equal("physiotherapy", f.Type?.Key);
        Assert.Equal(4, f.Practitioners);
        Assert.Equal(2, f.Locations);
        Assert.Equal("Cliniko", f.Software);
        Assert.Contains("online-booking", f.Features);
        Assert.Contains("reminders", f.Features);
        Assert.Equal("now", f.Timeframe);
        Assert.Equal("02 9876 5432", f.Phone);
        Assert.True(f.Pricing);
        Assert.True(f.Migration);
        Assert.Equal(1, ChatSignals.Read("It's just me, a solo practice").Practitioners);
        Assert.Equal("Paper or spreadsheets", ChatSignals.Read("we still use a paper diary").Software);
    }

    [Theory]
    [InlineData("I'm an exercise physiologist", "exercise-physiology")]
    [InlineData("We run a GP clinic in Parramatta", "gp")]
    [InlineData("I'm a cardiologist with private rooms", "specialist")]
    [InlineData("Our podiatry practice", "podiatry")]
    [InlineData("We're a speech pathology team", "speech-pathology")]
    [InlineData("Just looking at software", null)]
    public void Practice_types_are_recognised(string text, string? key) => Assert.Equal(key, PracticeTypes.Detect(text)?.Key);

    [Fact]
    public void Clinical_details_are_removed_before_marketing_use()
    {
        Assert.True(ClinicalText.Looks("My patient John has depression and anxiety."));
        Assert.True(ClinicalText.Looks("Her date of birth is 12/03/1985"));
        Assert.False(ClinicalText.Looks("We have 3 physios and use Nookal."));
        Assert.False(ClinicalText.Looks("Do you have treatment note templates?"));
        var text = ClinicalText.ForMarketing("We have 3 physios. My patient has depression after surgery. What does it cost?", out var removed);
        Assert.Equal(1, removed);
        Assert.DoesNotContain("depression", text);
        Assert.Contains("3 physios", text);
        Assert.Contains(ClinicalText.Removed, text);
    }

    [Fact]
    public void Default_weights_score_exactly_as_before()
    {
        var lead = new Lead
        {
            PracticeName = "Harbour Physio", Specialty = "physiotherapy", SizeEstimate = LeadSizes.Small,
            Website = "https://harbour.example", ReviewCount = 60, Rating = 4.7, IntentDemoRequests = 1,
            IntentReplies = 3, IntentEmailClicks = 5, CurrentSoftware = "Cliniko", Status = LeadStatuses.Contacted,
        };
        // 25 + 15 + 10 (reviews) + 5 (rating) + 10 (website) + 8 (contacted) + 5 (software) + 20 + 20 + 9, capped at 100.
        var score = LeadQualification.Score(lead, []);
        Assert.Equal(100, score.Score);
        Assert.Equal(score.Reasons.Sum(r => r.Points), 127);
        Assert.Equal(score.Reasons, LeadQualification.Score(lead, [], ScoreWeights.Default).Reasons);

        var plain = new Lead { PracticeName = "Small", Specialty = "dental", SizeEstimate = LeadSizes.Solo };
        Assert.Equal(15 + 8, LeadQualification.Score(plain, []).Score);

        var custom = ScoreWeights.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ScoreWeights.Prefix + ScoreWeights.SupportedSpecialty] = "30",
            [ScoreWeights.Prefix + ScoreWeights.SizeSolo] = "99", // out of range: the default is kept
        }).Build());
        Assert.Equal(30 + 8, LeadQualification.Score(plain, [], custom).Score);
    }

    [Fact]
    public void Chat_signals_add_their_own_points()
    {
        var lead = new Lead { PracticeName = "New", ChatPricingQuestion = true, ChatMigration = true, IntentChats = 1, IntentTrials = 1 };
        var score = LeadQualification.Score(lead, []);
        Assert.Equal(15 + 15 + 5 + 40, score.Score);
        Assert.Contains(score.Reasons, r => r.Label == "Asked about pricing");
    }

    [Theory]
    [InlineData(70, "hot")]
    [InlineData(69, "warm")]
    [InlineData(40, "warm")]
    [InlineData(39, "cold")]
    public void Bands_follow_the_thresholds(int score, string band) => Assert.Equal(band, LeadBands.For(score, 70, 40));

    [Fact]
    public void The_size_of_a_practice_maps_to_the_lead_sizes()
    {
        Assert.Equal(LeadSizes.Solo, ChatLeadLink.SizeFor(1));
        Assert.Equal(LeadSizes.Small, ChatLeadLink.SizeFor(5));
        Assert.Equal(LeadSizes.Medium, ChatLeadLink.SizeFor(6));
        Assert.Equal(LeadSizes.Large, ChatLeadLink.SizeFor(16));
        Assert.True(ChatSignals.BusinessEmail("amy@harbourphysio.com.au"));
        Assert.False(ChatSignals.BusinessEmail("amy@gmail.com"));
    }
}

/// <summary>Visits, the chat's sales side, leads, insights, alerts, scoring, retention and "forget this person".</summary>
public sealed class WebsiteChatIntelligenceTests : IClassFixture<BackOfficeFactory>
{
    private const string Site = "https://kavanii.test";
    private readonly BackOfficeFactory factory;

    public WebsiteChatIntelligenceTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        factory.Settings[WebsiteChat.OriginsKey] = Site;
        factory.Settings["RateLimiting:PublicVisitPermitsPerMinute"] = "10000";
        ChatTestKit.HighLimits(factory);
    }

    private static string Key() => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant()[..24];

    private async Task<HttpResponseMessage> PostVisit(object body, string origin = Site, string path = "events",
        Action<HttpRequestMessage>? change = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/public/visits/{path}")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "text/plain"),
        };
        request.Headers.Add("Origin", origin);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36");
        change?.Invoke(request);
        return await factory.Client(withHeader: false).SendAsync(request);
    }

    private static object PageView(string url, string? referrer = null) =>
        new { kind = WebEventKinds.PageView, url, referrer, title = "Kavanii" };

    private async Task<(string Token, JsonElement Chat)> StartChat(string question, string email, string? visit = null,
        bool marketingEmail = false, string name = "Amy Allied")
    {
        var response = await factory.Client().PostAsJsonAsync("/api/public/chat/start",
            new { name, email, question, visit, marketingEmail });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await ChatTestKit.Json(response);
        return (body.GetProperty("token").GetString()!, body.GetProperty("chat"));
    }

    private static Guid ChatId(JsonElement chat) => Guid.Parse(chat.GetProperty("chatId").GetString()!);

    [Fact]
    public async Task Visits_are_counted_from_the_website_only_and_never_from_bots()
    {
        var session = Key();
        var ok = await PostVisit(new
        {
            session, timeZone = "Australia/Sydney",
            events = new object[]
            {
                PageView($"{Site}/pricing?utm_source=google&utm_medium=cpc&utm_campaign=spring&email=amy@x.test", "https://www.google.com/"),
                new { kind = WebEventKinds.Engaged, value = 15 },
            },
        });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var saved = await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == session));
        Assert.Equal("/pricing", saved.LandingPath);
        Assert.Equal("spring", saved.UtmCampaign);
        Assert.Equal(AttributionChannels.Paid, saved.Channel);
        Assert.Equal(1, saved.PricingViews);
        Assert.Equal(15, saved.EngagedSeconds);
        Assert.Equal("desktop", saved.Device);
        var events = await factory.WithDb(db => db.Set<WebEvent>().AsNoTracking().Where(e => e.SessionId == saved.Id).ToListAsync());
        Assert.DoesNotContain(events, e => (e.Path ?? "").Contains('@'));

        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostVisit(new { session = Key(), events = new[] { PageView("https://evil.test/") } }, "https://evil.test")).StatusCode);

        var botKey = Key();
        Assert.Equal(HttpStatusCode.NoContent, (await PostVisit(new { session = botKey, events = new[] { PageView($"{Site}/") } },
            change: r => { r.Headers.UserAgent.Clear(); r.Headers.UserAgent.ParseAdd("Googlebot/2.1"); })).StatusCode);
        Assert.False(await factory.WithDb(db => db.Set<WebSession>().AnyAsync(s => s.Key == botKey)));
    }

    [Fact]
    public async Task Remember_me_is_opt_in_and_global_privacy_control_wins()
    {
        var visitor = Key();
        var first = Key();
        // The browser only holds a visitor key after the visitor ticks "remember me".
        Assert.Equal(HttpStatusCode.NoContent, (await PostVisit(new { session = first, visitor, remember = true }, path: "consent")).StatusCode);
        Assert.True(await factory.WithDb(db => db.Set<WebVisitor>().AnyAsync(v => v.Key == visitor)));

        var second = Key();
        await PostVisit(new { session = second, visitor, events = new[] { PageView($"{Site}/features") } });
        var back = await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == second));
        Assert.True(back.Returning);
        Assert.NotNull(back.VisitorId);

        var gpc = Key();
        await PostVisit(new { session = gpc, visitor, events = new[] { PageView($"{Site}/") } }, change: r => r.Headers.Add("Sec-GPC", "1"));
        Assert.Null((await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == gpc))).VisitorId);

        // Withdrawing forgets the visitor; the visits stay as anonymous ones.
        await PostVisit(new { session = Key(), visitor, remember = false }, path: "consent");
        Assert.False(await factory.WithDb(db => db.Set<WebVisitor>().AnyAsync(v => v.Key == visitor)));
        Assert.Null((await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == second))).VisitorId);
    }

    [Fact]
    public async Task A_sales_chat_becomes_a_chat_lead_with_the_visit_that_brought_it()
    {
        var visit = Key();
        await PostVisit(new { session = visit, events = new[] { PageView($"{Site}/pricing?utm_source=newsletter&utm_medium=email") } });
        var email = $"amy-{Key()}@harbourphysio.example";
        var (_, chat) = await StartChat(
            "Hi, we're a physiotherapy clinic with 4 physios on Cliniko. How much is Kavanii, and can you move our data?",
            email, visit, marketingEmail: true);

        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.ContactEmail == email));
        Assert.Equal(LeadSources.Chat, lead.Source);
        Assert.Equal("physiotherapy", lead.Specialty);
        Assert.Equal("physiotherapy", lead.PracticeType);
        Assert.Equal("Cliniko", lead.CurrentSoftware);
        Assert.Equal(LeadSizes.Small, lead.SizeEstimate);
        Assert.Equal(4, lead.PractitionerCount);
        Assert.True(lead.ChatPricingQuestion);
        Assert.True(lead.ChatMigration);
        Assert.True(lead.ChatContactDetails); // a practice's own email domain
        Assert.True(lead.WebPricingVisit);
        Assert.True(lead.EmailConsent);
        Assert.Equal("website chat", lead.EmailConsentSource);
        Assert.Equal(AttributionChannels.Email, lead.Channel);
        Assert.Equal(1, lead.IntentChats);
        Assert.NotNull(lead.Band);
        Assert.Contains("Asked about pricing", lead.ScoreReasons);

        var session = await factory.WithDb(db => db.Set<WebSession>().AsNoTracking().SingleAsync(s => s.Key == visit));
        Assert.Equal(ChatId(chat), session.ChatId);
        Assert.Equal(lead.Id, session.LeadId);
        var history = await factory.WithDb(db => db.Set<LeadEvent>().AsNoTracking().Where(e => e.LeadId == lead.Id).ToListAsync());
        Assert.Contains(history, e => e.Kind == LeadEventKinds.Chat && e.Detail!.Contains("uses Cliniko"));

        // Staff see the journey and what was learned on the chat.
        var (agent, _) = await ChatTestKit.AvailableAgent(factory);
        var journey = await ChatTestKit.Json(await agent.GetAsync($"/api/support/chats/{ChatId(chat)}/journey"));
        Assert.Equal("/pricing", journey.GetProperty("journey").GetProperty("landingPath").GetString());
        Assert.Equal("Physiotherapy", journey.GetProperty("profile").GetProperty("practiceTypeLabel").GetString());
    }

    [Fact]
    public async Task A_customer_chat_or_a_plain_support_question_never_makes_a_lead()
    {
        var email = $"owner-{Key()}@customer.example";
        var account = await factory.SeedAccount();
        await factory.WithDb(async db =>
        {
            db.Set<CustomerContact>().Add(new CustomerContact { AccountId = account.Id, Name = "Owner", Email = email, IsPrimary = true });
            return await db.SaveChangesAsync();
        });
        var (_, chat) = await StartChat("What's the pricing for adding 2 more practitioners?", email);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == email)));
        var profile = await factory.WithDb(db => db.Set<ChatProfile>().AsNoTracking().SingleAsync(p => p.ChatId == ChatId(chat)));
        Assert.True(profile.Customer);

        var other = $"someone-{Key()}@example.test";
        await StartChat("How do I print labels?", other);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == other)));
    }

    [Fact]
    public async Task A_message_about_a_patient_is_never_used_to_qualify()
    {
        var email = $"pat-{Key()}@clinic.example";
        var (_, chat) = await StartChat("My patient has depression and a fracture, how much is Kavanii for that?", email);
        var profile = await factory.WithDb(db => db.Set<ChatProfile>().AsNoTracking().SingleAsync(p => p.ChatId == ChatId(chat)));
        Assert.Equal(1, profile.ClinicalMessages);
        Assert.False(profile.PricingAsked);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == email)));
    }

    [Fact]
    public async Task A_gp_is_told_kindly_it_is_coming_soon_and_recorded_as_interest()
    {
        var email = $"gp-{Key()}@medical.example";
        var (_, chat) = await StartChat("We're a GP clinic with 6 doctors. Does Kavanii work for us?", email);
        var said = ChatTestKit.Messages(chat).Where(ChatTestKit.FromAssistant).Select(m => m.GetProperty("text").GetString()).ToList();
        Assert.Contains(said, t => t!.Contains("on our roadmap") && t.Contains("general practices"));
        var ticket = await factory.WithDb(async db =>
        {
            var c = await db.SupportChats.AsNoTracking().SingleAsync(x => x.Id == ChatId(chat));
            return await db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == c.TicketId);
        });
        Assert.Contains("eoi-gp", ticket.Tags);
        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.ContactEmail == email));
        Assert.Equal("general practice", lead.Specialty);
        Assert.Contains("coming soon", lead.Notes);
    }

    [Fact]
    public async Task Stay_in_touch_needs_a_mobile_for_sms_and_lands_on_the_lead()
    {
        var email = $"sms-{Key()}@podiatry.example";
        var (token, chat) = await StartChat("Can I book a demo for our podiatry clinic?", email);
        Assert.True(chat.GetProperty("offerConsent").GetBoolean());
        var visitor = ChatTestKit.Visitor(factory, token);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await visitor.PostAsJsonAsync("/api/public/chat/consent", new { email = true, sms = true, mobile = "02 9876 5432" })).StatusCode);
        var ok = await visitor.PostAsJsonAsync("/api/public/chat/consent", new { email = true, sms = true, mobile = "0412 345 678" });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.False((await ChatTestKit.Json(ok)).GetProperty("offerConsent").GetBoolean());
        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.ContactEmail == email));
        Assert.True(lead.EmailConsent);
        Assert.True(lead.SmsConsent);
        Assert.Equal(1, lead.IntentDemoRequests);
    }

    [Fact]
    public async Task The_end_of_chat_summary_works_without_ai_and_leaves_clinical_text_out()
    {
        var email = $"sum-{Key()}@osteo.example";
        var (token, chat) = await StartChat("We're an osteopathy practice, 3 osteos, using Nookal. What's the price?", email);
        await ChatTestKit.Visitor(factory, token).PostAsJsonAsync("/api/public/chat/messages",
            new { text = "Also my patient has depression, can I write that in notes?" });
        var (ai, lead) = await WithJob(job => job.AnalyseAsync(ChatId(chat), DateTime.UtcNow, default));
        Assert.False(ai);
        var profile = await factory.WithDb(db => db.Set<ChatProfile>().AsNoTracking().SingleAsync(p => p.ChatId == ChatId(chat)));
        Assert.Equal(ChatOutcomes.Lead, profile.Outcome);
        Assert.NotNull(profile.AnalysedUtc);
        Assert.Contains("uses Nookal", profile.Summary);
        Assert.DoesNotContain("depression", profile.Summary);
        Assert.Equal("Nobody from sales joined and no call was booked.", profile.MissedOpportunity);
        Assert.False(lead); // already linked while chatting
    }

    private async Task<T> WithJob<T>(Func<ChatInsightsJob, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<ChatInsightsJob>());
    }

    [Fact]
    public async Task With_ai_the_summary_goes_to_the_australian_service_without_clinical_text()
    {
        var fake = new FakeAi
        {
            Answer = """{"summary":"A three-person osteo practice comparing prices.","sentiment":"positive","objections":["price"],"missedOpportunity":null,"nextStep":"Send pricing."}""",
        };
        await using var app = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAiClient>();
            s.AddSingleton<IAiClient>(fake);
            s.RemoveAll<IAiFeatures>();
            s.AddSingleton<IAiFeatures>(new AllAiFeatures());
        }));
        var email = $"ai-{Key()}@osteo.example";
        var client = app.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        var start = await client.PostAsJsonAsync("/api/public/chat/start", new
        {
            name = "Ola", email, question = "We're an osteo practice with 3 osteos. My patient has depression. What's the price?",
        });
        var chatId = ChatId((await ChatTestKit.Json(start)).GetProperty("chat"));
        await using var scope = app.Services.CreateAsyncScope();
        var (usedAi, _) = await scope.ServiceProvider.GetRequiredService<ChatInsightsJob>().AnalyseAsync(chatId, DateTime.UtcNow, default);
        Assert.True(usedAi);
        var summary = fake.Requests.Single(r => r.Purpose == ChatIntelligencePurposes.Insights);
        Assert.True(summary.CustomerSensitive);
        Assert.DoesNotContain("depression", summary.Messages[0].Text);
        var profile = await scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>().Set<ChatProfile>().AsNoTracking()
            .SingleAsync(p => p.ChatId == chatId);
        Assert.True(profile.AiSummary);
        Assert.Equal("Send pricing.", profile.NextStep);
        Assert.Equal("price", profile.Objections);
    }

    private sealed class AllAiFeatures : IAiFeatures
    {
        public bool IsAvailable(string purpose, bool customerSensitive) => true;
    }

    [Fact]
    public async Task A_lead_turning_hot_gets_one_alert_a_task_and_an_email()
    {
        var owner = await factory.SeedStaff(StaffRole.Sales);
        var lead = await factory.WithDb(async db =>
        {
            var l = new Lead
            {
                PracticeName = $"Hot Physio {Key()}", Specialty = "physiotherapy", SizeEstimate = LeadSizes.Medium,
                Website = "https://hot.example", IntentDemoRequests = 1, ChatPricingQuestion = true, OwnerId = owner.Id,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            };
            db.Set<Lead>().Add(l);
            await LeadQualification.RescoreAsync(db, l, 50, DateTime.UtcNow, default);
            await db.SaveChangesAsync();
            await LeadQualification.RescoreAsync(db, l, 50, DateTime.UtcNow, default);
            await db.SaveChangesAsync();
            return l;
        });
        Assert.Equal(LeadBands.Hot, lead.Band);
        var alerts = await factory.WithDb(db => db.Set<LeadHotAlert>().AsNoTracking().Where(a => a.LeadId == lead.Id).ToListAsync());
        Assert.Single(alerts);
        Assert.True(await factory.WithDb(db => db.Set<Kavanii.BackOffice.Api.Trials.SalesTask>()
            .AnyAsync(t => t.AccountId == lead.Id && t.Kind == LeadBanding.HotTaskKind && t.AssigneeId == owner.Id)));

        var sender = factory.Emails;
        var (emailed, _) = await factory.WithDb(db => HotAlerts.RunAsync(db, factory.Services.GetRequiredService<IEmailSender>(),
            factory.Services.GetRequiredService<IConfiguration>(),
            DateTime.UtcNow, default));
        Assert.True(emailed >= 1);
        Assert.Contains(sender.Sent, e => e.To == owner.Email && e.Subject.Contains(lead.PracticeName));

        var candidates = await factory.WithDb(db => ChatIntelligenceCandidates.CandidatesAsync(db, DateTime.UtcNow, default));
        Assert.Contains(candidates, c => c.Source == ChatIntelligenceCandidates.HotLeadSource && c.Link!.Contains(lead.Id.ToString()));
    }

    [Fact]
    public async Task Scoring_can_be_seen_by_marketing_and_changed_only_with_oversight()
    {
        var marketing = await factory.SignedInClient(StaffRole.Marketing);
        var view = await ChatTestKit.Json(await marketing.GetAsync("/api/marketing/scoring"));
        Assert.Equal(70, view.GetProperty("hotAt").GetInt32());
        Assert.Contains(view.GetProperty("weights").EnumerateArray(), w => w.GetProperty("key").GetString() == ScoreWeights.DemoRequest &&
                                                                         w.GetProperty("value").GetInt32() == 20);

        var sales = await factory.SignedInClient(StaffRole.Sales);
        Assert.Equal(HttpStatusCode.Forbidden, (await sales.PutAsJsonAsync("/api/marketing/scoring", new { hotAt = 60 })).StatusCode);
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.GetAsync("/api/marketing/web-insights")).StatusCode);

        var admin = await factory.SignedInClient(StaffRole.Admin);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync("/api/marketing/scoring", new { weights = new Dictionary<string, int> { ["Nope"] = 3 } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/marketing/scoring", new { hotAt = 50, warmAt = 60 })).StatusCode);
        var saved = await admin.PutAsJsonAsync("/api/marketing/scoring",
            new { weights = new Dictionary<string, int> { [ScoreWeights.DemoRequest] = 30 }, hotAt = 75 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var after = await ChatTestKit.Json(saved);
        Assert.Equal(75, after.GetProperty("hotAt").GetInt32());
        // Put the defaults back for the other tests in this class.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync("/api/marketing/scoring",
            new { weights = new Dictionary<string, int> { [ScoreWeights.DemoRequest] = 20 }, hotAt = 70 })).StatusCode);

        var dashboard = await marketing.GetAsync("/api/marketing/web-insights?days=30");
        Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
        var body = await ChatTestKit.Json(dashboard);
        Assert.Contains(body.GetProperty("kpis").EnumerateArray(), k => k.GetProperty("key").GetString() == "chats");
        Assert.Equal(HttpStatusCode.OK, (await marketing.GetAsync("/api/marketing/web-insights/chats?missed=true")).StatusCode);
    }

    [Fact]
    public async Task Old_chats_without_a_lead_are_cleared_and_a_person_can_be_forgotten()
    {
        var oldEmail = $"old-{Key()}@example.test";
        var (_, old) = await StartChat("How do I print labels?", oldEmail);
        await factory.WithDb(db => db.Set<SupportChatSession>().Where(s => s.ChatId == ChatId(old))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.CreatedUtc, DateTime.UtcNow.AddMonths(-30))));
        var cleared = await factory.WithDb(db => ChatRetention.ClearUnlinkedAsync(db, DateTime.UtcNow.AddMonths(-24), DateTime.UtcNow, default));
        Assert.True(cleared >= 1);
        var session = await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == ChatId(old)));
        Assert.Null(session.VisitorEmail);
        var texts = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == session.TicketId && m.From == MessageFrom.Customer).Select(m => m.Text).ToListAsync());
        Assert.All(texts, t => Assert.Equal(ChatRetention.RemovedText, t));

        var visit = Key();
        await PostVisit(new { session = visit, events = new[] { PageView($"{Site}/features") } });
        var email = $"forget-{Key()}@physio.example";
        var (_, chat) = await StartChat("How much is Kavanii for a physio clinic?", email, visit);
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var forgot = await ChatTestKit.Json(await admin.PostAsJsonAsync("/api/marketing/web-insights/forget", new { email }));
        Assert.Equal(1, forgot.GetProperty("chats").GetInt32());
        Assert.Equal(1, forgot.GetProperty("leadIds").GetArrayLength());
        Assert.False(await factory.WithDb(db => db.Set<WebSession>().AnyAsync(s => s.Key == visit)));
        Assert.Null((await factory.WithDb(db => db.Set<SupportChatSession>().AsNoTracking().SingleAsync(s => s.ChatId == ChatId(chat)))).VisitorEmail);
    }
}
