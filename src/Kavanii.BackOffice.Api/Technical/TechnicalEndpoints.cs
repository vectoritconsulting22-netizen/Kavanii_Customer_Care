using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using static Kavanii.BackOffice.Api.Support.SupportStaffEndpoints;

namespace Kavanii.BackOffice.Api.Technical;

// ---------- Shapes ----------

public sealed record TechnicalViewDto(string Key, string Label, int Count);

public sealed record TechnicalRowDto(Guid Id, string Number, string Subject, string Severity, string Status, string? Module,
    string? OrgNumber, string? AssigneeName, SlaDto Sla, DateTime UpdatedUtc);

public sealed record TechnicalDiagnosticsDto(string? Module, string? AppVersion, string Environment, string? Browser,
    string? Route, string? ProductName, string Source);

public sealed record TechnicalMessageDto(long Id, string Visibility, string From, string Author, string Text,
    DateTime CreatedUtc, int Attachments);

public sealed record TechnicalLinkDto(Guid Id, string Kind, Guid TicketId, string Number, string Subject, string Status);

public sealed record TechnicalRecordDto(string? ReproductionSteps, string? InvestigationNotes, string? RootCause,
    string? PermanentFix, string? Release, string? UpdatedBy, DateTime? UpdatedUtc);

public sealed record TechnicalDetailDto(Guid Id, string Number, string Subject, string Severity, string Status,
    string Priority, string? Classification, string? DeskCategory, string? DeskCategoryName, IReadOnlyList<string> Tags,
    string? OrgNumber, string? AssigneeName, bool OwnerIsSupport, string? AssignedTeam, DateTime CreatedUtc,
    DateTime UpdatedUtc, DateTime? ResolvedUtc, SlaDto Sla, TechnicalDiagnosticsDto Diagnostics,
    IReadOnlyList<TechnicalMessageDto> Messages, IReadOnlyList<TechnicalLinkDto> Links, IReadOnlyList<WorkItemDto> WorkItems,
    TechnicalRecordDto Record, string? Resolution, bool IsActive);

public sealed record TechnicalRecordRequest(string? ReproductionSteps, string? InvestigationNotes, string? RootCause,
    string? PermanentFix, string? Release);

public sealed record TechnicalStatusRequest(string? Status);

public sealed record TechnicalQuestionRequest(string? Question);

public sealed record TechnicalResolveRequest(string? Resolution);

public sealed record TechnicalLinkRequest(string? Ticket);

public static class TechnicalAuditActions
{
    public const string View = "technical.view";
    public const string Record = "technical.record";
    public const string RequestInfo = "technical.request-info";
}

/// <summary>
/// The technical team's workspace (Technical, Support, Admin and Platform Owner). It never shows customer records:
/// no requester, practice name, email or phone, only the organisation number, and every piece of text the customer wrote
/// goes through <see cref="Sanitiser"/>. Technical staff never write to the customer: questions go to Support as an
/// internal note. Status changes, notes and resolving go through <see cref="SupportDesk"/>, so the SLA clock and what
/// Kavanii is told follow the desk's own rules. Everything is audited (never the words written).
/// </summary>
public static class TechnicalEndpoints
{
    public const int MaxQuestion = 5_000;
    public const int MaxResolution = 20_000;
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(14);

    /// <summary>Views in the order the workspace shows them.</summary>
    public static readonly (string Key, string Label)[] Views =
    [
        ("mine", "My assigned"),
        ("unassigned", "Unassigned"),
        ("critical", "Critical incidents"),
        ("overdue", "Overdue"),
        ("investigate", "Needs investigation"),
        ("pending-customer", "Pending customer"),
        ("defects", "Defects"),
        ("features", "Feature requests"),
        ("release", "Release-related"),
        ("recent", "Recently resolved"),
    ];

    /// <summary>Statuses technical staff set directly. Pending customer goes through "Ask Support for customer info".</summary>
    public static readonly string[] TechnicalStatuses =
        [TicketStatuses.InProgress, TicketStatuses.PendingTechnical, TicketStatuses.PendingThirdParty];

    public static void MapTechnicalEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/technical").WithTags("Technical workspace").RequireAuthorization(Policies.Staff)
            .AddEndpointFilter(async (context, next) => CanUse(context.HttpContext.User)
                ? await next(context)
                : Problem(StatusCodes.Status403Forbidden, "The technical workspace is for Technical, Support and Admin staff."));
        g.MapGet("/views", ViewCounts);
        g.MapGet("/tickets", Tickets);
        g.MapGet("/tickets/{id:guid}", Ticket);
        g.MapPut("/tickets/{id:guid}/record", SaveRecord);
        g.MapPost("/tickets/{id:guid}/status", SetStatus);
        g.MapPost("/tickets/{id:guid}/request-info", RequestInfo);
        g.MapPost("/tickets/{id:guid}/resolve", Resolve);
        g.MapPost("/tickets/{id:guid}/work-items", AddWorkItem);
        g.MapPost("/tickets/{id:guid}/links", AddLink);
    }

    /// <summary>A small inline rule rather than another policy: Technical, Support, Admin and Platform Owner.</summary>
    public static bool CanUse(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Role)?.Value is
        nameof(StaffRole.Technical) or nameof(StaffRole.Support) or nameof(StaffRole.Admin) or nameof(StaffRole.PlatformOwner);

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ---------- Views ----------

    private static IQueryable<SupportTicket>? Filter(BackOfficeDbContext db, string view, Guid me, DateTime now)
    {
        var q = db.SupportTickets.AsNoTracking();
        var items = db.Set<TicketWorkItem>();
        var records = db.Set<TechnicalRecord>();
        string[] closed = [TicketStatuses.Closed, TicketStatuses.Duplicate];
        string[] defect = ["problem", "defect"];
        var recentSince = now - RecentWindow;
        return view switch
        {
            "mine" => q.Where(t => t.AssigneeId == me && TicketStatuses.Active.Contains(t.Status)),
            "unassigned" => q.Where(t => t.AssigneeId == null && TicketStatuses.Active.Contains(t.Status)),
            "critical" => q.Where(t => t.Severity == TicketSeverities.S1 && TicketStatuses.Active.Contains(t.Status)),
            "overdue" => q.Where(t => TicketStatuses.SlaRunning.Contains(t.Status) && t.SlaPausedUtc == null &&
                                      t.SlaResolveDueUtc != null && t.SlaResolveDueUtc < now),
            "investigate" => q.Where(t => TicketStatuses.Active.Contains(t.Status) &&
                                          (t.Status == TicketStatuses.PendingTechnical ||
                                           (t.Tags != null && ("," + t.Tags + ",").Contains(",investigate,")))),
            "pending-customer" => q.Where(t => t.Status == TicketStatuses.PendingCustomer || t.Status == TicketStatuses.Pending),
            "defects" => q.Where(t => !closed.Contains(t.Status) &&
                                      ((t.DeskCategory != null && defect.Contains(t.DeskCategory)) ||
                                       (t.Classification != null && defect.Contains(t.Classification)) ||
                                       items.Any(w => w.TicketId == t.Id))),
            "features" => q.Where(t => !closed.Contains(t.Status) && t.Classification == "feature"),
            "release" => q.Where(t => !closed.Contains(t.Status) &&
                                      (items.Any(w => w.TicketId == t.Id && w.Release != null) ||
                                       records.Any(r => r.TicketId == t.Id && r.Release != null))),
            "recent" => q.Where(t => (t.Status == TicketStatuses.Resolved || t.Status == TicketStatuses.CustomerConfirmation ||
                                      t.Status == TicketStatuses.Closed || t.Status == TicketStatuses.Solved) &&
                                     (t.ResolvedUtc ?? t.ClosedUtc ?? t.SolvedUtc) >= recentSince),
            _ => null,
        };
    }

    private static async Task<IResult> ViewCounts(ClaimsPrincipal user, SupportDesk desk, CancellationToken ct)
    {
        var me = Me(user).Id;
        var now = desk.Now;
        var items = new List<TechnicalViewDto>();
        foreach (var (key, label) in Views)
            items.Add(new TechnicalViewDto(key, label, await Filter(desk.Db, key, me, now)!.CountAsync(ct)));
        return Results.Ok(new { items });
    }

    private static async Task<Dictionary<Guid, string>> OrgNumbersAsync(BackOfficeDbContext db, IEnumerable<Guid?> practiceIds,
        CancellationToken ct)
    {
        var ids = practiceIds.Where(p => p is not null).Select(p => p!.Value).Distinct().ToList();
        if (ids.Count == 0) return [];
        return (await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.PracticeId) && a.OrgNumber != null)
                .Select(a => new { a.PracticeId, a.OrgNumber }).ToListAsync(ct))
            .ToDictionary(a => a.PracticeId, a => OrgNumbers.Format(a.OrgNumber));
    }

    private static string? OrgOf(Dictionary<Guid, string> orgs, Guid? practiceId) =>
        practiceId is { } p && orgs.TryGetValue(p, out var o) ? o : null;

    private static async Task<IResult> Tickets(ClaimsPrincipal user, SupportDesk desk, string? view, string? search,
        CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var key = string.IsNullOrWhiteSpace(view) ? "mine" : view.Trim().ToLowerInvariant();
        var query = Filter(db, key, Me(user).Id, now);
        if (query is null) return Bad("Choose a view from the list.");
        if (Blank(search) is { } term)
        {
            var upper = term.ToUpperInvariant();
            var lower = term.ToLowerInvariant();
            var legacy = TicketNumbers.Parse(term) ?? -1;
            query = query.Where(t => (t.Reference != null && t.Reference.Contains(upper)) ||
                                     (t.Reference == null && t.Number == legacy) || t.Subject.ToLower().Contains(lower));
        }
        var rows = await query.OrderBy(t => t.Severity).ThenByDescending(t => t.UpdatedUtc).Take(200).ToListAsync(ct);
        var orgs = await OrgNumbersAsync(db, rows.Select(r => r.PracticeId), ct);
        var assignees = rows.Where(r => r.AssigneeId != null).Select(r => r.AssigneeId!.Value).Distinct().ToList();
        var names = await db.StaffUsers.AsNoTracking().Where(s => assignees.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var items = rows.Select(t => new TechnicalRowDto(t.Id, t.NumberText, Sanitiser.Clean(t.Subject), t.Severity, t.Status,
            Sanitiser.CleanOrNull(t.Module), OrgOf(orgs, t.PracticeId),
            t.AssigneeId is { } a && names.TryGetValue(a, out var n) ? n : null, SlaEngine.View(t, now), t.UpdatedUtc)).ToList();
        return Results.Ok(new { view = key, items });
    }

    // ---------- Ticket ----------

    private static async Task<IResult> Ticket(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        await audit.WriteStaffAsync(user, TechnicalAuditActions.View, Target(t), AuditStatus.Success,
            "Opened the sanitised ticket in the technical workspace.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    public static async Task<TechnicalDetailDto> DetailAsync(SupportDesk desk, SupportTicket t, CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var messages = await db.SupportMessages.AsNoTracking().Where(m => m.TicketId == t.Id).OrderBy(m => m.Id).ToListAsync(ct);
        var files = (await db.SupportAttachments.AsNoTracking().Where(a => a.TicketId == t.Id).Select(a => a.MessageId)
            .ToListAsync(ct)).GroupBy(m => m).ToDictionary(g => g.Key, g => g.Count());
        var owner = t.AssigneeId is { } ownerId
            ? await db.StaffUsers.AsNoTracking().Where(s => s.Id == ownerId).Select(s => new { s.Name, s.Role, s.IsActive })
                .FirstOrDefaultAsync(ct)
            : null;
        var orgs = await OrgNumbersAsync(db, [t.PracticeId], ct);
        var policy = await desk.Sla.PolicyAsync(t.Severity, await desk.Sla.PlanOfAsync(t, ct), ct);
        var record = await db.Set<TechnicalRecord>().AsNoTracking().FirstOrDefaultAsync(r => r.TicketId == t.Id, ct);
        var categoryName = t.DeskCategory is null ? null : await db.Set<SupportCategory>().AsNoTracking()
            .Where(c => c.Key == t.DeskCategory).Select(c => c.Name).FirstOrDefaultAsync(ct);

        var links = await db.Set<TicketLink>().AsNoTracking().Where(l => l.TicketId == t.Id || l.RelatedTicketId == t.Id)
            .OrderBy(l => l.CreatedUtc).ToListAsync(ct);
        var otherIds = links.Select(l => l.TicketId == t.Id ? l.RelatedTicketId : l.TicketId).ToList();
        var others = await db.SupportTickets.AsNoTracking().Where(x => otherIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
        var linkDtos = links.Select(l => (Link: l, Other: others.GetValueOrDefault(l.TicketId == t.Id ? l.RelatedTicketId : l.TicketId)))
            .Where(p => p.Other is not null)
            .Select(p => new TechnicalLinkDto(p.Link.Id, p.Link.Kind, p.Other!.Id, p.Other.NumberText,
                Sanitiser.Clean(p.Other.Subject), p.Other.Status)).ToList();
        var workItems = (await db.Set<TicketWorkItem>().AsNoTracking().Where(w => w.TicketId == t.Id)
                .OrderBy(w => w.CreatedUtc).ToListAsync(ct))
            .Select(w => new WorkItemDto(w.Id, w.Ref, w.Title, w.Url, w.Status, w.Release, w.UpdatedUtc)).ToList();

        return new TechnicalDetailDto(t.Id, t.NumberText, Sanitiser.Clean(t.Subject), t.Severity, t.Status, t.Priority,
            t.Classification, t.DeskCategory, categoryName, SupportText.SplitList(t.Tags), OrgOf(orgs, t.PracticeId),
            owner?.Name, owner is { Role: StaffRole.Support, IsActive: true }, t.AssignedTeam, t.CreatedUtc, t.UpdatedUtc,
            t.ResolvedUtc, SlaEngine.View(t, now, policy is null ? null : SlaEngine.Describe(policy)),
            new TechnicalDiagnosticsDto(Sanitiser.CleanOrNull(t.Module), Sanitiser.CleanOrNull(t.AppVersion), t.Environment,
                Sanitiser.CleanOrNull(t.Browser), Sanitiser.CleanOrNull(t.Route), Sanitiser.CleanOrNull(t.ProductName), t.Source),
            messages.Select(m => new TechnicalMessageDto(m.Id, m.Visibility, m.From, AuthorOf(m), Sanitiser.Clean(m.Text),
                m.CreatedUtc, files.GetValueOrDefault(m.Id))).ToList(),
            linkDtos, workItems,
            new TechnicalRecordDto(record?.ReproductionSteps, record?.InvestigationNotes, record?.RootCause,
                record?.PermanentFix, record?.Release, record?.UpdatedBy, record?.UpdatedUtc),
            Sanitiser.CleanOrNull(t.Resolution), TicketStatuses.IsActive(t.Status));
    }

    /// <summary>Never the customer's name: staff by name, the customer as "Customer".</summary>
    private static string AuthorOf(SupportMessage m) => m.From switch
    {
        MessageFrom.Support => string.IsNullOrWhiteSpace(m.AuthorName) ? "Kavanii support" : m.AuthorName,
        MessageFrom.System => "System",
        _ => "Customer",
    };

    // ---------- Technical record ----------

    private static async Task<IResult> SaveRecord(Guid id, TechnicalRecordRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var steps = Blank(request?.ReproductionSteps);
        var notes = Blank(request?.InvestigationNotes);
        var cause = Blank(request?.RootCause);
        var fix = Blank(request?.PermanentFix);
        var release = Blank(request?.Release);
        if (new[] { steps, notes, cause, fix }.Any(v => v is { Length: > TechnicalLimits.Text }))
            return Bad("Each section can be up to 10,000 characters.");
        if (release is { Length: > TechnicalLimits.Release }) return Bad("The release can be up to 40 characters.");

        var now = desk.Now;
        var record = await db.Set<TechnicalRecord>().FirstOrDefaultAsync(r => r.TicketId == id, ct);
        if (record is null)
        {
            record = new TechnicalRecord { TicketId = id };
            db.Set<TechnicalRecord>().Add(record);
        }
        (record.ReproductionSteps, record.InvestigationNotes, record.RootCause, record.PermanentFix, record.Release) =
            (steps, notes, cause, fix, release);
        (record.UpdatedBy, record.UpdatedUtc) = (Me(user).Name, now);
        t.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        var filled = new[] { ("reproduction steps", steps), ("investigation notes", notes), ("root cause", cause),
            ("permanent fix", fix), ("release", release) }.Where(p => p.Item2 is not null).Select(p => p.Item1).ToList();
        await audit.WriteStaffAsync(user, TechnicalAuditActions.Record, Target(t), AuditStatus.Success,
            filled.Count == 0 ? "Technical record cleared." : $"Technical record saved ({string.Join(", ", filled)}).");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    // ---------- Status, questions for Support, resolving ----------

    private static async Task<IResult> SetStatus(Guid id, TechnicalStatusRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var status = TicketStatuses.Read(request?.Status);
        if (status == TicketStatuses.PendingCustomer)
            return Bad("Use Ask Support for customer info: Support asks the customer, the technical team doesn't.");
        if (status == TicketStatuses.Resolved) return Bad("Use Resolve, which needs the root cause and permanent fix.");
        if (status is null || !TechnicalStatuses.Contains(status))
            return Bad("Choose In progress, Pending technical team or Pending third party.");
        if (!TicketStatuses.IsActive(t.Status))
            return Problem(StatusCodes.Status409Conflict, "This ticket is finished. Support can reopen it.");
        var before = t.Status;
        if (await desk.SetStatusAsync(t, status, ct))
            await audit.WriteStaffAsync(user, SupportAuditActions.Status, Target(t), AuditStatus.Success,
                $"Status changed from {TicketStatuses.Label(before)} to {TicketStatuses.Label(status)} (technical workspace).");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    /// <summary>
    /// The technical team never writes to the customer. The question becomes an internal note for Support to send; when a
    /// Support person owns the ticket it also moves to Pending customer (they'll ask), otherwise the status stays.
    /// </summary>
    private static async Task<IResult> RequestInfo(Guid id, TechnicalQuestionRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var question = Blank(request?.Question);
        if (question is null) return Bad("Write what you need from the customer.");
        if (question.Length > MaxQuestion) return Bad("A question can be up to 5,000 characters.");
        if (!TicketStatuses.IsActive(t.Status))
            return Problem(StatusCodes.Status409Conflict, "This ticket is finished. Support can reopen it.");

        var ownerIsSupport = t.AssigneeId is { } ownerId &&
                             await db.StaffUsers.AsNoTracking().AnyAsync(s => s.Id == ownerId && s.IsActive &&
                                                                              s.Role == StaffRole.Support, ct);
        var newStatus = ownerIsSupport && t.Status != TicketStatuses.PendingCustomer ? TicketStatuses.PendingCustomer : null;
        var text = "Technical team needs more information from the customer. Support, please ask:\n\n" + question;
        await desk.AddAgentMessageAsync(t, Me(user), text, isInternal: true, newStatus, ct);
        await audit.WriteStaffAsync(user, TechnicalAuditActions.RequestInfo, Target(t), AuditStatus.Success,
            "Asked Support for customer information (internal note)" +
            (newStatus is null ? "; no Support owner, so the status stayed." : "; status set to Pending customer."));
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    /// <summary>Resolves the ticket once the root cause and permanent fix are recorded, or a resolution is written.</summary>
    private static async Task<IResult> Resolve(Guid id, TechnicalResolveRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (!TicketStatuses.IsActive(t.Status))
            return Problem(StatusCodes.Status409Conflict, "This ticket is already resolved or closed.");
        var given = Blank(request?.Resolution);
        if (given is { Length: > MaxResolution }) return Bad("A resolution can be up to 20,000 characters.");
        var record = await db.Set<TechnicalRecord>().AsNoTracking().FirstOrDefaultAsync(r => r.TicketId == id, ct);
        var hasFix = Blank(record?.RootCause) is not null && Blank(record?.PermanentFix) is not null;
        if (!hasFix && given is null && Blank(t.Resolution) is null)
            return Bad("Record the root cause and the permanent fix (or write a resolution) before resolving.");

        var me = Me(user);
        var now = desk.Now;
        var resolutionSaved = false;
        if (given is not null || Blank(t.Resolution) is null)
        {
            var text = given ?? $"Root cause: {record!.RootCause}\n\nPermanent fix: {record.PermanentFix}" +
                (record.Release is null ? "" : $"\n\nRelease: {record.Release}");
            t.Resolution = text.Length <= MaxResolution ? text : text[..MaxResolution];
            (t.ResolutionBy, t.ResolutionUtc) = (me.Name, now);
            resolutionSaved = true;
        }
        var before = t.Status;
        await desk.SetStatusAsync(t, TicketStatuses.Resolved, ct);
        if (resolutionSaved)
            await audit.WriteStaffAsync(user, SupportAuditActions.Resolution, Target(t), AuditStatus.Success,
                "Resolution saved (technical workspace).");
        await audit.WriteStaffAsync(user, SupportAuditActions.Status, Target(t), AuditStatus.Success,
            $"Status changed from {TicketStatuses.Label(before)} to {TicketStatuses.Label(TicketStatuses.Resolved)} (technical workspace).");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    // ---------- Work items and related tickets ----------

    // Same rules as SupportServiceDeskEndpoints.CheckWorkItem / AddWorkItem / AddLink (private there).
    private static async Task<IResult> AddWorkItem(Guid id, WorkItemRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var reference = (request?.Ref ?? "").Trim().ToUpperInvariant();
        var title = Blank(request?.Title);
        var url = Blank(request?.Url);
        var status = Blank(request?.Status);
        var release = Blank(request?.Release);
        if (reference.Length is 0 or > 40) return Bad("Enter the work item's reference, for example DEV-1182.");
        if (title is { Length: > 200 } || url is { Length: > 500 } || status is { Length: > 40 } || release is { Length: > 40 })
            return Bad("Keep the title to 200 characters, the link to 500, and the status and release to 40.");
        if (url is not null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"))
            return Bad("The link must be a web address (https://...).");
        if (await db.Set<TicketWorkItem>().AnyAsync(w => w.TicketId == id && w.Ref == reference, ct))
            return Problem(StatusCodes.Status409Conflict, $"{reference} is already linked to this ticket.");
        var now = desk.Now;
        db.Set<TicketWorkItem>().Add(new TicketWorkItem
        {
            TicketId = id, Ref = reference, Title = title, Url = url, Status = status, Release = release, CreatedUtc = now,
            UpdatedUtc = now,
        });
        t.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.WorkItem, Target(t), AuditStatus.Success,
            $"Linked {reference} (technical workspace).");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> AddLink(Guid id, TechnicalLinkRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var text = Blank(request?.Ticket);
        SupportTicket? other = null;
        if (text is not null)
            other = Guid.TryParse(text, out var asId)
                ? await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == asId, ct)
                : await EmailInboundEndpoints.FindByReferenceAsync(db, text, ct);
        if (other is null) return Bad("Enter the number of the related ticket, for example KAV-2026-000123.");
        if (other.Id == t.Id) return Bad("A ticket can't be related to itself.");
        if (await db.Set<TicketLink>().AnyAsync(l => (l.TicketId == t.Id && l.RelatedTicketId == other.Id) ||
                                                    (l.TicketId == other.Id && l.RelatedTicketId == t.Id), ct))
            return Problem(StatusCodes.Status409Conflict, "Those tickets are already linked.");
        db.Set<TicketLink>().Add(new TicketLink
        {
            TicketId = t.Id, RelatedTicketId = other.Id, Kind = TicketLinkKinds.Related, CreatedBy = Me(user).Name,
            CreatedUtc = desk.Now,
        });
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Link, Target(t), AuditStatus.Success,
            $"Linked to {other.NumberText} as related (technical workspace).");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }
}
