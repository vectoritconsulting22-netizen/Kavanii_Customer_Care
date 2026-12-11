using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

public sealed record ChatQueueRowDto(Guid Id, Guid TicketId, string Number, string Subject, string State,
    Guid? PracticeId, string? PracticeName, string? RequesterName, Guid? AgentId, string? AgentName,
    DateTime StartedUtc, DateTime? AcceptedUtc, DateTime? EndedUtc, DateTime LastActivityUtc, string? LastMessage,
    string Source, string Handler, string? HandoverReason, DateTime QueuedUtc, DateTime FirstReplyDueUtc,
    DateTime? FirstReplyUtc, Guid? OfferedToId, string? OfferedToName, bool Verified, int? CsatScore,
    long? LastMessageId = null, bool LastFromCustomer = false);

public sealed record ChatQueueDto(IReadOnlyList<ChatQueueRowDto> Items, AvailabilityDto Availability, int MaxChatsPerAgent,
    int MyActive, int FirstReplySeconds);

public sealed record ChatCustomerDto(Guid AccountId, Guid PracticeId, string Name, string? OrgNumber, string? PlanCode,
    string? PlanName, string Status);

public sealed record ChatVisitorDto(string? Name, string? Email, bool Verified);

public sealed record ChatSuggestionDto(Guid ArticleId, string ArticleTitle, string Draft);

public sealed record CallbackDto(Guid Id, Guid TicketId, string Name, string Phone, string? PreferredTime, string? Note,
    string RequestedBy, Guid? AssigneeId, DateTime CreatedUtc, DateTime? DoneUtc, string? DoneBy);

public sealed record ChatSlaDto(DateTime QueuedUtc, DateTime DueUtc, DateTime? FirstReplyUtc, int Seconds, bool WithAssistant);

public sealed record ChatCsatDto(int? Score, string? Comment, string How);

public sealed record ChatContextDto(Guid ChatId, Guid TicketId, string Number, string State, string Source, string Handler,
    string? HandoverReason, ChatCustomerDto? Customer, ChatVisitorDto Visitor, IReadOnlyList<TicketRefDto> OpenTickets,
    string? Module, ChatSuggestionDto? Suggestion, IReadOnlyList<CallbackDto> Callbacks, ChatSlaDto Sla, ChatCsatDto Csat,
    string? ArticleBaseUrl);

public sealed record TransferChatRequest(Guid? StaffId, string? Note);

public sealed record CallbackRequestBody(string? Name, string? Phone, string? PreferredTime, string? Note, Guid? AssigneeId);

public sealed record ChatAttachRequest(string? Text, List<AttachmentInput>? Attachments);

/// <summary>
/// The Chats screen's calls beyond take, reply and end (<see cref="SupportStaffEndpoints"/>): the queue with routing and
/// the first-reply timer, the customer card, transfer, call-back tasks and attachments.
/// </summary>
public static class SupportChatDeskEndpoints
{
    public static void MapSupportChatDeskEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/support").WithTags("Support desk: chats").RequireAuthorization(Policies.SupportView);
        view.MapGet("/chats", Queue);
        view.MapGet("/chats/{id:guid}/context", Context);
        view.MapGet("/callbacks", Callbacks);

        var act = app.MapGroup("/api/support").WithTags("Support desk: chats").RequireAuthorization(Policies.Support);
        act.MapPost("/chats/{id:guid}/transfer", Transfer);
        act.MapPost("/chats/{id:guid}/attachments", Attach).WithMetadata(new RequestSizeLimitMetadata(45 * 1024 * 1024));
        act.MapPost("/tickets/{id:guid}/callbacks", CreateCallback);
        act.MapPost("/callbacks/{id:guid}/done", CallbackDone);
    }

    private static IResult Problem(int status, string message) => SupportStaffEndpoints.Problem(status, message);

    private static IResult ChatNotFound() => Problem(StatusCodes.Status404NotFound, "That chat wasn't found.");

    public static string SourceOf(SupportTicket t) => t.Source == TicketSources.WebChat ? "website" : "kavanii";

    /// <summary>Waiting, with the assistant and active chats, then those ended in the last day.</summary>
    private static async Task<IResult> Queue(ClaimsPrincipal user, SupportDesk desk, CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var routing = new ChatRouting(desk);
        var since = now.AddDays(-1);
        var chats = await db.SupportChats.AsNoTracking()
            .Where(c => c.State != ChatStates.Ended || c.EndedUtc >= since)
            .OrderBy(c => c.State == ChatStates.Waiting ? 0 : c.State == ChatStates.Active ? 1 : 2)
            .ThenBy(c => c.StartedUtc).Take(200).ToListAsync(ct);
        var chatIds = chats.Select(c => c.Id).ToList();
        var ticketIds = chats.Select(c => c.TicketId).ToList();
        var tickets = await db.SupportTickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var sessions = await db.Set<SupportChatSession>().AsNoTracking().Where(s => chatIds.Contains(s.ChatId))
            .ToDictionaryAsync(s => s.ChatId, ct);
        var lastIds = await db.SupportMessages.AsNoTracking()
            .Where(m => ticketIds.Contains(m.TicketId) && m.Visibility == MessageVisibility.Public && m.From != MessageFrom.System)
            .GroupBy(m => m.TicketId).Select(g => g.Max(m => m.Id)).ToListAsync(ct);
        var lastByTicket = await db.SupportMessages.AsNoTracking().Where(m => lastIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.TicketId, ct);
        var supportTimes = (await db.SupportMessages.AsNoTracking()
                .Where(m => ticketIds.Contains(m.TicketId) && m.From == MessageFrom.Support && m.Visibility == MessageVisibility.Public)
                .Select(m => new { m.TicketId, m.CreatedUtc }).ToListAsync(ct))
            .GroupBy(m => m.TicketId).ToDictionary(g => g.Key, g => g.Select(m => m.CreatedUtc).OrderBy(x => x).ToList());

        var waiting = chats.Where(c => c.State == ChatStates.Waiting && tickets.ContainsKey(c.TicketId) &&
                                       (!sessions.TryGetValue(c.Id, out var s) || s.Handler == ChatHandlers.Person))
            .OrderBy(c => sessions.TryGetValue(c.Id, out var s) ? s.HandedOverUtc ?? c.StartedUtc : c.StartedUtc)
            .Select(c => (c, tickets[c.TicketId])).ToList();
        var offers = await routing.OffersAsync(waiting, ct);
        var firstReply = routing.FirstReply;

        var items = chats.Where(c => tickets.ContainsKey(c.TicketId)).Select(c =>
        {
            var t = tickets[c.TicketId];
            sessions.TryGetValue(c.Id, out var s);
            lastByTicket.TryGetValue(c.TicketId, out var m);
            var preview = m?.Text is { } text ? (text.Length > 140 ? text[..140] + "…" : text) : null;
            var queued = s?.HandedOverUtc ?? c.StartedUtc;
            var replied = supportTimes.TryGetValue(c.TicketId, out var times) ? times.FirstOrDefault(x => x >= queued) : default;
            offers.TryGetValue(c.Id, out var offer);
            return new ChatQueueRowDto(c.Id, t.Id, t.NumberText, t.Subject, c.State, t.PracticeId, t.PracticeName,
                t.RequesterName, c.AgentId, c.AgentName, c.StartedUtc, c.AcceptedUtc, c.EndedUtc, c.UpdatedUtc, preview,
                SourceOf(t), s?.Handler ?? ChatHandlers.Person, s?.HandoverReason, queued, queued + firstReply,
                replied == default ? null : replied, offer?.Id, offer?.Name, t.PracticeId is not null, t.CsatScore,
                m?.Id, m?.From == MessageFrom.Customer);
        }).ToList();

        var me = SupportStaffEndpoints.Me(user);
        var mine = chats.Count(c => c.State == ChatStates.Active && c.AgentId == me.Id);
        return Results.Ok(new ChatQueueDto(items, await desk.AvailabilityAsync(ct), routing.MaxPerAgent, mine,
            (int)firstReply.TotalSeconds));
    }

    private static async Task<(SupportChat? Chat, SupportTicket? Ticket)> ChatAsync(BackOfficeDbContext db, Guid id,
        CancellationToken ct)
    {
        var chat = await db.SupportChats.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chat is null) return (null, null);
        return (chat, await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == chat.TicketId, ct));
    }

    /// <summary>The right-hand card: the customer (once linked), their open tickets, call-backs, the timer and a draft.</summary>
    private static async Task<IResult> Context(Guid id, HttpContext http, SupportDesk desk, CancellationToken ct)
    {
        var db = desk.Db;
        var (chat, t) = await ChatAsync(db, id, ct);
        if (chat is null || t is null) return ChatNotFound();
        var session = await db.Set<SupportChatSession>().AsNoTracking().FirstOrDefaultAsync(s => s.ChatId == id, ct);
        var routing = new ChatRouting(desk);

        ChatCustomerDto? customer = null;
        if (t.PracticeId is { } pid && await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == pid, ct) is { } account)
        {
            var planName = account.PlanCode is null ? null
                : await db.Plans.AsNoTracking().Where(p => p.Code == account.PlanCode).Select(p => p.Name).FirstOrDefaultAsync(ct);
            customer = new ChatCustomerDto(account.Id, account.PracticeId, account.PracticeName,
                account.OrgNumber is null ? null : OrgNumbers.Format(account.OrgNumber), account.PlanCode, planName, account.Status);
        }

        var others = db.SupportTickets.AsNoTracking().Where(x => x.Id != t.Id && TicketStatuses.Active.Contains(x.Status));
        others = t.PracticeId is { } practice ? others.Where(x => x.PracticeId == practice)
            : t.RequesterEmail is { } email ? others.Where(x => x.RequesterEmail == email)
            : others.Where(_ => false);
        var open = (await others.OrderByDescending(x => x.UpdatedUtc).Take(10).ToListAsync(ct))
            .Select(x => new TicketRefDto(x.Id, x.NumberText, x.Subject, x.Status)).ToList();

        var callbacks = await db.Set<CallbackRequest>().AsNoTracking().Where(c => c.TicketId == t.Id)
            .OrderByDescending(c => c.CreatedUtc).ToListAsync(ct);

        var queued = session?.HandedOverUtc ?? chat.StartedUtc;
        var firstReply = await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == t.Id && m.From == MessageFrom.Support && m.Visibility == MessageVisibility.Public &&
                        m.CreatedUtc >= queued)
            .OrderBy(m => m.Id).Select(m => (DateTime?)m.CreatedUtc).FirstOrDefaultAsync(ct);

        ChatSuggestionDto? suggestion = null;
        if (chat.State != ChatStates.Ended)
        {
            var lastSupport = await db.SupportMessages.AsNoTracking()
                .Where(m => m.TicketId == t.Id && m.From == MessageFrom.Support).MaxAsync(m => (long?)m.Id, ct) ?? 0;
            var asked = await db.SupportMessages.AsNoTracking()
                .Where(m => m.TicketId == t.Id && m.From == MessageFrom.Customer && m.Id > lastSupport)
                .OrderBy(m => m.Id).Select(m => m.Text).ToListAsync(ct);
            if (asked.Count > 0)
            {
                var website = t.Source == TicketSources.WebChat;
                var match = await ChatAssistant.For(http, desk).Agent.FindArticleAsync(string.Join("\n", asked), website, ct);
                if (match is not null)
                    suggestion = new ChatSuggestionDto(match.Id, match.Title,
                        $"Hi {SupportDesk.FirstName(t.RequesterName)}, this article should help: \"{match.Title}\"" +
                        (match.Summary is { Length: > 0 } s ? $"\n{s}" : "") + (match.Url is { } u ? $"\n{u}" : ""));
            }
        }

        var website2 = t.Source == TicketSources.WebChat;
        return Results.Ok(new ChatContextDto(chat.Id, t.Id, t.NumberText, chat.State, SourceOf(t),
            session?.Handler ?? ChatHandlers.Person, session?.HandoverReason, customer,
            new ChatVisitorDto(t.RequesterName, t.RequesterEmail, t.PracticeId is not null), open, t.Module, suggestion,
            callbacks.Select(Dto).ToList(),
            new ChatSlaDto(queued, queued + routing.FirstReply, firstReply, (int)routing.FirstReply.TotalSeconds,
                session?.Handler == ChatHandlers.Ai && chat.State != ChatStates.Ended),
            new ChatCsatDto(t.CsatScore, t.CsatComment, website2
                ? "Asked in the chat window when the chat ends."
                : "Asked in Kavanii once the ticket is solved."),
            desk.Configuration[ChatAssistant.ArticleBaseUrlKey]));
    }

    private static CallbackDto Dto(CallbackRequest c) => new(c.Id, c.TicketId, c.Name, c.Phone, c.PreferredTime, c.Note,
        c.RequestedBy, c.AssigneeId, c.CreatedUtc, c.DoneUtc, c.DoneBy);

    /// <summary>Hands an open chat to another online agent with room. The customer sees who joined.</summary>
    private static async Task<IResult> Transfer(Guid id, TransferChatRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var (chat, ticket) = await ChatAsync(db, id, ct);
        if (chat is null || ticket is null) return ChatNotFound();
        if (chat.State == ChatStates.Ended) return Problem(StatusCodes.Status409Conflict, "This chat has already ended.");
        if (request?.StaffId is not { } targetId) return Problem(StatusCodes.Status400BadRequest, "Choose who to transfer the chat to.");
        var me = SupportStaffEndpoints.Me(user);
        var adminLike = Perms.Can(user, Perms.DeskSupervise);
        if (chat.State == ChatStates.Active && chat.AgentId != me.Id && !adminLike)
            return Problem(StatusCodes.Status409Conflict, $"{chat.AgentName ?? "Someone else"} has this chat. Only they can transfer it.");
        if (targetId == chat.AgentId) return Problem(StatusCodes.Status409Conflict, "They already have this chat.");

        var target = await db.StaffUsers.AsNoTracking().Where(Perms.Any(Perms.TicketsEdit))
            .FirstOrDefaultAsync(s => s.Id == targetId && s.IsActive, ct);
        if (target is null) return Problem(StatusCodes.Status400BadRequest, "Choose an active Support or Admin staff member.");
        if (!(await desk.OnlineAgentIdsAsync(desk.Now, ct)).Contains(target.Id))
            return Problem(StatusCodes.Status409Conflict, $"{target.Name} isn't available for chats right now.");
        var routing = new ChatRouting(desk);
        if (!await routing.HasRoomAsync(target.Id, ct))
            return Problem(StatusCodes.Status409Conflict, $"{target.Name} already has {routing.MaxPerAgent} chats open.");

        var from = chat.AgentName;
        var now = desk.Now;
        chat.State = ChatStates.Active;
        chat.AgentId = target.Id;
        chat.AgentName = SupportDesk.FirstName(target.Name);
        chat.AcceptedUtc ??= now;
        chat.UpdatedUtc = now;
        SupportDesk.SetAssignee(ticket, target.Id, null);
        ticket.UpdatedUtc = now;
        if (await db.Set<SupportChatSession>().FirstOrDefaultAsync(s => s.ChatId == chat.Id, ct) is { Handler: ChatHandlers.Ai } session)
        {
            session.Handler = ChatHandlers.Person;
            session.HandedOverUtc ??= now;
            session.HandoverReason ??= $"Transferred to {target.Name} by {me.Name}.";
        }
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var note = SupportText.Clean(request.Note, 500);
            await desk.AddSystemMessageAsync(ticket,
                $"Chat transferred {(from is null ? "" : $"from {from} ")}to {target.Name} by {me.Name}." + (note is null ? "" : $" Note: {note}"),
                false, ct);
            var joined = await desk.AddSystemMessageAsync(ticket, $"{chat.AgentName} from Kavanii support joined the chat.", true, ct);
            desk.EnqueueEvent(ticket, TicketEventTypes.ChatAccepted, chat, joined, now);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await desk.Live.ChangedAsync(LiveKinds.Chat, chat.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.ChatTransfer, SupportDesk.Target(ticket), AuditStatus.Success,
            $"Transferred the chat to {target.Name}.");
        return Results.Ok(await SupportStaffEndpoints.DetailAsync(desk, ticket, ct));
    }

    /// <summary>Sends files (PNG, JPG or PDF, up to 3 of 10 MB) in a chat you have.</summary>
    private static async Task<IResult> Attach(Guid id, ChatAttachRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var (chat, ticket) = await ChatAsync(desk.Db, id, ct);
        if (chat is null || ticket is null) return ChatNotFound();
        var me = SupportStaffEndpoints.Me(user);
        if (chat.State != ChatStates.Active || chat.AgentId != me.Id)
            return Problem(StatusCodes.Status409Conflict,
                chat.State == ChatStates.Ended ? "This chat has ended. Reply on the ticket instead." : "Take the chat before sending files.");
        var (files, error) = SupportFiles.Check(request?.Attachments);
        if (error is not null) return Problem(StatusCodes.Status400BadRequest, error);
        if (files.Count == 0) return Problem(StatusCodes.Status400BadRequest, "Choose a file to send.");
        var text = (request?.Text ?? "").Trim();
        if (text.Length > 2000) return Problem(StatusCodes.Status400BadRequest, "Write a message of up to 2,000 characters.");
        if (text.Length == 0) text = files.Count == 1 ? $"Sent a file: {files[0].FileName}" : $"Sent {files.Count} files.";
        await desk.AddAgentFilesAsync(ticket, chat, me, text, files, ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.ChatMessage, SupportDesk.Target(ticket), AuditStatus.Success,
            $"Chat message with {files.Count} file(s) sent.");
        return Results.Ok(await SupportStaffEndpoints.DetailAsync(desk, ticket, ct));
    }

    /// <summary>"Call back": a task to ring the person, kept on the ticket.</summary>
    private static async Task<IResult> CreateCallback(Guid id, CallbackRequestBody? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return Problem(StatusCodes.Status404NotFound, "That ticket wasn't found.");
        var phone = SupportText.Clean(request?.Phone, 40) ?? SupportText.Clean(t.Phone, 40);
        if (phone is null || phone.Count(char.IsAsciiDigit) < 8)
            return Problem(StatusCodes.Status400BadRequest, "Enter a phone number to call back.");
        var name = SupportText.Clean(request?.Name, 200) ?? t.RequesterName ?? "The customer";
        var me = SupportStaffEndpoints.Me(user);
        var row = new CallbackRequest
        {
            TicketId = t.Id, PracticeId = t.PracticeId, Name = name, Phone = phone,
            PreferredTime = SupportText.Clean(request?.PreferredTime, 100),
            Note = SupportText.Clean(PatientDataMask.Mask(request?.Note ?? "", out _), 1000),
            RequestedById = me.Id, RequestedBy = me.Name, AssigneeId = request?.AssigneeId ?? me.Id, CreatedUtc = desk.Now,
        };
        db.Set<CallbackRequest>().Add(row);
        await db.SaveChangesAsync(ct);
        await desk.AddSystemMessageAsync(t,
            $"Call-back requested by {me.Name}{(row.PreferredTime is null ? "" : $" ({row.PreferredTime})")}.", false, ct);
        await desk.Live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Callback, SupportDesk.Target(t), AuditStatus.Success,
            "Call-back task created.");
        return Results.Json(Dto(row), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Callbacks(string? state, ClaimsPrincipal user, SupportDesk desk, CancellationToken ct)
    {
        var query = desk.Db.Set<CallbackRequest>().AsNoTracking();
        query = (state ?? "open").Trim().ToLowerInvariant() switch
        {
            "done" => query.Where(c => c.DoneUtc != null),
            "all" => query,
            "mine" => query.Where(c => c.DoneUtc == null && c.AssigneeId == SupportStaffEndpoints.Me(user).Id),
            _ => query.Where(c => c.DoneUtc == null),
        };
        var rows = await query.OrderBy(c => c.CreatedUtc).Take(200).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(Dto).ToList() });
    }

    private static async Task<IResult> CallbackDone(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var row = await desk.Db.Set<CallbackRequest>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null) return Problem(StatusCodes.Status404NotFound, "That call-back wasn't found.");
        if (row.DoneUtc is null)
        {
            row.DoneUtc = desk.Now;
            row.DoneBy = SupportStaffEndpoints.Me(user).Name;
            await desk.Db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, SupportAuditActions.Callback, row.TicketId.ToString(), AuditStatus.Success,
                "Call-back marked done.");
        }
        return Results.Ok(Dto(row));
    }
}
