using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// Contract 6.5: what an email provider's inbound parse posts. <see cref="Authenticated"/> is the provider's
/// SPF/DKIM/DMARC verdict for the From address; missing = false. <see cref="Bulk"/>: sent as bulk mail (a List-Unsubscribe
/// header), which the junk check on new tickets reads as marketing.
/// </summary>
public sealed record InboundEmail(string? From, string? FromName, string? To, string? Subject, string? Text, string? Html,
    string? MessageId, string? InReplyTo, List<AttachmentInput>? Attachments, bool? Authenticated = null, bool? Bulk = null);

/// <summary><see cref="LeadId"/>: the email was from Calendly and was recorded on a lead instead of a ticket.</summary>
public sealed record InboundEmailResult(Guid? TicketId, string? Number, bool Threaded, bool Duplicate, Guid? LeadId = null);

/// <summary>
/// POST /webhooks/email. Provider-agnostic: anything that can post the JSON in contract 6.5 with the shared key. Replies
/// thread onto their ticket by [KAV-n] in the subject or In-Reply-To, but only when the sender is the ticket's requester
/// or has already written on it by email; anything else becomes a new ticket, even from an unknown sender (an agent links
/// it to a practice). A new ticket is linked to a practice on its own only when the provider says the sender passed
/// authentication.
/// </summary>
public static class EmailInboundEndpoints
{
    public const string KeyHeader = "X-Email-Key";
    public const int BodyLimit = 45 * 1024 * 1024;
    public const int MaxText = 20_000;
    public const string CalendlyLeadNote = "A Calendly email: recorded on a lead, not a ticket.";

    public static void MapEmailInbound(this IEndpointRouteBuilder app)
    {
        app.MapPost("/webhooks/email", Receive)
            .WithTags("Email in")
            .AllowAnonymous()
            .DisableAntiforgery() // held to the per-IP service limit (RateLimits)
            .WithMetadata(new RequestSizeLimitMetadata(BodyLimit));
    }

    /// <summary>Constant-time comparison of the shared key (hashes first, so lengths don't leak either).</summary>
    public static bool KeyMatches(string? expected, string? given)
    {
        if (string.IsNullOrEmpty(expected)) return false;
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(given ?? ""));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static async Task<IResult> Receive(HttpContext http, IOptionsMonitor<EmailOptions> options, SupportDesk desk,
        AuditLog audit, Infrastructure.RepeatedFailureGate failures, CancellationToken ct)
    {
        var o = options.CurrentValue;
        if (string.IsNullOrEmpty(o.InboundKey))
            return Results.Problem(title: "Email in isn't set up on this server.", statusCode: StatusCodes.Status503ServiceUnavailable);
        if (!KeyMatches(o.InboundKey, http.Request.Headers[KeyHeader]))
        {
            // Only the first refusal per IP a minute is audited, so a flood of bad keys can't fill the log.
            var ip = http.Connection.RemoteIpAddress?.ToString();
            if (failures.ShouldAudit("email-webhook", ip))
                await audit.WriteAsync(AuditActorTypes.System, "email", "Email in", SupportAuditActions.EmailIn,
                    "POST /webhooks/email", AuditStatus.Failure, "Refused: wrong or missing key.");
            else failures.Warn("email-webhook", ip, "email webhook with a wrong or missing key");
            return Results.Problem(title: "That isn't a signed email.", statusCode: StatusCodes.Status401Unauthorized);
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = BodyLimit;
        if (http.Request.ContentLength > BodyLimit)
            return Results.Problem(title: "That email is too large.", statusCode: StatusCodes.Status413PayloadTooLarge);

        InboundEmail? email;
        try
        {
            email = await JsonSerializer.DeserializeAsync<InboundEmail>(http.Request.Body, SupportDesk.PayloadJson, ct);
        }
        catch (JsonException)
        {
            return Results.Problem(title: "That email couldn't be read.", statusCode: StatusCodes.Status400BadRequest);
        }

        var from = SupportText.Normalise(email?.From);
        if (email is null || !SupportText.LooksLikeEmail(from))
            return Results.Problem(title: "The email has no sender address.", statusCode: StatusCodes.Status400BadRequest);
        // The desk's own messages bounced back are ignored, so a loop can't build up.
        if (from == SupportText.Normalise(o.From))
            return Results.Ok(new InboundEmailResult(null, null, false, true));

        var result = await ProcessAsync(email, from, desk, ct);
        await audit.WriteAsync(AuditActorTypes.System, "email", "Email in", SupportAuditActions.EmailIn,
            result.Number ?? (result.LeadId is { } lead ? $"lead {lead}" : "POST /webhooks/email"),
            result.Duplicate ? "duplicate" : AuditStatus.Success,
            result.Duplicate ? "Already received." : result.LeadId is not null ? CalendlyLeadNote
                : result.Threaded ? "Added to the ticket." : "New ticket.");
        return Results.Ok(result);
    }

    public static async Task<InboundEmailResult> ProcessAsync(InboundEmail email, string from, SupportDesk desk,
        CancellationToken ct)
    {
        var db = desk.Db;
        var messageId = SupportText.Clean(email.MessageId, 300);
        if (messageId is not null)
        {
            var seen = await db.SupportMessages.AsNoTracking()
                .Where(m => m.EmailMessageId == messageId && m.Channel == MessageChannels.Email)
                .Select(m => (Guid?)m.TicketId).FirstOrDefaultAsync(ct);
            if (seen is { } seenTicket)
            {
                var seenRow = await db.SupportTickets.AsNoTracking().Where(t => t.Id == seenTicket)
                    .Select(t => new { t.Number, t.Reference }).FirstAsync(ct);
                return new InboundEmailResult(seenTicket, seenRow.Reference ?? TicketNumbers.Format(seenRow.Number), true, true);
            }
        }

        var text = (email.Text ?? "").Trim();
        if (text.Length == 0) text = SupportText.FromHtml(email.Html);
        if (text.Length == 0) text = "(The email had no text.)";
        if (text.Length > MaxText) text = text[..MaxText] + "\n\n(The rest of the email was cut.)";

        // A Calendly booking, move or cancellation is about a sales lead, not a support request. Only when the provider
        // vouched for the sender, so a faked "Calendly" email can't write into the pipeline. A customer's booking, one that can't be read, or a
        // cancellation with no lead to cancel on, stays a ticket.
        if (email.Authenticated == true && CalendlyEmails.IsFromCalendly(from) &&
            CalendlyEmails.Parse(email.Subject, text) is { } booking &&
            await MarketingEndpoints.RecordCalendlyEmailAsync(db, desk.Audit, booking, desk.Now, ct) is { } lead)
            return new InboundEmailResult(null, null, false, false, lead.Id);

        var files = new List<CheckedFile>();
        var leftOut = 0;
        foreach (var a in email.Attachments ?? [])
        {
            if (files.Count < SupportFiles.MaxFromEmail && SupportFiles.TryRead(a, out var file, out _)) files.Add(file!);
            else leftOut++;
        }

        var ticket = await ThreadAsync(db, email, from, ct);
        var name = SupportText.Clean(email.FromName, 200) ?? from;
        string? followsOn = null;
        if (ticket is not null && TicketStatuses.IsClosed(ticket.Status))
        {
            followsOn = ticket.NumberText;
            ticket = null;
        }

        bool threaded;
        if (ticket is not null)
        {
            await desk.AddCustomerMessageAsync(ticket, text, name, MessageChannels.Email, files, null, messageId, ct, from);
            threaded = true;
        }
        else
        {
            // The From address is easy to fake, so it only picks the practice when the provider vouched for it.
            var practice = email.Authenticated == true ? await PracticeOfSenderAsync(db, from, ct) : null;
            ticket = new SupportTicket
            {
                Subject = SupportText.Clean(SupportText.StripReplyPrefixes(email.Subject ?? ""), 300)!,
                Source = TicketSources.Email, RequesterEmail = from, RequesterName = name,
                PracticeId = practice?.PracticeId, PracticeName = practice?.PracticeName, BulkMail = email.Bulk == true,
            };
            var first = new SupportMessage
            {
                From = MessageFrom.Customer, AuthorName = name, Channel = MessageChannels.Email, EmailMessageId = messageId,
                FromEmail = from,
                Text = followsOn is null ? text : $"(This follows on from {followsOn}, which is closed.)\n\n{text}",
            };
            await desk.CreateAsync(ticket, first, files, ct);
            threaded = false;
        }

        if (leftOut > 0)
            await desk.AddSystemMessageAsync(ticket,
                $"{leftOut} attachment{(leftOut == 1 ? " wasn't" : "s weren't")} kept: only PNG, JPG or PDF files up to 10 MB " +
                $"are kept, and up to {SupportFiles.MaxFromEmail} per email.", false, ct);
        return new InboundEmailResult(ticket.Id, ticket.NumberText, threaded, false);
    }

    /// <summary>
    /// [KAV-n] in the subject first, then In-Reply-To matching a message the desk sent or received. Either way the
    /// sender must belong on that ticket (<see cref="SenderBelongsAsync"/>); otherwise it's a new ticket, so a stranger
    /// who knows or guesses a number can't write into someone else's conversation.
    /// </summary>
    private static async Task<SupportTicket?> ThreadAsync(Data.BackOfficeDbContext db, InboundEmail email, string from,
        CancellationToken ct)
    {
        if (SupportText.TicketReferenceIn(email.Subject) is { } reference &&
            await FindByReferenceAsync(db, reference, ct) is { } byNumber &&
            await SenderBelongsAsync(db, byNumber, from, ct))
            return byNumber;

        var inReplyTo = SupportText.Clean(email.InReplyTo, 300);
        if (inReplyTo is null) return null;
        var ticketId = await db.SupportMessages.AsNoTracking().Where(m => m.EmailMessageId == inReplyTo)
            .Select(m => (Guid?)m.TicketId).FirstOrDefaultAsync(ct);
        if (ticketId is null) return null;
        var byReply = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        return byReply is not null && await SenderBelongsAsync(db, byReply, from, ct) ? byReply : null;
    }

    /// <summary>A ticket by its reference (KAV-2026-000123), or by an old number (KAV-123) not yet given a reference.</summary>
    public static async Task<SupportTicket?> FindByReferenceAsync(Data.BackOfficeDbContext db, string reference,
        CancellationToken ct)
    {
        var upper = reference.Trim().ToUpperInvariant();
        var legacy = TicketNumbers.Parse(upper) ?? -1;
        return await db.SupportTickets.FirstOrDefaultAsync(t => t.Reference == upper || (t.Reference == null && t.Number == legacy), ct);
    }

    /// <summary>The ticket's requester, or someone who has already emailed onto it.</summary>
    public static async Task<bool> SenderBelongsAsync(Data.BackOfficeDbContext db, SupportTicket ticket, string from,
        CancellationToken ct) =>
        SupportText.Normalise(ticket.RequesterEmail) == from ||
        await db.SupportMessages.AsNoTracking().AnyAsync(m => m.TicketId == ticket.Id && m.FromEmail == from, ct);

    /// <summary>The practice of the sender's earlier tickets, when they all point at the same one.</summary>
    private static async Task<(Guid PracticeId, string? PracticeName)?> PracticeOfSenderAsync(Data.BackOfficeDbContext db,
        string from, CancellationToken ct)
    {
        var ids = await db.SupportTickets.AsNoTracking()
            .Where(t => t.RequesterEmail == from && t.PracticeId != null)
            .Select(t => t.PracticeId!.Value).Distinct().Take(2).ToListAsync(ct);
        if (ids.Count != 1) return null;
        var name = await db.SupportTickets.AsNoTracking()
            .Where(t => t.PracticeId == ids[0] && t.PracticeName != null)
            .OrderByDescending(t => t.UpdatedUtc).Select(t => t.PracticeName).FirstOrDefaultAsync(ct);
        return (ids[0], name);
    }
}
