using System.Net.Http.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The website assistant against the acceptance tests in the Kavanii AI Chatbot conversation library (section 25):
/// greetings and short replies never hand over, product questions get the approved answers, and a person is brought in
/// only when asked for, for a sales action, or after two misses in a row.
/// </summary>
public sealed class WebsiteChatConversationTests : IClassFixture<BackOfficeFactory>
{
    private readonly BackOfficeFactory factory;

    public WebsiteChatConversationTests(BackOfficeFactory factory)
    {
        this.factory = factory;
        ChatTestKit.HighLimits(factory);
    }

    private static ChatTurn Asked(string text) => new(ChatTurn.Assistant, text);

    private Task<ChatAgentDecision> Ask(string text, params ChatTurn[] history) => factory.WithDb(db =>
        new KnowledgeChatAgent(db).RespondAsync(new ChatAgentRequest(text, 0, true, history), default));

    [Theory]
    [InlineData("Hi")]
    [InlineData("Hello")]
    [InlineData("hey!")]
    [InlineData("Good morning")]
    [InlineData("G'day")]
    [InlineData("HI")]
    public async Task Greetings_are_answered_and_never_hand_over(string greeting)
    {
        var d = await Ask(greeting);
        Assert.False(d.HandOver);
        Assert.Contains("Welcome to Kavanii", d.Text);
        if (greeting.StartsWith("Good")) Assert.StartsWith("Good morning!", d.Text);
    }

    [Theory]
    [InlineData("What is Kavanii?", "cloud-based practice management software")]
    [InlineData("Hi, how much does it cost?", "$40 a month")]
    [InlineData("Do you have a free trial?", "14 days")]
    [InlineData("Can I use Medicare during the trial?", "isn't available during the trial")]
    [InlineData("Does Kavanii support Medicare?", "bulk-bill claims")]
    [InlineData("Do you support HICAPS or Tyro?", "coming soon")]
    [InlineData("Does it work with Xero?", "Xero and QuickBooks")]
    [InlineData("Where is my data stored?", "AWS in Sydney")]
    [InlineData("What AI features are available?", "AI Clinical Scribe")]
    [InlineData("Can AI write notes straight into the record?", "review")]
    [InlineData("Is there an AI receptionist?", "Receptionist Voice Agent")]
    [InlineData("Can you migrate our data from another system?", "Migration support is included")]
    [InlineData("How much are SMS?", "$0.19")]
    [InlineData("How do I contact support?", "+61 2 9158 6559")]
    [InlineData("I forgot my password", "Forgot password")]
    [InlineData("Are add-ons available?", "aren't available")]
    [InlineData("Is Kavanii better than Cliniko?", "kavanii.com.au/compare")]
    [InlineData("I run a physiotherapy clinic", "physiotherapy included")]
    public async Task Product_questions_get_the_approved_answer(string question, string expected)
    {
        var d = await Ask(question);
        Assert.False(d.HandOver);
        Assert.Contains(expected, d.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Prices_and_the_trial_make_a_sales_enquiry_without_a_hand_over()
    {
        var price = await Ask("What's the pricing for 3 practitioners?");
        Assert.True(price.Lead);
        Assert.False(price.HandOver);
        Assert.DoesNotContain("30 day", (await Ask("Do you have a free trial?")).Text);
    }

    [Fact]
    public async Task Short_replies_are_read_against_the_last_question()
    {
        // "PMS" on its own: asked what they mean.
        Assert.Contains("practice management system", (await Ask("PMS")).Text);

        // Yes to the usage prices offer: the usage prices.
        var usage = await Ask("Yes", Asked(WebsiteChatKnowledge.Pricing));
        Assert.False(usage.HandOver);
        Assert.Contains("Kavanii IQ", usage.Text);

        // Yes to setting up a trial: sales.
        var trial = await Ask("yes please", Asked(WebsiteChatKnowledge.Trial));
        Assert.True(trial.Sales);

        // Yes after "using a practice management system?": which one.
        var pms = await Ask("Yes", Asked("Are you using a practice management system at the moment?"));
        Assert.Contains("Which system", pms.Text);

        // No to that: a first system is fine.
        var none = await Ask("no", Asked("Are you using a practice management system at the moment?"));
        Assert.Contains("first system", none.Text);

        // "Okay" after the greeting (which offers a demo but doesn't ask about one): no hand-over.
        var ok = await Ask("Okay", Asked(WebsiteChatRules.Greeting));
        Assert.False(ok.HandOver);
        Assert.False(ok.Sales);
    }

    [Theory]
    [InlineData("Can I talk to a person?", false)]
    [InlineData("Please connect me to a person", false)]
    [InlineData("I want to book a demo", true)]
    [InlineData("Can you set up a free trial for us?", true)]
    [InlineData("I'd like a quote", true)]
    public async Task A_person_or_sales_comes_in_only_when_asked(string text, bool sales)
    {
        var d = await Ask(text);
        Assert.True(d.HandOver);
        Assert.Equal(sales, d.Sales);
    }

    [Fact]
    public async Task Patient_details_passwords_and_breaches_are_handled_safely()
    {
        var patient = await Ask("Her date of birth is 1/2/1950, can you check her record?");
        Assert.False(patient.HandOver);
        Assert.Contains("don't share patient", patient.Text);
        var masked = await Ask($"Her number is {PatientDataMask.Replacement}");
        Assert.Contains("don't share patient", masked.Text);

        var breach = await Ask("I think our data has been exposed");
        Assert.True(breach.HandOver);
        Assert.Equal(WebsiteChatRules.SecurityReason, breach.Reason);

        var refund = await Ask("Can I get a refund?");
        Assert.True(refund.HandOver);
        Assert.False(refund.Sales);
    }

    [Fact]
    public async Task Two_misses_in_a_row_bring_in_a_person_and_each_is_noted()
    {
        var first = await Ask("qwerty flibbertigibbet?");
        Assert.False(first.HandOver);
        Assert.True(first.Unanswered);
        Assert.Equal(WebsiteChatRules.Clarify, first.Text);

        var second = await Ask("zxcv snorkelwhump?", Asked("I'm Kavanii's assistant (automated). " + WebsiteChatRules.Clarify));
        Assert.True(second.HandOver);
        Assert.True(second.Unanswered);
        Assert.Equal(WebsiteChatRules.Unanswered, second.Reason);
    }

    [Fact]
    public void The_last_question_is_what_a_yes_answers()
    {
        Assert.Equal("Would you like the SMS and AI usage prices too?", WebsiteChatRules.LastQuestion(WebsiteChatKnowledge.Pricing));
        Assert.Equal("", WebsiteChatRules.LastQuestion("No question here."));
        Assert.Equal("", WebsiteChatRules.LastQuestion(null));
    }

    [Fact]
    public void Ai_answers_may_link_only_to_kavanii_pages_and_the_booking_page()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [WebsiteChat.BookingUrlKey] = "https://calendly.com/kavanii/demo",
        }).Build();
        Assert.True(ClaudeChatAgent.LinksAllowed("See https://kavanii.com.au/pricing.", [], config));
        Assert.True(ClaudeChatAgent.LinksAllowed("Sign in at https://pms.kavanii.com.au", [], config));
        Assert.True(ClaudeChatAgent.LinksAllowed("Book: https://calendly.com/kavanii/demo", [], config));
        Assert.True(ClaudeChatAgent.LinksAllowed("No links at all.", [], config));
        Assert.False(ClaudeChatAgent.LinksAllowed("Try https://calendly.com/someone-else", [], config));
        Assert.False(ClaudeChatAgent.LinksAllowed("See https://example.com/kavanii", [], config));
        Assert.False(ClaudeChatAgent.LinksAllowed("See http://kavanii.com.au/pricing", [], config));
    }

    [Fact]
    public async Task A_website_chat_that_starts_with_hi_stays_with_the_assistant()
    {
        var (token, chat) = await ChatTestKit.StartWebChat(factory, "Hi");
        Assert.True(chat.GetProperty("withAssistant").GetBoolean());
        var hello = ChatTestKit.Messages(chat).Single(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
        Assert.Contains("I'm Kavanii's assistant (automated)", hello);

        // The next answer doesn't repeat the introduction, and a price question tags the ticket as sales.
        var visitor = ChatTestKit.Visitor(factory, token);
        var sent = await ChatTestKit.Json(await visitor.PostAsJsonAsync("/api/public/chat/messages", new { text = "How much is it?" }));
        var after = sent.GetProperty("chat");
        Assert.True(after.GetProperty("withAssistant").GetBoolean());
        var answer = ChatTestKit.Messages(after).First(ChatTestKit.FromAssistant).GetProperty("text").GetString()!;
        Assert.StartsWith("Kavanii is priced", answer);
        // The answer ends with a question, so no qualifying question follows it.
        Assert.Single(ChatTestKit.Messages(after), ChatTestKit.FromAssistant);

        var chatId = Guid.Parse(chat.GetProperty("chatId").GetString()!);
        var tags = await factory.WithDb(async db =>
        {
            var c = await db.SupportChats.AsNoTracking().SingleAsync(x => x.Id == chatId);
            return (await db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == c.TicketId)).Tags;
        });
        Assert.Contains(SalesChat.Tag, tags);
    }
}
