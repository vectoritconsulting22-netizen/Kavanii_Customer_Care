using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The automatic first look at a new ticket: a simple question the knowledge base answers is answered by the AI
/// assistant (and waits for the customer); anything else goes to the least busy agent, and the customer is told who.
/// </summary>
public sealed class TicketAutoReviewTests
{
    private static AiHost Host(FakeAiProvider au) => new(s => s["Support:AutoReview:Enabled"] = "true", au);

    private const string Triage = """{"category":"other","severity":"s4","confidence":0.9,"reasons":["A how-to question."]}""";

    private static async Task<Guid> Staff(AiHost host, string name, int open = 0) => await host.WithDb(async db =>
    {
        var user = new StaffUser
        {
            Email = $"s-{Guid.NewGuid():N}@kavanii.test", Name = name, Role = StaffRole.Support, CreatedUtc = DateTime.UtcNow,
            PasswordHash = "x",
        };
        db.StaffUsers.Add(user);
        for (var i = 0; i < open; i++)
            db.SupportTickets.Add(new SupportTicket
            {
                Number = 50_000 + Random.Shared.Next(1, 40_000), Reference = "OLD-" + Guid.NewGuid().ToString("N")[..8],
                Subject = "Busy", Status = TicketStatuses.InProgress, AssigneeId = user.Id, Source = TicketSources.Email,
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
            });
        await db.SaveChangesAsync();
        return user.Id;
    });

    private static async Task<SupportTicket> Raise(AiHost host, string subject, string text, string? severity = null)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
        var ticket = new SupportTicket
        {
            Subject = subject, Source = TicketSources.Email, RequesterEmail = "jo@clinic.test", RequesterName = "Jo Citizen",
        };
        if (severity is not null) ticket.Severity = severity;
        return await desk.CreateAsync(ticket, new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = "Jo Citizen", Text = text, Channel = MessageChannels.Email,
        }, [], CancellationToken.None);
    }

    private static async Task<int> Run(AiHost host)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        return await TicketAutoReview.RunAsync(scope.ServiceProvider, CancellationToken.None);
    }

    private static Task<SupportTicket> Ticket(AiHost host, Guid id) =>
        host.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == id));

    private static Task<List<SupportMessage>> Messages(AiHost host, Guid id) =>
        host.WithDb(db => db.SupportMessages.AsNoTracking().Where(m => m.TicketId == id).OrderBy(m => m.Id).ToListAsync());

    private static Task<List<OutboundEmail>> Emails(AiHost host, Guid id) => host.WithDb(async db =>
        (await db.SupportOutbox.AsNoTracking().Where(o => o.TicketId == id && o.Kind == OutboxKinds.Email).OrderBy(o => o.Id)
            .Select(o => o.PayloadJson).ToListAsync())
        .Select(j => JsonSerializer.Deserialize<OutboundEmail>(j, SupportDesk.PayloadJson)!).ToList());

    [Fact]
    public async Task A_simple_question_is_answered_from_the_knowledge_base_and_a_reply_goes_to_a_person()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        var word = ChatTestKit.Word();
        var article = await ChatTestKit.SeedArticle(host.Root, $"Changing {word} reminder times",
            $"Open Settings, then {word} reminders, and choose the time.");
        var busy = await Staff(host, "Busy Bee", open: 2);
        var free = await Staff(host, "Priya Shah");

        au.Script.Enqueue(_ => au.Text(Triage)); // the AI sets the priority when the ticket arrives, once
        var ticket = await Raise(host, $"How do I change {word} reminder times?", $"Where do I set the {word} reminder time?");
        Assert.Equal(TicketAutoReviewStates.Pending, ticket.AutoReview);
        Assert.Null(ticket.AssigneeId);
        Assert.Equal(PrioritySources.Ai, ticket.PrioritySource);
        Assert.Equal("low", ticket.Priority);
        Assert.False(ticket.PriorityCheckNeeded);

        au.Script.Enqueue(_ => au.Text(JsonSerializer.Serialize(new
        {
            answerable = true, reason = "The reminders article covers it.", articleId = article.ToString(),
            answer = $"Go to Settings, then {word} reminders, and pick the time you want.",
        })));
        Assert.Equal(1, await Run(host));

        var t = await Ticket(host, ticket.Id);
        Assert.Equal(TicketStatuses.CustomerConfirmation, t.Status);
        Assert.Equal(TicketAutoReviewStates.Answered, t.AutoReview);
        Assert.Null(t.AssigneeId);
        Assert.Null(t.FirstResponseUtc); // an automatic answer isn't support's first response
        var answer = (await Messages(host, t.Id)).Single(m => m.Channel == MessageChannels.Ai);
        Assert.Equal(MessageVisibility.Public, answer.Visibility);
        Assert.Contains(KnowledgeChatAgent.Intro, answer.Text);
        Assert.StartsWith("Hi Jo,", answer.Text);
        Assert.Contains($"Changing {word} reminder times", answer.Text);
        var email = Assert.Single(await Emails(host, t.Id));
        Assert.Equal("jo@clinic.test", email.To);
        Assert.Contains($"{ChatAssistant.Name}\n{SupportEmailBody.Team}\n", email.Text);
        Assert.Contains("<html", email.Html);
        // Customer-sensitive: only ever the Australian-hosted provider, at the ticket-answer purpose.
        Assert.Contains(au.Requests, r => r.System.Contains("first look at a new support ticket"));

        // The customer says it didn't help: it reopens and goes to the least busy agent, without another AI try.
        var before = au.Requests.Count;
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
            var tracked = await desk.Db.SupportTickets.SingleAsync(x => x.Id == t.Id);
            await desk.AddCustomerMessageAsync(tracked, "That didn't work, the setting isn't there.", "Jo Citizen",
                MessageChannels.Email, [], null, null, CancellationToken.None);
        }
        t = await Ticket(host, t.Id);
        Assert.Equal(free, t.AssigneeId);
        Assert.Equal(TicketStatuses.Reopened, t.Status);
        Assert.Equal(TicketAutoReviewStates.Assigned, t.AutoReview);
        Assert.NotEqual(busy, t.AssigneeId);
        Assert.Contains((await Messages(host, t.Id)), m => m.Visibility == MessageVisibility.Public &&
                                                           m.Text.Contains("is now with Priya from our support team"));
        Assert.Equal(before, au.Requests.Count); // no second answer, and the priority isn't asked again
    }

    [Fact]
    public async Task Anything_the_knowledge_base_can_not_answer_goes_to_the_least_busy_agent_and_the_customer_is_told()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(host.Root, $"Exporting {word} reports", $"Open Reports, then {word}, then Export.");
        await Staff(host, "Busy Bee", open: 3);
        var free = await Staff(host, "Sam Lee", open: 1);

        au.Script.Enqueue(_ => au.Text(Triage));
        var ticket = await Raise(host, $"{word} export crashes", $"Every time I export {word} reports the page goes blank.");
        au.Script.Enqueue(_ => au.Text("""{"answerable":false,"reason":"It's a fault, not a how-to.","articleId":null,"answer":null}"""));
        await Run(host);

        var t = await Ticket(host, ticket.Id);
        Assert.Equal(free, t.AssigneeId);
        Assert.Equal(TicketStatuses.Assigned, t.Status);
        Assert.Equal(TicketAutoReviewStates.Assigned, t.AutoReview);
        var messages = await Messages(host, t.Id);
        var notice = Assert.Single(messages, m => m.Visibility == MessageVisibility.Public && m.From == MessageFrom.System);
        Assert.Equal($"Thanks for contacting Kavanii support. Your ticket {t.NumberText} has been assigned to Sam from our " +
                     "support team, who will get back to you as soon as possible.", notice.Text);
        Assert.Contains(messages, m => m.Visibility == MessageVisibility.Internal && m.Text.Contains("It's a fault"));
        var email = Assert.Single(await Emails(host, t.Id));
        Assert.Contains("has been assigned to Sam", email.Text);
        Assert.Contains("\n\n" + SupportEmailBody.Team + "\n", email.Text); // the team signs, not "Kavanii, Kavanii support"
        Assert.DoesNotContain("Kavanii,", email.Text);
        var decision = await host.WithDb(db => db.Set<AssignmentDecision>().AsNoTracking().SingleAsync(d => d.TicketId == t.Id));
        Assert.Contains("least busy", decision.Reason);
        Assert.Contains("Busy Bee (3 open)", decision.Candidates);

        // Nothing more to do on the next run.
        Assert.Equal(0, await Run(host));
    }

    [Fact]
    public async Task Urgent_patient_or_billing_tickets_never_get_an_automatic_answer()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        var word = ChatTestKit.Word();
        await ChatTestKit.SeedArticle(host.Root, $"Changing {word} plans", $"Open Billing, then {word}.");
        await Staff(host, "Alex Kim");

        au.Script.Enqueue(_ => au.Text(Triage));
        var patient = await Raise(host, $"{word} question", $"How do I change the {word} for my patient's notes?");
        au.Script.Enqueue(_ => au.Text(Triage));
        var billing = await Raise(host, $"{word} plan", $"Please cancel my subscription and refund the {word} charge.");
        au.Script.Enqueue(_ => au.Text("""{"category":"other","severity":"s1","confidence":0.9,"reasons":["The whole clinic can't log in."]}"""));
        var urgent = await Raise(host, $"{word} down", $"The whole clinic can't log in to {word}.");
        Assert.Equal("urgent", urgent.Priority);
        Assert.Equal(3, await Run(host));

        foreach (var id in new[] { patient.Id, billing.Id, urgent.Id })
        {
            var t = await Ticket(host, id);
            Assert.Equal(TicketAutoReviewStates.Assigned, t.AutoReview);
            Assert.NotNull(t.AssigneeId);
            Assert.DoesNotContain(await Messages(host, id), m => m.Channel == MessageChannels.Ai);
        }
        // Only the triage suggestions were sent; no answer was asked for.
        Assert.DoesNotContain(au.Requests, r => r.System.Contains("first look at a new support ticket"));
    }

    [Fact]
    public async Task Without_AI_tickets_still_go_to_a_person_with_a_notice()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true, configured: false);
        using var host = Host(au);
        await Staff(host, "Alex Kim");
        var ticket = await Raise(host, "How do I add a room?", "Where do I add a new treatment room?");
        await Run(host);
        var t = await Ticket(host, ticket.Id);
        Assert.NotNull(t.AssigneeId);
        Assert.Contains(await Messages(host, t.Id), m => m.Text.Contains("has been assigned to Alex"));
        Assert.Empty(au.Requests);
    }

    [Fact]
    public async Task When_the_AI_is_sure_it_sets_the_priority_once_and_the_reasons_are_kept()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        await Staff(host, "Alex Kim");
        au.Script.Enqueue(_ => au.Text(
            """{"category":"other","severity":"s2","confidence":0.85,"reasons":["Invoices can't be sent.","Patients are waiting."]}"""));
        var ticket = await Raise(host, "Invoices not sending", "None of our invoices are sending this morning.");

        var t = await Ticket(host, ticket.Id);
        Assert.Equal("high", t.Priority);
        Assert.Equal(TicketSeverities.S2, t.Severity);
        Assert.Equal(PrioritySources.Ai, t.PrioritySource);
        Assert.Equal(0.85, t.PriorityConfidence);
        Assert.Equal(["Invoices can't be sent.", "Patients are waiting."], SupportDesk.Lines(t.PriorityReasons));
        Assert.False(t.PriorityCheckNeeded);
        Assert.NotNull(t.SlaResponseDueUtc); // so Kavanii can show "We'll reply by"
        Assert.Single(au.Requests);

        // The first look uses the stored priority; it doesn't ask the AI to triage again.
        au.Script.Enqueue(_ => au.Text("""{"answerable":false,"reason":"A fault.","articleId":null,"answer":null}"""));
        await Run(host);
        Assert.DoesNotContain(au.Requests.Skip(1), r => r.System.Contains("You triage support tickets"));
        Assert.Equal("high", (await Ticket(host, ticket.Id)).Priority);
    }

    [Fact]
    public async Task When_the_AI_is_not_sure_the_least_busy_agent_gets_the_ticket_and_sets_the_priority()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        await Staff(host, "Busy Bee", open: 2);
        var free = await Staff(host, "Priya Shah");
        au.Script.Enqueue(_ => au.Text("""{"category":"other","severity":"s3","confidence":0.3,"reasons":["Hard to tell."]}"""));
        var ticket = await Raise(host, "Something odd", "It looks a bit strange today.");

        var t = await Ticket(host, ticket.Id);
        Assert.Equal(free, t.AssigneeId);
        Assert.True(t.PriorityCheckNeeded);
        Assert.Equal(PrioritySources.Ai, t.PrioritySource);
        Assert.NotEqual(TicketAutoReviewStates.Pending, t.AutoReview); // no automatic answer while it's unsure
        Assert.Contains(await Messages(host, t.Id), m => m.Text.Contains("has been assigned to Priya"));
        var decision = await host.WithDb(db => db.Set<AssignmentDecision>().AsNoTracking().SingleAsync(d => d.TicketId == t.Id));
        Assert.Contains("wasn't sure", decision.Reason);
        Assert.Equal(0, await Run(host));
    }
}
