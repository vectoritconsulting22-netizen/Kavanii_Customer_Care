using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>The person a Kavanii call is made for (contract 6.1 headers).</summary>
public readonly record struct KavaniiPerson(Guid UserId, bool IsOwner);

/// <summary>
/// Contract 6.2 and 6.3: the calls Kavanii makes for its Support Centre and chat. The practice is always in the path; a
/// ticket of another practice, or one the person may not see, is 404 exactly like one that doesn't exist.
/// </summary>
public static class SupportServiceEndpoints
{
    public const string TicketsScope = "tickets.write";
    public const string ChatScope = "chat.write";
    public const string UserHeader = "X-Kavanii-User";
    public const string OwnerHeader = "X-Kavanii-Owner";
    public const string IdempotencyHeader = "Idempotency-Key";
    public const int BodyLimit = 45 * 1024 * 1024;

    private static readonly HashSet<string> Categories =
        ["technical", "how_to", "billing", "ai", "appointments", "clinical", "security", "feature_request", "feedback", "other"];

    private static readonly HashSet<string> Impacts = ["critical", "high", "medium", "low"];

    public static void MapSupportServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var tickets = app.MapGroup("/api/v1/practices/{practiceId:guid}/tickets").WithTags("Service API: support")
            .RequireAuthorization(Policies.TicketsWrite);
        tickets.MapPost("", CreateTicket).WithMetadata(new RequestSizeLimitMetadata(BodyLimit));
        tickets.MapGet("", ListTickets);
        tickets.MapGet("/{ticketId:guid}", GetTicket);
        tickets.MapPost("/{ticketId:guid}/replies", Reply).WithMetadata(new RequestSizeLimitMetadata(BodyLimit));
        tickets.MapGet("/{ticketId:guid}/attachments/{attachmentId:guid}", Attachment);
        tickets.MapPost("/{ticketId:guid}/confirm", Confirm);
        tickets.MapPost("/{ticketId:guid}/rating", Rate);

        app.MapGet("/api/v1/chat/availability", async (SupportDesk desk, CancellationToken ct) =>
                Results.Ok(await desk.AvailabilityAsync(ct)))
            .WithTags("Service API: support").RequireAuthorization(Policies.ChatWrite);

        var chats = app.MapGroup("/api/v1/practices/{practiceId:guid}/chats").WithTags("Service API: support")
            .RequireAuthorization(Policies.ChatWrite);
        chats.MapPost("", StartChat);
        chats.MapGet("/{chatId:guid}", GetChat);
        chats.MapPost("/{chatId:guid}/messages", ChatMessage);
        chats.MapPost("/{chatId:guid}/end", EndChat);

        // The website chat (anonymous visitors, their own chat token). Mapped here so startup needn't change.
        app.MapSupportPublicChatEndpoints();
        app.MapWebsiteChatEndpoints();
    }

    // ---------- Helpers ----------

    internal static IResult Error(int status, string error, string? message = null) =>
        BillingServiceEndpoints.Error(status, error, message);

    private static IResult Invalid(string message) => Error(StatusCodes.Status400BadRequest, "invalid_request", message);

    private static IResult NotFound() => Error(StatusCodes.Status404NotFound, "not_found");

    private static bool TryPerson(HttpContext http, out KavaniiPerson person)
    {
        person = default;
        if (!Guid.TryParse(http.Request.Headers[UserHeader].ToString(), out var user) || user == Guid.Empty) return false;
        var owner = string.Equals(http.Request.Headers[OwnerHeader].ToString(), "true", StringComparison.OrdinalIgnoreCase);
        person = new KavaniiPerson(user, owner);
        return true;
    }

    private static IResult NoPerson() => Invalid("X-Kavanii-User must be the Kavanii user id.");

    /// <summary>Null = no header. Too long is cut rather than refused, so a retry still matches.</summary>
    private static string? IdempotencyKey(HttpContext http) =>
        SupportText.Clean(http.Request.Headers[IdempotencyHeader].ToString(), 100);

    /// <summary>Tickets of this practice the person may see: their own, or all of them for the owner.</summary>
    private static IQueryable<SupportTicket> Visible(BackOfficeDbContext db, Guid practiceId, KavaniiPerson person) =>
        db.SupportTickets.Where(t => t.PracticeId == practiceId && (person.IsOwner || t.KavaniiUserId == person.UserId));

    private static string Name(string? name) => SupportText.Clean(name, 200) ?? "Kavanii user";

    // ---------- Tickets ----------

    private static async Task<IResult> CreateTicket(Guid practiceId, CreateTicketRequest? request, HttpContext http,
        SupportDesk desk, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var db = desk.Db;
        var key = IdempotencyKey(http);
        if (key is not null && await ExistingByKeyAsync(db, practiceId, key, ct) is { } earlier)
            return earlier.KavaniiUserId == person.UserId
                ? Results.Ok(await desk.DetailForKavaniiAsync(earlier, person.UserId, ct))
                : KeyUsedByAnother();

        var subject = SupportText.Clean(request?.Subject, 150);
        var description = (request?.Description ?? "").Trim();
        if (subject is null) return Invalid("subject is required (up to 150 characters).");
        if (description.Length is < 10 or > 8000) return Invalid("description must be 10 to 8000 characters.");
        var category = (request?.Category ?? "").Trim().ToLowerInvariant();
        if (!Categories.Contains(category)) return Invalid("category isn't one of Kavanii's support categories.");
        // Kavanii no longer asks staff how urgent it is (the AI decides here), so impact is optional. A security concern
        // still arrives as critical.
        string? impact = (request?.Impact ?? "").Trim().ToLowerInvariant();
        if (impact.Length == 0) impact = null;
        else if (!Impacts.Contains(impact)) return Invalid("impact must be critical, high, medium or low, or left out.");
        var (files, fileError) = SupportFiles.Check(request?.Attachments);
        if (fileError is not null) return Error(StatusCodes.Status400BadRequest, "invalid_attachment", fileError);

        var ticket = new SupportTicket
        {
            Subject = subject, Source = TicketSources.Kavanii, PracticeId = practiceId,
            PracticeName = SupportText.Clean(request?.PracticeName, 300), KavaniiUserId = person.UserId,
            RequesterName = Name(request?.Name), RequesterEmail = Email(request?.Email), Category = category, Impact = impact,
            IdempotencyKey = key, Route = SupportText.Clean(request?.Route, 200), Module = SupportText.Clean(request?.Module, 60),
            AppVersion = SupportText.Clean(request?.AppVersion, 40), Browser = SupportText.Clean(request?.Browser, 300),
        };
        var first = new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = ticket.RequesterName!, Text = description, Channel = MessageChannels.Kavanii,
        };
        try
        {
            await desk.CreateAsync(ticket, first, files, ct);
        }
        catch (DbUpdateException) when (key is not null)
        {
            // The same request arrived twice at once: give back the one that was saved.
            desk.Db.ChangeTracker.Clear();
            var saved = await ExistingByKeyAsync(db, practiceId, key, ct);
            if (saved is null) throw;
            return saved.KavaniiUserId == person.UserId
                ? Results.Ok(await desk.DetailForKavaniiAsync(saved, person.UserId, ct))
                : KeyUsedByAnother();
        }
        return Results.Json(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>
    /// The practice's ticket made with this key (the key is unique per practice). Callers hand it back only when it
    /// was made for the same person, so a repeated key never shows one person another's ticket.
    /// </summary>
    private static Task<SupportTicket?> ExistingByKeyAsync(BackOfficeDbContext db, Guid practiceId, string key,
        CancellationToken ct) =>
        db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(t => t.PracticeId == practiceId && t.IdempotencyKey == key, ct);

    private static IResult KeyUsedByAnother() => Error(StatusCodes.Status409Conflict, "idempotency_key_in_use",
        "That Idempotency-Key was already used for someone else's request. Send a new key.");

    private static string? Email(string? value) =>
        SupportText.LooksLikeEmail(value) ? SupportText.Normalise(value) : null;

    private static async Task<IResult> ListTickets(Guid practiceId, HttpContext http, BackOfficeDbContext db, string? status,
        int? page, int? pageSize, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var current = Math.Max(page ?? 1, 1);
        var query = Visible(db, practiceId, person).AsNoTracking();

        var wanted = (status ?? "").Trim().ToLowerInvariant();
        // Kavanii filters by its own four statuses; each stands for a group of the desk's (TicketStatuses.FromKavanii).
        if (wanted == "active") query = query.Where(t => TicketStatuses.Active.Contains(t.Status));
        else if (TicketStatuses.KavaniiStatuses.Contains(wanted))
        {
            var group = TicketStatuses.FromKavanii(wanted);
            query = query.Where(t => group.Contains(t.Status));
        }
        else if (wanted.Length > 0) return Invalid("status must be open, pending, solved, closed or active.");

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.UpdatedUtc).ThenByDescending(t => t.Number)
            .Skip((current - 1) * size).Take(size).ToListAsync(ct);
        var ids = rows.Select(t => t.Id).ToList();
        var chats = await db.SupportChats.AsNoTracking().Where(c => ids.Contains(c.TicketId))
            .ToDictionaryAsync(c => c.TicketId, c => c.Id, ct);
        var items = rows.Select(t => SupportDesk.Row(t, person.UserId, chats.TryGetValue(t.Id, out var c) ? c : null)).ToList();
        return Results.Ok(new TicketPageDto(current, size, total, items));
    }

    private static async Task<IResult> GetTicket(Guid practiceId, Guid ticketId, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var ticket = await Visible(desk.Db, practiceId, person).AsNoTracking().FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        return ticket is null ? NotFound() : Results.Ok(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct));
    }

    private static async Task<IResult> Reply(Guid practiceId, Guid ticketId, CustomerReplyRequest? request, HttpContext http,
        SupportDesk desk, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var ticket = await Visible(desk.Db, practiceId, person).FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return NotFound();

        var key = IdempotencyKey(http);
        if (key is not null && await desk.Db.SupportMessages.AsNoTracking()
                .AnyAsync(m => m.TicketId == ticket.Id && m.IdempotencyKey == key, ct))
            return Results.Ok(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct));

        var text = (request?.Text ?? "").Trim();
        if (text.Length is < 1 or > 8000) return Invalid("text must be 1 to 8000 characters.");
        if (TicketStatuses.IsClosed(ticket.Status))
            return Error(StatusCodes.Status409Conflict, "ticket_closed",
                "This ticket is closed, so it can't take replies. Raise a new ticket instead.");
        var (files, fileError) = SupportFiles.Check(request?.Attachments);
        if (fileError is not null) return Error(StatusCodes.Status400BadRequest, "invalid_attachment", fileError);

        await desk.AddCustomerMessageAsync(ticket, text, Name(request?.Name), MessageChannels.Kavanii, files, key, null, ct);
        return Results.Json(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Attachment(Guid practiceId, Guid ticketId, Guid attachmentId, HttpContext http,
        BackOfficeDbContext db, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var visible = await Visible(db, practiceId, person).AsNoTracking().AnyAsync(t => t.Id == ticketId, ct);
        if (!visible) return NotFound();
        var file = await (from a in db.SupportAttachments.AsNoTracking()
                          join m in db.SupportMessages.AsNoTracking() on a.MessageId equals m.Id
                          where a.Id == attachmentId && a.TicketId == ticketId && m.Visibility == MessageVisibility.Public
                          select a).FirstOrDefaultAsync(ct);
        return file is null ? NotFound() : Results.File(file.Content, file.ContentType, file.FileName);
    }

    /// <summary>
    /// The person confirms a solved ticket is fixed: it closes (contract 6.2). Already closed: nothing changes. Not
    /// solved: 409 ticket_not_solved.
    /// </summary>
    private static async Task<IResult> Confirm(Guid practiceId, Guid ticketId, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var ticket = await Visible(desk.Db, practiceId, person).FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return NotFound();
        if (!TicketStatuses.IsClosed(ticket.Status) && !await desk.ConfirmByCustomerAsync(ticket, ct))
            return NotSolved();
        return Results.Ok(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct));
    }

    /// <summary>
    /// Customer satisfaction for a solved or closed ticket: <c>{ "score": 1-5, "comment": "..." }</c> (contract 6.2). A
    /// later rating replaces an earlier one.
    /// </summary>
    private static async Task<IResult> Rate(Guid practiceId, Guid ticketId, RatingRequest? request, HttpContext http,
        SupportDesk desk, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var ticket = await Visible(desk.Db, practiceId, person).FirstOrDefaultAsync(t => t.Id == ticketId, ct);
        if (ticket is null) return NotFound();
        if (request?.Score is not (>= 1 and <= 5)) return Invalid("score must be a whole number from 1 to 5.");
        var comment = (request.Comment ?? "").Trim();
        if (comment.Length > 1000) return Invalid("comment can be up to 1000 characters.");
        if (!TicketStatuses.IsSolved(ticket.Status) && !TicketStatuses.IsClosed(ticket.Status)) return NotSolved();
        ticket.CsatScore = request.Score;
        ticket.CsatComment = comment.Length == 0 ? null : comment;
        ticket.CsatUtc = desk.Now;
        await desk.Db.SaveChangesAsync(ct);
        return Results.Ok(await desk.DetailForKavaniiAsync(ticket, person.UserId, ct));
    }

    private static IResult NotSolved() => Error(StatusCodes.Status409Conflict, "ticket_not_solved",
        "This ticket isn't solved yet, so it can't be confirmed or rated.");

    // ---------- Chat ----------

    private static async Task<IResult> StartChat(Guid practiceId, StartChatRequest? request, HttpContext http,
        SupportDesk desk, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var db = desk.Db;
        var key = IdempotencyKey(http);
        if (key is not null && await ExistingByKeyAsync(db, practiceId, key, ct) is { } earlier)
            return earlier.KavaniiUserId == person.UserId
                ? Results.Ok(await StartAnswerAsync(desk, earlier, person, ct))
                : KeyUsedByAnother();

        var text = (request?.Text ?? "").Trim();
        if (text.Length is < 1 or > 2000) return Invalid("text must be 1 to 2000 characters.");

        var availability = await desk.AvailabilityAsync(ct);
        var live = availability.Available && request?.LeaveMessage != true;
        var name = Name(request?.Name);
        var ticket = new SupportTicket
        {
            Subject = SupportText.SubjectFrom(text, live ? "Chat: " : "Message: "), Source = TicketSources.Chat,
            PracticeId = practiceId, PracticeName = SupportText.Clean(request?.PracticeName, 300), KavaniiUserId = person.UserId,
            RequesterName = name, RequesterEmail = Email(request?.Email), IdempotencyKey = key,
            Route = SupportText.Clean(request?.Route, 200), Module = SupportText.Clean(request?.Module, 60),
        };
        var first = new SupportMessage
        {
            From = MessageFrom.Customer, AuthorName = name, Text = text,
            Channel = live ? MessageChannels.Chat : MessageChannels.Kavanii,
        };
        try
        {
            await desk.CreateAsync(ticket, first, [], ct);
        }
        catch (DbUpdateException) when (key is not null)
        {
            db.ChangeTracker.Clear();
            var saved = await ExistingByKeyAsync(db, practiceId, key, ct);
            if (saved is null) throw;
            return saved.KavaniiUserId == person.UserId
                ? Results.Ok(await StartAnswerAsync(desk, saved, person, ct))
                : KeyUsedByAnother();
        }

        if (live)
        {
            var now = desk.Now;
            var chat = new SupportChat
            {
                TicketId = ticket.Id, PracticeId = practiceId, KavaniiUserId = person.UserId, State = ChatStates.Waiting,
                StartedUtc = now, UpdatedUtc = now,
            };
            db.SupportChats.Add(chat);
            await db.SaveChangesAsync(ct);

            // Only with Support:ChatAiFirst = true does the assistant answer Kavanii chats first (default: people only).
            if (ChatAssistant.AiFirstInKavanii(desk.Configuration))
            {
                var session = new SupportChatSession
                {
                    ChatId = chat.Id, TicketId = ticket.Id, Channel = ChatChannels.Kavanii, Handler = ChatHandlers.Ai,
                    CreatedUtc = now,
                };
                db.Set<SupportChatSession>().Add(session);
                await db.SaveChangesAsync(ct);
                await ChatAssistant.For(http, desk).OnCustomerMessageAsync(chat, ticket, session, text, ct);
            }
        }
        return Results.Json(await StartAnswerAsync(desk, ticket, person, ct), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<ChatStartDto> StartAnswerAsync(SupportDesk desk, SupportTicket ticket, KavaniiPerson person,
        CancellationToken ct)
    {
        var chat = await desk.Db.SupportChats.AsNoTracking().FirstOrDefaultAsync(c => c.TicketId == ticket.Id, ct);
        var detail = await desk.DetailForKavaniiAsync(ticket, person.UserId, ct);
        if (chat is null) return new ChatStartDto("ticket", null, detail);
        return new ChatStartDto("chat", await desk.ChatForKavaniiAsync(chat, ticket, 0, ct), detail);
    }

    /// <summary>A chat of this practice the person may see, with its ticket.</summary>
    private static async Task<(SupportChat? Chat, SupportTicket? Ticket)> FindChatAsync(BackOfficeDbContext db,
        Guid practiceId, Guid chatId, KavaniiPerson person, CancellationToken ct)
    {
        var chat = await db.SupportChats.FirstOrDefaultAsync(c => c.Id == chatId && c.PracticeId == practiceId &&
                                                                  (person.IsOwner || c.KavaniiUserId == person.UserId), ct);
        if (chat is null) return (null, null);
        var ticket = await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == chat.TicketId && t.PracticeId == practiceId, ct);
        return ticket is null ? (null, null) : (chat, ticket);
    }

    private static async Task<IResult> GetChat(Guid practiceId, Guid chatId, long? after, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var (chat, ticket) = await FindChatAsync(desk.Db, practiceId, chatId, person, ct);
        if (chat is null || ticket is null) return NotFound();
        return Results.Ok(await desk.ChatForKavaniiAsync(chat, ticket, Math.Max(0, after ?? 0), ct));
    }

    private static async Task<IResult> ChatMessage(Guid practiceId, Guid chatId, ChatMessageRequest? request,
        HttpContext http, SupportDesk desk, CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var (chat, ticket) = await FindChatAsync(desk.Db, practiceId, chatId, person, ct);
        if (chat is null || ticket is null) return NotFound();

        var key = IdempotencyKey(http);
        if (key is not null && await desk.Db.SupportMessages.AsNoTracking()
                .FirstOrDefaultAsync(m => m.TicketId == ticket.Id && m.IdempotencyKey == key, ct) is { } earlier)
            return Results.Ok(SupportDesk.ForKavanii(earlier, []));

        var text = (request?.Text ?? "").Trim();
        if (text.Length is < 1 or > 2000) return Invalid("text must be 1 to 2000 characters.");
        if (chat.State == ChatStates.Ended)
            return Error(StatusCodes.Status409Conflict, "chat_ended",
                "This chat has ended. You can still reply on the ticket.");

        var message = await desk.AddCustomerMessageAsync(ticket, text, Name(request?.Name), MessageChannels.Chat, [], key, null, ct);
        chat.UpdatedUtc = message.CreatedUtc;
        await desk.Db.SaveChangesAsync(ct);
        if (await desk.Db.Set<SupportChatSession>().FirstOrDefaultAsync(x => x.ChatId == chat.Id, ct) is
            { Handler: ChatHandlers.Ai } session)
            await ChatAssistant.For(http, desk).OnCustomerMessageAsync(chat, ticket, session, text, ct);
        return Results.Json(SupportDesk.ForKavanii(message, []), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> EndChat(Guid practiceId, Guid chatId, HttpContext http, SupportDesk desk,
        CancellationToken ct)
    {
        if (!TryPerson(http, out var person)) return NoPerson();
        var (chat, ticket) = await FindChatAsync(desk.Db, practiceId, chatId, person, ct);
        if (chat is null || ticket is null) return NotFound();
        await desk.EndChatAsync(chat, ticket, MessageFrom.Customer, ct);
        return Results.Ok(await desk.ChatForKavaniiAsync(chat, ticket, 0, ct));
    }
}
