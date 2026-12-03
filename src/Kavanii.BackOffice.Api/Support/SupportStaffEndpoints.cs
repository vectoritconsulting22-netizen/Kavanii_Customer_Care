using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// The agent console. Support and Admin can view and act; Billing can view only (billing questions arrive here too). Every
/// action is audited. Internal notes are only ever shown here.
/// </summary>
public static class SupportStaffEndpoints
{
    public const int MaxReply = 20_000;
    public const int ImportBodyLimit = 20 * 1024 * 1024;

    public static void MapSupportStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.SupportView);
        view.MapGet("/tickets", Tickets);
        view.MapGet("/tickets/{id:guid}", Ticket);
        view.MapGet("/tickets/{id:guid}/attachments/{attachmentId:guid}", Attachment);
        view.MapGet("/agents", Agents);
        view.MapGet("/presence", Presence);
        view.MapGet("/practices", Practices);
        view.MapGet("/practices/{practiceId:guid}/summary", PracticeSummary);

        var act = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.Support);
        act.MapPost("/tickets/{id:guid}/replies", Reply);
        act.MapPost("/tickets/{id:guid}/assign", Assign);
        act.MapPost("/tickets/{id:guid}/status", Status);
        act.MapPost("/tickets/{id:guid}/practice", LinkPractice);
        act.MapPost("/presence", SetPresence);
        act.MapPost("/chats/{id:guid}/accept", AcceptChat);
        act.MapPost("/chats/{id:guid}/messages", ChatMessage);
        act.MapPost("/chats/{id:guid}/end", EndChat);

        // The chat queue (routing, first-reply timer), customer card, transfer, call-backs and files.
        app.MapSupportChatDeskEndpoints();

        app.MapPost("/api/support/import/zoho", Import).WithTags("Support desk")
            .RequireAuthorization(Perms.Policy(Perms.DeskSettingsEdit))
            .WithMetadata(new Billing.RequestSizeLimitMetadata(ImportBodyLimit));
    }

    internal static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    internal static IResult TicketNotFound() => Problem(StatusCodes.Status404NotFound, "That ticket wasn't found.");

    internal static AgentRef Me(ClaimsPrincipal user) =>
        new(Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty,
            user.FindFirst(StaffClaims.Name)?.Value ?? "Kavanii support");

    internal static string Target(SupportTicket t) => SupportDesk.Target(t);

    // ---------- Tickets ----------

    /// <summary>
    /// The queue. <paramref name="status"/>: active (default), all (every status), a desk status, or Kavanii's open,
    /// pending or solved (each a group of desk statuses). <paramref name="view"/>: mine, unassigned, overdue, due-soon,
    /// pending-customer or escalated.
    /// </summary>
    private static async Task<IResult> Tickets(SupportDesk desk, ClaimsPrincipal user, string? status,
        string? assignee, Guid? practiceId, string? search, string? source, string? priority, string? tag, int? page,
        int? pageSize, string? view, string? severity, string? category, CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var size = Math.Clamp(pageSize ?? 50, 1, 200);
        var current = Math.Max(page ?? 1, 1);
        var query = db.SupportTickets.AsNoTracking();

        var wanted = (status ?? "active").Trim().ToLowerInvariant();
        if (wanted == "active") query = query.Where(t => TicketStatuses.Active.Contains(t.Status));
        else if (wanted == "all") { }
        else if (TicketStatuses.IsValid(wanted)) query = query.Where(t => t.Status == wanted);
        else if (TicketStatuses.KavaniiStatuses.Contains(wanted))
        {
            var group = TicketStatuses.FromKavanii(wanted);
            query = query.Where(t => group.Contains(t.Status));
        }
        else return Problem(StatusCodes.Status400BadRequest, "Choose a status from the list, active or all.");

        switch ((view ?? "").Trim().ToLowerInvariant())
        {
            case "":
            case "all":
                break;
            case "mine":
                var mine = Me(user).Id;
                query = query.Where(t => t.AssigneeId == mine && TicketStatuses.Active.Contains(t.Status));
                break;
            case "unassigned":
                query = query.Where(t => t.AssigneeId == null && TicketStatuses.Active.Contains(t.Status));
                break;
            case "overdue":
                query = SlaEngine.Overdue(query, now);
                break;
            case "due-soon":
                query = SlaEngine.DueSoonQuery(query, now);
                break;
            case "pending-customer":
                query = query.Where(t => t.Status == TicketStatuses.PendingCustomer || t.Status == TicketStatuses.Pending);
                break;
            case "escalated":
                query = query.Where(t => t.Status == TicketStatuses.Escalated);
                break;
            case "priority-check":
                // The AI wasn't sure of the priority: an agent is to set it.
                query = query.Where(t => t.PriorityCheckNeeded && TicketStatuses.Active.Contains(t.Status));
                break;
            default:
                return Problem(StatusCodes.Status400BadRequest,
                    "View must be mine, unassigned, overdue, due-soon, pending-customer, escalated or priority-check.");
        }
        if (!string.IsNullOrWhiteSpace(severity))
        {
            var sev = TicketSeverities.Read(severity);
            if (sev is null) return Problem(StatusCodes.Status400BadRequest, "Severity must be S1, S2, S3 or S4.");
            query = query.Where(t => t.Severity == sev);
        }
        if (!string.IsNullOrWhiteSpace(category))
        {
            var cat = category.Trim().ToLowerInvariant();
            query = query.Where(t => t.DeskCategory == cat);
        }

        switch ((assignee ?? "").Trim().ToLowerInvariant())
        {
            case "":
            case "anyone":
                break;
            case "me":
                var me = Me(user).Id;
                query = query.Where(t => t.AssigneeId == me);
                break;
            case "none":
                query = query.Where(t => t.AssigneeId == null);
                break;
            default:
                if (!Guid.TryParse(assignee, out var assigneeId))
                    return Problem(StatusCodes.Status400BadRequest, "Choose an assignee from the list.");
                query = query.Where(t => t.AssigneeId == assigneeId);
                break;
        }

        if (practiceId is { } p) query = query.Where(t => t.PracticeId == p);
        if (!string.IsNullOrWhiteSpace(source))
        {
            var s = source.Trim().ToLowerInvariant();
            if (!TicketSources.All.Contains(s))
                return Problem(StatusCodes.Status400BadRequest, "Source must be kavanii, chat, email, zoho-import or web-chat.");
            query = query.Where(t => t.Source == s);
        }
        if (!string.IsNullOrWhiteSpace(priority))
        {
            var pr = priority.Trim().ToLowerInvariant();
            if (!TicketPriorities.IsValid(pr))
                return Problem(StatusCodes.Status400BadRequest, "Priority must be none, low, medium, high or urgent.");
            query = query.Where(t => t.Priority == pr);
        }
        if (!string.IsNullOrWhiteSpace(tag))
        {
            // Tags are stored as "a,b,c", so match a whole tag only.
            var tg = tag.Trim().ToLowerInvariant();
            query = query.Where(t => t.Tags != null &&
                                     ("," + t.Tags + ",").Contains("," + tg + ","));
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var lower = term.ToLowerInvariant();
            var number = TicketNumbers.Parse(term) ?? -1;
            var upper = term.ToUpperInvariant();
            query = query.Where(t => (t.Reference == null && t.Number == number) ||
                                     (t.Reference != null && t.Reference.Contains(upper)) || t.Subject.ToLower().Contains(lower) ||
                                     (t.RequesterEmail != null && t.RequesterEmail.Contains(lower)) ||
                                     (t.RequesterName != null && t.RequesterName.ToLower().Contains(lower)) ||
                                     (t.PracticeName != null && t.PracticeName.ToLower().Contains(lower)) ||
                                     t.ExternalRef == "zoho:" + term);
        }

        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(t => t.UpdatedUtc).ThenByDescending(t => t.Number)
            .Skip((current - 1) * size).Take(size).ToListAsync(ct);
        var names = await StaffNamesAsync(db, ct);
        var ids = rows.Select(t => t.Id).ToList();
        var chats = await db.SupportChats.AsNoTracking().Where(c => ids.Contains(c.TicketId))
            .ToDictionaryAsync(c => c.TicketId, c => c.State, ct);
        var items = rows.Select(t => new StaffTicketRowDto(t.Id, t.NumberText, t.Subject, t.Status, t.Source, t.PracticeId,
            t.PracticeName, t.RequesterName, t.RequesterEmail, t.AssigneeId, NameOf(names, t.AssigneeId),
            chats.TryGetValue(t.Id, out var state) ? state : null, t.CreatedUtc, t.UpdatedUtc, t.Priority, t.Severity,
            t.DeskCategory, t.AssignedTeam, SlaEngine.View(t, now), PriorityInfoDto.Of(t))).ToList();
        return Results.Ok(new StaffTicketPageDto(current, size, total, items));
    }

    private static async Task<Dictionary<Guid, string>> StaffNamesAsync(BackOfficeDbContext db, CancellationToken ct) =>
        await db.StaffUsers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);

    private static string? NameOf(Dictionary<Guid, string> names, Guid? id) =>
        id is { } v && names.TryGetValue(v, out var n) ? n : null;

    private static async Task<IResult> Ticket(Guid id, SupportDesk desk, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return t is null ? TicketNotFound() : Results.Ok(await DetailAsync(desk, t, ct));
    }

    internal static async Task<StaffTicketDetailDto> DetailAsync(SupportDesk desk, SupportTicket t, CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var messages = await db.SupportMessages.AsNoTracking().Where(m => m.TicketId == t.Id).OrderBy(m => m.Id).ToListAsync(ct);
        var files = await db.SupportAttachments.AsNoTracking().Where(a => a.TicketId == t.Id)
            .Select(a => new { a.Id, a.MessageId, a.FileName, a.ContentType, a.SizeBytes }).ToListAsync(ct);
        var chat = await db.SupportChats.AsNoTracking().FirstOrDefaultAsync(c => c.TicketId == t.Id, ct);
        var names = await StaffNamesAsync(db, ct);
        var minutes = await db.SupportTimeEntries.AsNoTracking().Where(e => e.TicketId == t.Id).SumAsync(e => (int?)e.Minutes, ct) ?? 0;
        return new StaffTicketDetailDto(t.Id, t.NumberText, t.Subject, t.Status, t.Source, t.PracticeId, t.PracticeName,
            t.RequesterName, t.RequesterEmail, t.KavaniiUserId, t.AssigneeId, NameOf(names, t.AssigneeId), t.Category,
            t.Impact, t.Route, t.Module, t.AppVersion, t.Browser, t.ExternalRef, t.CreatedUtc, t.UpdatedUtc, t.SolvedUtc,
            t.ClosedUtc,
            chat is null ? null : new StaffChatDto(chat.Id, chat.State, chat.AgentId, chat.AgentName, chat.StartedUtc,
                chat.AcceptedUtc, chat.EndedUtc, chat.EndedBy),
            messages.Select(m => new StaffMessageDto(m.Id, m.Visibility, m.From, m.AuthorName, m.Text, m.Channel, m.CreatedUtc,
                files.Where(f => f.MessageId == m.Id)
                    .Select(f => new StaffAttachmentDto(f.Id, f.FileName, f.ContentType, f.SizeBytes)).ToList())).ToList(),
            SupportText.LooksLikeEmail(t.RequesterEmail), t.Priority, t.Classification, SupportText.SplitList(t.Tags),
            t.Phone, t.ProductName, SupportText.SplitList(t.CcEmails), t.Resolution, t.ResolutionBy, t.ResolutionUtc, minutes,
            t.Severity, t.DeskCategory,
            t.DeskCategory is null ? null : await db.Set<SupportCategory>().AsNoTracking()
                .Where(c => c.Key == t.DeskCategory).Select(c => c.Name).FirstOrDefaultAsync(ct),
            t.Environment, t.AssignedTeam,
            SlaEngine.View(t, now, await desk.Sla.PolicyAsync(t.Severity, await desk.Sla.PlanOfAsync(t, ct), ct) is { } p
                ? SlaEngine.Describe(p) : null),
            t.ResolvedUtc, t.ReopenedCount, TicketStatuses.ForKavanii(t.Status),
            t.DuplicateOfId is { } dup ? await RefAsync(db, dup, ct) : null,
            await LinksAsync(db, t.Id, ct),
            (await db.Set<TicketWorkItem>().AsNoTracking().Where(w => w.TicketId == t.Id).OrderBy(w => w.CreatedUtc).ToListAsync(ct))
                .Select(w => new WorkItemDto(w.Id, w.Ref, w.Title, w.Url, w.Status, w.Release, w.UpdatedUtc)).ToList(),
            t.CsatScore, t.CsatComment, t.CsatUtc,
            t.CsatScore is null && (TicketStatuses.IsClosed(t.Status) || TicketStatuses.IsSolved(t.Status)),
            t.TriageReviewedUtc is null && TicketStatuses.IsActive(t.Status) ? await SuggestionAsync(desk, t, ct) : null, PriorityInfoDto.Of(t));
    }

    private static async Task<TicketRefDto?> RefAsync(BackOfficeDbContext db, Guid id, CancellationToken ct)
    {
        var r = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return r is null ? null : new TicketRefDto(r.Id, r.NumberText, r.Subject, r.Status);
    }

    /// <summary>Links both ways: ones this ticket made, and ones other tickets made to it.</summary>
    private static async Task<List<TicketLinkDto>> LinksAsync(BackOfficeDbContext db, Guid id, CancellationToken ct)
    {
        var links = await db.Set<TicketLink>().AsNoTracking().Where(l => l.TicketId == id || l.RelatedTicketId == id)
            .OrderBy(l => l.CreatedUtc).ToListAsync(ct);
        var otherIds = links.Select(l => l.TicketId == id ? l.RelatedTicketId : l.TicketId).ToList();
        var others = await db.SupportTickets.AsNoTracking().Where(x => otherIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        return links.Where(l => others.ContainsKey(l.TicketId == id ? l.RelatedTicketId : l.TicketId)).Select(l =>
        {
            var outgoing = l.TicketId == id;
            var o = others[outgoing ? l.RelatedTicketId : l.TicketId];
            return new TicketLinkDto(l.Id, l.Kind, outgoing ? "to" : "from",
                new TicketRefDto(o.Id, o.NumberText, o.Subject, o.Status), l.CreatedBy, l.CreatedUtc);
        }).ToList();
    }

    /// <summary>The triage suggestion with who the rules would give it to. Shown until staff accept or dismiss it.</summary>
    internal static async Task<TriageSuggestionDto?> SuggestionAsync(SupportDesk desk, SupportTicket t, CancellationToken ct)
    {
        // The priority was set when the ticket arrived (by the AI, or for an agent to check) or by an agent: it's the
        // agent's from here, so no more suggestions (and no AI call each time the ticket is opened).
        if (t.PrioritySource is not null) return null;
        var s = await desk.SuggestAsync(t, null, ct);
        // Nothing to suggest when the ticket already says the same.
        if (t.DeskCategory == s.Category && t.Severity == s.Severity && t.Priority == s.Priority) return null;
        var probe = new SupportTicket
        {
            Id = t.Id, Subject = t.Subject, Source = t.Source, PracticeId = t.PracticeId, KavaniiUserId = t.KavaniiUserId,
            RequesterEmail = t.RequesterEmail, Module = t.Module, Severity = s.Severity, DeskCategory = s.Category,
            AssignedTeam = t.AssignedTeam, Status = t.Status,
        };
        var outcome = t.AssigneeId is null ? await desk.Assignment.DecideAsync(probe, ct) : null;
        var name = outcome is not null ? outcome.StaffName
            : await desk.Db.StaffUsers.AsNoTracking().Where(x => x.Id == t.AssigneeId).Select(x => x.Name).FirstOrDefaultAsync(ct);
        return new TriageSuggestionDto(s.Category, s.CategoryName, s.Severity, s.Priority, s.Confidence, s.Reasons,
            outcome is not null ? outcome.StaffId : t.AssigneeId, name, outcome?.Team ?? t.AssignedTeam);
    }

    private static async Task<IResult> Attachment(Guid id, Guid attachmentId, BackOfficeDbContext db, CancellationToken ct)
    {
        var file = await db.SupportAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attachmentId && a.TicketId == id, ct);
        return file is null
            ? Problem(StatusCodes.Status404NotFound, "That attachment wasn't found.")
            : Results.File(file.Content, file.ContentType, file.FileName);
    }

    private static async Task<IResult> Reply(Guid id, StaffReplyRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var text = (request?.Text ?? "").Trim();
        if (text.Length == 0) return Problem(StatusCodes.Status400BadRequest, "Write a reply or a note first.");
        if (text.Length > MaxReply) return Problem(StatusCodes.Status400BadRequest, "A reply can be up to 20,000 characters.");
        var isInternal = request?.Internal == true;
        string? status = null;
        if (!string.IsNullOrWhiteSpace(request?.Status))
        {
            status = TicketStatuses.Read(request.Status);
            if (status is null) return Problem(StatusCodes.Status400BadRequest, "Choose a status from the list.");
        }
        if (TicketStatuses.IsClosed(t.Status) && !isInternal)
            return Problem(StatusCodes.Status409Conflict,
                "This ticket is closed. Reopen it before replying, or add an internal note.");

        var replyAll = !isInternal && request?.ReplyAll == true;
        var ccCount = replyAll ? SupportText.SplitList(t.CcEmails).Count(e => e != t.RequesterEmail) : 0;
        await desk.AddAgentMessageAsync(t, Me(user), text, isInternal, status, ct, replyAll);
        await audit.WriteStaffAsync(user, isInternal ? SupportAuditActions.Note : SupportAuditActions.Reply, Target(t),
            AuditStatus.Success,
            (isInternal ? "Internal note added" : "Public reply sent") +
            (status is null ? "." : $"; status set to {TicketStatuses.Label(status)}.") +
            (!isInternal && SupportText.LooksLikeEmail(t.RequesterEmail)
                ? " Emailed to the requester" + (ccCount > 0 ? $" and {ccCount} CC{(ccCount == 1 ? "" : "s")}." : ".")
                : ""));
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> Assign(Guid id, AssignRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        string who = "nobody";
        if (request?.StaffId is { } staffId)
        {
            var staff = await db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
            if (staff is null || !staff.IsActive || !TicketOwners.CanOwn(staff))
                return Problem(StatusCodes.Status400BadRequest, TicketOwners.Rule);
            who = staff.Name;
        }
        if (t.AssigneeId == request?.StaffId) return Results.Ok(await DetailAsync(desk, t, ct));
        var me = Me(user);
        SupportDesk.SetAssignee(t, request?.StaffId, null);
        desk.Assignment.Record(t, new AssignmentOutcome(request?.StaffId, request?.StaffId is null ? null : who,
            t.AssignedTeam, null, null,
            request?.StaffId is null ? $"Moved to the Unassigned queue by {me.Name}." : $"Assigned to {who} by {me.Name}.", ""),
            AssignmentKinds.Manual);
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Assign, Target(t), AuditStatus.Success, $"Assigned to {who}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> Status(Guid id, StatusRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var status = TicketStatuses.Read(request?.Status);
        if (status is null) return Problem(StatusCodes.Status400BadRequest, "Choose a status from the list.");
        var before = t.Status;
        if (await desk.SetStatusAsync(t, status, ct))
            await audit.WriteStaffAsync(user, SupportAuditActions.Status, Target(t), AuditStatus.Success,
                $"Status changed from {TicketStatuses.Label(before)} to {TicketStatuses.Label(status)}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> LinkPractice(Guid id, LinkPracticeRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (t.KavaniiUserId is not null && request?.PracticeId != t.PracticeId)
            return Problem(StatusCodes.Status409Conflict,
                "This ticket was raised in Kavanii, so it already belongs to that practice and can't be moved.");

        string detail;
        if (request?.PracticeId is { } practiceId)
        {
            var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
            if (account is null)
                return Problem(StatusCodes.Status400BadRequest,
                    "That practice isn't known here yet. Use Billing, Sync now to pick up new practices first.");
            t.PracticeId = practiceId;
            t.PracticeName = account.PracticeName;
            detail = $"Linked to {account.PracticeName} ({practiceId}).";
        }
        else
        {
            t.PracticeId = null;
            t.PracticeName = null;
            detail = "Practice link removed.";
        }
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.LinkPractice, Target(t), AuditStatus.Success, detail);
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> Practices(BackOfficeDbContext db, string? search, CancellationToken ct)
    {
        var query = db.BillingAccounts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var lower = search.Trim().ToLowerInvariant();
            Guid.TryParse(search.Trim(), out var asGuid);
            query = query.Where(a => a.PracticeName.ToLower().Contains(lower) || a.PracticeId == asGuid);
        }
        var items = await query.OrderBy(a => a.PracticeName).Take(20)
            .Select(a => new PracticeOptionDto(a.PracticeId, a.PracticeName)).ToListAsync(ct);
        return Results.Ok(new { items });
    }

    private static async Task<IResult> PracticeSummary(Guid practiceId, KavaniiServiceClient kavanii, CancellationToken ct)
    {
        if (!kavanii.IsConfigured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The Kavanii connection isn't set up on this server.");
        try
        {
            var summary = await kavanii.GetPracticeSummaryAsync(practiceId, ct);
            return summary is null
                ? Problem(StatusCodes.Status404NotFound, "Kavanii doesn't know that practice.")
                : Results.Ok(summary);
        }
        catch (KavaniiServiceException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    // ---------- Presence and chats ----------

    private static async Task<IResult> Presence(ClaimsPrincipal user, SupportDesk desk, CancellationToken ct)
    {
        var me = Me(user);
        var row = await desk.Db.SupportAgentPresence.AsNoTracking().FirstOrDefaultAsync(p => p.StaffUserId == me.Id, ct);
        return Results.Ok(await PresenceDtoAsync(desk, row, ct));
    }

    private static async Task<PresenceDto> PresenceDtoAsync(SupportDesk desk, SupportAgentPresence? row, CancellationToken ct)
    {
        var status = row?.Status ?? AgentStatuses.Away;
        var online = status == AgentStatuses.Available && row!.LastSeenUtc >= desk.Now - SupportDesk.OnlineWindow;
        return new PresenceDto(status, online, await desk.AvailabilityAsync(ct));
    }

    /// <summary>
    /// Set Available or Away, or (no status) just check in. The console checks in every minute while it's open; an agent
    /// who hasn't checked in for 2 minutes no longer counts as online.
    /// </summary>
    private static async Task<IResult> SetPresence(PresenceRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var me = Me(user);
        var db = desk.Db;
        string? status = null;
        if (!string.IsNullOrWhiteSpace(request?.Status))
        {
            status = request.Status.Trim().ToLowerInvariant();
            if (status is not (AgentStatuses.Available or AgentStatuses.Away))
                return Problem(StatusCodes.Status400BadRequest, "Choose Available or Away.");
        }

        var now = desk.Now;
        var row = await db.SupportAgentPresence.FirstOrDefaultAsync(p => p.StaffUserId == me.Id, ct);
        if (row is null)
        {
            row = new SupportAgentPresence { StaffUserId = me.Id, Status = AgentStatuses.Away, UpdatedUtc = now };
            db.SupportAgentPresence.Add(row);
        }
        var changed = status is not null && status != row.Status;
        if (changed)
        {
            row.Status = status!;
            row.UpdatedUtc = now;
        }
        row.LastSeenUtc = now;
        await db.SaveChangesAsync(ct);

        if (changed)
        {
            await live.ChangedAsync(LiveKinds.Presence, me.Id);
            await audit.WriteStaffAsync(user, SupportAuditActions.Presence, me.Name, AuditStatus.Success,
                status == AgentStatuses.Available ? "Set to Available for chats." : "Set to Away.");
        }
        return Results.Ok(await PresenceDtoAsync(desk, row, ct));
    }

    private static async Task<IResult> Agents(SupportDesk desk, CancellationToken ct)
    {
        var db = desk.Db;
        var since = desk.Now - SupportDesk.OnlineWindow;
        var staff = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive).Where(TicketOwners.Filter)
            .OrderBy(s => s.Name).ToListAsync(ct);
        var presence = await db.SupportAgentPresence.AsNoTracking().ToDictionaryAsync(p => p.StaffUserId, ct);
        var items = staff.Select(s =>
        {
            presence.TryGetValue(s.Id, out var p);
            var status = p?.Status ?? AgentStatuses.Away;
            return new AgentDto(s.Id, s.Name, s.Role.ToString(), status,
                status == AgentStatuses.Available && p!.LastSeenUtc >= since, p?.LastSeenUtc);
        }).ToList();
        return Results.Ok(new { items });
    }

    private static async Task<(SupportChat? Chat, SupportTicket? Ticket)> ChatAsync(BackOfficeDbContext db, Guid id,
        CancellationToken ct)
    {
        var chat = await db.SupportChats.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (chat is null) return (null, null);
        return (chat, await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == chat.TicketId, ct));
    }

    private static IResult ChatNotFound() => Problem(StatusCodes.Status404NotFound, "That chat wasn't found.");

    private static async Task<IResult> AcceptChat(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var (chat, ticket) = await ChatAsync(desk.Db, id, ct);
        if (chat is null || ticket is null) return ChatNotFound();
        var me = Me(user);
        if (chat.State == ChatStates.Ended) return Problem(StatusCodes.Status409Conflict, "This chat has already ended.");
        if (chat.State == ChatStates.Active)
            return chat.AgentId == me.Id
                ? Results.Ok(await DetailAsync(desk, ticket, ct))
                : Problem(StatusCodes.Status409Conflict, $"{chat.AgentName ?? "Someone else"} has already taken this chat.");

        var routing = new ChatRouting(desk);
        if (!await routing.HasRoomAsync(me.Id, ct))
            return Problem(StatusCodes.Status409Conflict,
                $"You already have {routing.MaxPerAgent} chats open. End one before taking another.");

        // Taking a chat from the assistant: a person has it now.
        if (await desk.Db.Set<SupportChatSession>().FirstOrDefaultAsync(s => s.ChatId == chat.Id, ct) is
            { Handler: ChatHandlers.Ai } session)
        {
            session.Handler = ChatHandlers.Person;
            session.HandedOverUtc = desk.Now;
            session.HandoverReason = $"Taken over from the assistant by {me.Name}.";
        }
        await desk.AcceptChatAsync(chat, ticket, me, ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.ChatAccept, Target(ticket), AuditStatus.Success,
            "Took the chat.");
        return Results.Ok(await DetailAsync(desk, ticket, ct));
    }

    private static async Task<IResult> ChatMessage(Guid id, StaffChatMessageRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var (chat, ticket) = await ChatAsync(desk.Db, id, ct);
        if (chat is null || ticket is null) return ChatNotFound();
        var text = (request?.Text ?? "").Trim();
        if (text.Length is 0 or > 2000) return Problem(StatusCodes.Status400BadRequest, "Write a message of up to 2,000 characters.");
        var me = Me(user);
        if (chat.State != ChatStates.Active || chat.AgentId != me.Id)
            return Problem(StatusCodes.Status409Conflict,
                chat.State == ChatStates.Ended ? "This chat has ended. Reply on the ticket instead." : "Take the chat before replying.");

        await desk.AddAgentMessageAsync(ticket, me, text, false, null, ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.ChatMessage, Target(ticket), AuditStatus.Success,
            "Chat message sent.");
        return Results.Ok(await DetailAsync(desk, ticket, ct));
    }

    private static async Task<IResult> EndChat(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var (chat, ticket) = await ChatAsync(desk.Db, id, ct);
        if (chat is null || ticket is null) return ChatNotFound();
        if (chat.State != ChatStates.Ended)
        {
            await desk.EndChatAsync(chat, ticket, MessageFrom.Support, ct);
            await audit.WriteStaffAsync(user, SupportAuditActions.ChatEnd, Target(ticket), AuditStatus.Success,
                "Ended the chat. The ticket stays as it is.");
        }
        return Results.Ok(await DetailAsync(desk, ticket, ct));
    }

    // ---------- Zoho import ----------

    private static async Task<IResult> Import(HttpContext http, bool? dryRun, ClaimsPrincipal user, ZohoDeskImport importer,
        AuditLog audit, CancellationToken ct)
    {
        string csv;
        using (var reader = new StreamReader(http.Request.Body))
            csv = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(csv))
            return Problem(StatusCodes.Status400BadRequest, "Choose Zoho Desk's ticket export (a CSV file) first.");

        var dry = dryRun != false;
        var result = await importer.RunAsync(csv, dry, ct);
        if (result.Error is not null) return Problem(StatusCodes.Status400BadRequest, result.Error);
        await audit.WriteStaffAsync(user, dry ? SupportAuditActions.ImportDryRun : SupportAuditActions.Import,
            "Zoho Desk CSV", AuditStatus.Success,
            $"{(dry ? "Dry run" : "Imported")}: {result.Rows} rows, {result.ToImport} {(dry ? "to import" : "imported")}, " +
            $"{result.AlreadyImported} already imported, {result.Skipped.Count} skipped.");
        return Results.Ok(result);
    }
}
