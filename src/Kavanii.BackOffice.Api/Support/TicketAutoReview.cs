using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>Where the automatic first look at a ticket is (<see cref="SupportTicket.AutoReview"/>).</summary>
public static class TicketAutoReviewStates
{
    /// <summary>Waiting for the support background loop.</summary>
    public const string Pending = "pending";

    /// <summary>Being looked at right now (claimed by one server).</summary>
    public const string Reviewing = "reviewing";

    /// <summary>Answered from the knowledge base; waiting in Customer confirmation.</summary>
    public const string Answered = "answered";

    /// <summary>Given to a person (or the Unassigned queue when nobody was available).</summary>
    public const string Assigned = "assigned";

    /// <summary>Someone on the desk had already picked it up, so it was left alone.</summary>
    public const string Skipped = "skipped";

    /// <summary>Marked as junk (marketing, spam or automated mail) when it arrived: nobody was told or assigned.</summary>
    public const string Junk = "junk";
}

/// <summary>The question in a new ticket, for <see cref="ITicketResponder"/>.</summary>
/// <param name="PublicOnly">Not linked to a Kavanii practice (an email from anyone): public articles only.</param>
public sealed record TicketQuestion(string Subject, string Text, string? RequesterName, bool PublicOnly);

/// <summary>An answer for the customer (<see cref="Text"/>, from <see cref="ArticleTitle"/>), or why it needs a person.</summary>
public sealed record TicketResponse(bool Answered, string? Text, string Reason, Guid? ArticleId, string? ArticleTitle)
{
    public static TicketResponse No(string reason) => new(false, null, reason, null, null);
}

/// <summary>
/// Answers a simple question in a new ticket from published, AI-usable knowledge base articles. Implementations say
/// they're automated, never invent anything, and never deal with patient information or billing and account changes.
/// </summary>
public interface ITicketResponder
{
    Task<TicketResponse> AnswerAsync(TicketQuestion question, CancellationToken ct);
}

/// <summary>
/// The automatic first look at every new ticket raised in Kavanii or by email (<c>Support:AutoReview:Enabled</c>, on by
/// default). A simple question (severity s3 or s4) that the knowledge base answers is answered by the AI assistant, and
/// the ticket waits for the customer to confirm. Anything else, or anything the AI isn't sure of, goes to a person: the
/// assignment rules, else the least busy available agent. Either way the customer is told what happened and who has it.
/// Run by the support background loop straight after a ticket is saved.
/// </summary>
public static class TicketAutoReview
{
    public const string EnabledKey = "Support:AutoReview:Enabled";

    /// <summary>A claim older than this is taken to be from a server that stopped part way, and is tried again.</summary>
    public static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(10);

    public static bool On(IConfiguration configuration) => configuration.GetValue(EnabledKey, true);

    /// <summary>Tickets that get the first look: raised in Kavanii or by email.</summary>
    public static bool Looks(SupportTicket t) => t.Source is TicketSources.Kavanii or TicketSources.Email;

    /// <summary>Looks at waiting tickets, oldest first. Returns how many were done.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct, int max = 20)
    {
        var desk = services.GetRequiredService<SupportDesk>();
        var db = desk.Db;
        var now = desk.Now;
        var stale = now - StaleClaim;
        var ids = await db.SupportTickets.AsNoTracking()
            .Where(t => t.AutoReview == TicketAutoReviewStates.Pending ||
                        (t.AutoReview == TicketAutoReviewStates.Reviewing && t.UpdatedUtc < stale))
            .OrderBy(t => t.CreatedUtc).Select(t => t.Id).Take(max).ToListAsync(ct);
        var done = 0;
        foreach (var id in ids)
        {
            // Claim it, so two servers never answer the same ticket.
            var claimed = await db.SupportTickets
                .Where(t => t.Id == id && (t.AutoReview == TicketAutoReviewStates.Pending ||
                                           (t.AutoReview == TicketAutoReviewStates.Reviewing && t.UpdatedUtc < stale)))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.AutoReview, TicketAutoReviewStates.Reviewing)
                    .SetProperty(t => t.UpdatedUtc, now), ct);
            if (claimed == 0) continue;
            db.ChangeTracker.Clear();
            var ticket = await db.SupportTickets.FirstAsync(t => t.Id == id, ct);
            await ReviewAsync(services, desk, ticket, ct);
            done++;
        }
        return done;
    }

    private static async Task ReviewAsync(IServiceProvider services, SupportDesk desk, SupportTicket ticket, CancellationToken ct)
    {
        var db = desk.Db;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(TicketAutoReview));

        // Someone on the desk got there first (took it, replied or closed it): leave it with them.
        if (ticket.AssigneeId is not null || ticket.FirstResponseUtc is not null || !TicketStatuses.IsActive(ticket.Status))
        {
            ticket.AutoReview = TicketAutoReviewStates.Skipped;
            await db.SaveChangesAsync(ct);
            return;
        }

        var first = await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticket.Id && m.From == MessageFrom.Customer).OrderBy(m => m.Id)
            .Select(m => m.Text).FirstOrDefaultAsync(ct);
        TriageSuggestion? suggestion = null;
        TicketResponse response;
        try
        {
            // The AI already set the priority when the ticket arrived: use that rather than asking again.
            suggestion = SupportDesk.Stored(ticket) ?? await desk.SuggestAsync(ticket, first, ct);
            var severity = new[] { suggestion.Severity, ticket.Severity }.Min() ?? TicketSeverities.S3;
            var responder = services.GetService<ITicketResponder>();
            response =
                severity is TicketSeverities.S1 or TicketSeverities.S2
                    ? TicketResponse.No($"It looks urgent (severity {severity}), so a person should handle it.")
                    : responder is null
                        ? TicketResponse.No("Automatic answers aren't set up.")
                        : await responder.AnswerAsync(new TicketQuestion(ticket.Subject, first ?? "", ticket.RequesterName,
                            PublicOnly: ticket.PracticeId is null), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "The automatic look at ticket {Ticket} failed; it goes to a person.", ticket.Id);
            response = TicketResponse.No("The automatic look didn't work this time.");
        }

        if (response is { Answered: true, Text: { Length: > 0 } text })
            await desk.AutoAnswerAsync(ticket, text,
                response.ArticleTitle is null ? response.Reason : $"Used \"{response.ArticleTitle}\". {response.Reason}", ct);
        else
            await desk.HandToPersonAsync(ticket, first, response.Reason, suggestion, reopened: false, ct);
    }
}
