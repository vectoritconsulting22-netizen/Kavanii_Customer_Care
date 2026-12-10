using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The junk check on new email tickets: marketing, spam and automated mail is marked Junk (nobody told, nobody
/// assigned, no SLA), and staff can change the status when it's a real request.
/// </summary>
public sealed class TicketJunkTests
{
    private static AiHost Host(FakeAiProvider au) => new(s => s["Support:AutoReview:Enabled"] = "true", au);

    private static async Task Staff(AiHost host, string name) => await host.WithDb(async db =>
    {
        db.StaffUsers.Add(new StaffUser
        {
            Email = $"s-{Guid.NewGuid():N}@kavanii.test", Name = name, Role = StaffRole.Support, CreatedUtc = DateTime.UtcNow,
            PasswordHash = "x",
        });
        return await db.SaveChangesAsync();
    });

    private static async Task<SupportTicket> Raise(AiHost host, string subject, string text, bool bulk = false,
        string source = TicketSources.Email)
    {
        await using var scope = host.App.Services.CreateAsyncScope();
        var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
        return await desk.CreateAsync(new SupportTicket
        {
            Subject = subject, Source = source, RequesterEmail = "news@vendor.test", RequesterName = "Vendor", BulkMail = bulk,
        }, new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = "Vendor", Text = text, Channel = MessageChannels.Email,
        }, [], CancellationToken.None);
    }

    private static Task<SupportTicket> Ticket(AiHost host, Guid id) =>
        host.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == id));

    private static Task<List<SupportMessage>> Messages(AiHost host, Guid id) =>
        host.WithDb(db => db.SupportMessages.AsNoTracking().Where(m => m.TicketId == id).OrderBy(m => m.Id).ToListAsync());

    private static string Triage(string junk, double junkConfidence) =>
        $$"""{"category":"other","severity":"s4","confidence":0.9,"reasons":["Not a question."],"junk":"{{junk}}","junkConfidence":{{junkConfidence}},"junkReason":"A trial upgrade promotion from another company"}""";

    [Fact]
    public async Task Marketing_email_the_AI_is_sure_of_is_marked_junk_and_nobody_is_told_or_assigned()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        await Staff(host, "Alex Kim");
        au.Script.Enqueue(_ => au.Text(Triage(JunkKinds.Marketing, 0.95)));
        var ticket = await Raise(host, "You've accomplished so much!", "Upgrade today and keep the momentum going.");

        var t = await Ticket(host, ticket.Id);
        Assert.Equal(TicketStatuses.Junk, t.Status);
        Assert.Equal(TicketAutoReviewStates.Junk, t.AutoReview);
        Assert.Null(t.AssigneeId);
        Assert.Null(t.SlaResponseDueUtc);
        var messages = await Messages(host, t.Id);
        Assert.DoesNotContain(messages, m => m.Visibility == MessageVisibility.Public && m.From == MessageFrom.System);
        var note = Assert.Single(messages, m => m.Text.StartsWith("Marked as junk"));
        Assert.Equal(MessageVisibility.Internal, note.Visibility);
        Assert.Contains("marketing email", note.Text);
        Assert.Contains("trial upgrade promotion", note.Text);
        Assert.Empty(await host.WithDb(db => db.SupportOutbox.AsNoTracking().Where(o => o.TicketId == t.Id).ToListAsync()));
        Assert.Equal("closed", TicketStatuses.ForKavanii(t.Status));

        // Staff decide it's real: the SLA starts and it's an ordinary ticket again.
        await using (var scope = host.App.Services.CreateAsyncScope())
        {
            var desk = scope.ServiceProvider.GetRequiredService<SupportDesk>();
            var tracked = await desk.Db.SupportTickets.SingleAsync(x => x.Id == t.Id);
            Assert.True(await desk.SetStatusAsync(tracked, TicketStatuses.InProgress, CancellationToken.None));
        }
        t = await Ticket(host, t.Id);
        Assert.Equal(TicketStatuses.InProgress, t.Status);
        Assert.Null(t.ClosedUtc);
        Assert.NotNull(t.SlaResponseDueUtc);
    }

    [Fact]
    public async Task A_real_request_or_an_unsure_junk_reading_goes_to_a_person_as_usual()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true);
        using var host = Host(au);
        await Staff(host, "Alex Kim");
        au.Script.Enqueue(_ => au.Text(Triage("no", 0.1)));
        var real = await Raise(host, "Can't log in", "I can't sign in to Kavanii this morning.");
        Assert.NotEqual(TicketStatuses.Junk, (await Ticket(host, real.Id)).Status);

        au.Script.Enqueue(_ => au.Text(Triage(JunkKinds.Marketing, 0.5)));
        var unsure = await Raise(host, "Partnership", "We'd love to talk about working together.");
        Assert.NotEqual(TicketStatuses.Junk, (await Ticket(host, unsure.Id)).Status);
    }

    [Fact]
    public async Task Without_AI_bulk_mail_with_an_unsubscribe_header_is_junk_and_other_email_is_not()
    {
        var au = new FakeAiProvider(AiOptions.Bedrock, true, configured: false);
        using var host = Host(au);
        await Staff(host, "Alex Kim");
        var bulk = await Raise(host, "Our December newsletter", "Read all about it.", bulk: true);
        var t = await Ticket(host, bulk.Id);
        Assert.Equal(TicketStatuses.Junk, t.Status);
        Assert.Contains(await Messages(host, t.Id), m => m.Text.Contains("bulk mail"));

        var person = await Raise(host, "Help with invoices", "How do I resend an invoice?");
        Assert.NotEqual(TicketStatuses.Junk, (await Ticket(host, person.Id)).Status);
        Assert.Empty(au.Requests);
    }

    [Fact]
    public void A_junk_ticket_is_finished_and_Kavanii_sees_it_closed()
    {
        Assert.Contains(TicketStatuses.Junk, TicketStatuses.All);
        Assert.DoesNotContain(TicketStatuses.Junk, TicketStatuses.Active);
        Assert.True(TicketStatuses.IsClosed(TicketStatuses.Junk));
        Assert.Contains(TicketStatuses.Junk, TicketStatuses.FromKavanii(TicketStatuses.Closed));
    }
}
