using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using static Kavanii.BackOffice.Api.Support.SupportStaffEndpoints;

namespace Kavanii.BackOffice.Api.Support;

// ---------- Shapes ----------

public sealed record AssignmentDecisionDto(long Id, string Kind, Guid? RuleId, string? RuleName, Guid? ChosenStaffId,
    string? ChosenName, string? Team, string Reason, string? Candidates, DateTime CreatedUtc);

public sealed record AssignmentRuleDto(Guid Id, int Order, string Name, string? Severity, string? Category, string? Module,
    string? PlanCode, string? Source, string Action, string? Team, string? Skill, Guid? StaffId, string? StaffName,
    string Method, bool IsActive, DateTime UpdatedUtc);

public sealed record AssignmentRuleRequest(string? Name, string? Severity, string? Category, string? Module, string? PlanCode,
    string? Source, string? Action, string? Team, string? Skill, Guid? StaffId, string? Method, bool? IsActive);

public sealed record RuleOrderRequest(List<Guid>? Ids);

public sealed record TeamMemberDto(Guid StaffId, string Name, string Role, string? Team, bool IsTeamLead, int? MaxOpenTickets,
    DateTime? OnLeaveUntilUtc, bool OnLeave, IReadOnlyList<string> Skills, int OpenTickets);

public sealed record TeamMemberRequest(List<string>? Skills, DateTime? OnLeaveUntilUtc, int? MaxOpenTickets, string? Team,
    bool? IsTeamLead);

public sealed record SlaPolicyDto(Guid Id, string Severity, string? PlanCode, int RespondMinutes, int ResolveMinutes,
    bool BusinessHoursOnly, DateTime UpdatedUtc);

public sealed record SlaPolicyRequest(string? Severity, string? PlanCode, int? RespondMinutes, int? ResolveMinutes,
    bool? BusinessHoursOnly);

public sealed record CategoryDto(Guid Id, string Key, string Name, string? Keywords, int Order, bool IsActive);

public sealed record CategoryRequest(string? Name, string? Keywords, int? Order, bool? IsActive);

public sealed record EscalateRequest(string? Note);

public sealed record DuplicateRequest(string? Of);

public sealed record LinkRequest(string? Ticket, string? Kind);

public sealed record WorkItemRequest(string? Ref, string? Title, string? Url, string? Status, string? Release);

public sealed record TriageRequest(string? Action);

public sealed record CsatRequest(int? Score, string? Comment);

/// <summary>
/// The phase 2 service desk: escalation, duplicates, related tickets, development work items, the triage suggestion and
/// CSAT on a ticket (Support and Admin), and the admin tabs: assignment rules, team, SLA targets and categories (Support
/// and Billing can look; Admins and Platform Owners change them). Every change is audited.
/// </summary>
public static partial class SupportServiceDeskEndpoints
{
    public static void MapSupportServiceDeskEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.SupportView);
        view.MapGet("/assignment-rules", Rules);
        view.MapGet("/team", Team);
        view.MapGet("/sla-policies", SlaPolicies);
        view.MapGet("/categories", Categories);

        var act = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.Support);
        act.MapPost("/tickets/{id:guid}/escalate", Escalate);
        act.MapPost("/tickets/{id:guid}/duplicate", MarkDuplicate);
        act.MapPost("/tickets/{id:guid}/links", AddLink);
        act.MapDelete("/tickets/{id:guid}/links/{linkId:guid}", RemoveLink);
        act.MapPost("/tickets/{id:guid}/work-items", AddWorkItem);
        act.MapPut("/tickets/{id:guid}/work-items/{itemId:guid}", UpdateWorkItem);
        act.MapDelete("/tickets/{id:guid}/work-items/{itemId:guid}", RemoveWorkItem);
        act.MapPost("/tickets/{id:guid}/triage", Triage);
        act.MapPost("/tickets/{id:guid}/csat", Csat);

        var admin = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Perms.Policy(Perms.DeskSettingsEdit));
        admin.MapPost("/assignment-rules", CreateRule);
        admin.MapPut("/assignment-rules/{id:guid}", UpdateRule);
        admin.MapPost("/assignment-rules/order", OrderRules);
        admin.MapPut("/team/{staffId:guid}", SaveMember);
        admin.MapPost("/sla-policies", CreateSla);
        admin.MapPut("/sla-policies/{id:guid}", UpdateSla);
        admin.MapDelete("/sla-policies/{id:guid}", DeleteSla);
        admin.MapPost("/categories", CreateCategory);
        admin.MapPut("/categories/{id:guid}", UpdateCategory);
    }

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static string? Clean(string? value, int max, out bool tooLong)
    {
        var v = (value ?? "").Trim();
        tooLong = v.Length > max;
        return v.Length == 0 ? null : v;
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9 _\-]{0,39}$")]
    private static partial Regex SkillShape();

    // ---------- Ticket actions ----------

    private static async Task<IResult> Escalate(Guid id, EscalateRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (!TicketStatuses.IsActive(t.Status)) return Problem(StatusCodes.Status409Conflict, "Reopen the ticket before escalating it.");
        var note = (request?.Note ?? "").Trim();
        if (note.Length > 2000) return Bad("A note can be up to 2,000 characters.");
        var outcome = await desk.EscalateAsync(t, Me(user), note, ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.Escalate, Target(t), AuditStatus.Success,
            outcome.StaffId is null ? "Escalated; no team lead was available." : $"Escalated to {outcome.StaffName}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<SupportTicket?> FindAsync(BackOfficeDbContext db, string? reference, CancellationToken ct)
    {
        var text = (reference ?? "").Trim();
        if (text.Length == 0) return null;
        if (Guid.TryParse(text, out var asId)) return await db.SupportTickets.FirstOrDefaultAsync(t => t.Id == asId, ct);
        return await EmailInboundEndpoints.FindByReferenceAsync(db, text, ct);
    }

    private static async Task<IResult> MarkDuplicate(Guid id, DuplicateRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var original = await FindAsync(db, request?.Of, ct);
        if (original is null) return Bad("Enter the number of the ticket this duplicates, for example KAV-2026-000123.");
        if (original.Id == t.Id) return Bad("A ticket can't duplicate itself.");
        if (original.DuplicateOfId == t.Id) return Bad($"{original.NumberText} is already a duplicate of this ticket.");
        await desk.MarkDuplicateAsync(t, original, Me(user), ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.Duplicate, Target(t), AuditStatus.Success,
            $"Marked as a duplicate of {original.NumberText}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> AddLink(Guid id, LinkRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var other = await FindAsync(db, request?.Ticket, ct);
        if (other is null) return Bad("Enter the number of the related ticket, for example KAV-2026-000123.");
        if (other.Id == t.Id) return Bad("A ticket can't be related to itself.");
        var kind = (request?.Kind ?? TicketLinkKinds.Related).Trim().ToLowerInvariant();
        if (kind != TicketLinkKinds.Related) return Bad("Use Mark duplicate to mark a duplicate.");
        if (await db.Set<TicketLink>().AnyAsync(l => (l.TicketId == t.Id && l.RelatedTicketId == other.Id) ||
                                                    (l.TicketId == other.Id && l.RelatedTicketId == t.Id), ct))
            return Problem(StatusCodes.Status409Conflict, "Those tickets are already linked.");
        db.Set<TicketLink>().Add(new TicketLink
        {
            TicketId = t.Id, RelatedTicketId = other.Id, Kind = kind, CreatedBy = Me(user).Name, CreatedUtc = desk.Now,
        });
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Link, Target(t), AuditStatus.Success,
            $"Linked to {other.NumberText} as related.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> RemoveLink(Guid id, Guid linkId, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var link = await db.Set<TicketLink>().FirstOrDefaultAsync(l => l.Id == linkId && (l.TicketId == id || l.RelatedTicketId == id), ct);
        if (link is null) return Problem(StatusCodes.Status404NotFound, "That link wasn't found.");
        if (link.Kind == TicketLinkKinds.Duplicate)
            return Problem(StatusCodes.Status409Conflict, "Change the status of the duplicate instead of removing the link.");
        db.Set<TicketLink>().Remove(link);
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Link, Target(t), AuditStatus.Success, "Removed a related ticket.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static IResult? CheckWorkItem(WorkItemRequest? r, out string reference, out string? title, out string? url,
        out string? status, out string? release)
    {
        reference = (r?.Ref ?? "").Trim().ToUpperInvariant();
        title = Clean(r?.Title, 200, out var longTitle);
        url = Clean(r?.Url, 500, out var longUrl);
        status = Clean(r?.Status, 40, out var longStatus);
        release = Clean(r?.Release, 40, out var longRelease);
        if (reference.Length is 0 or > 40) return Bad("Enter the work item's reference, for example DEV-1182.");
        if (longTitle || longUrl || longStatus || longRelease)
            return Bad("Keep the title to 200 characters, the link to 500, and the status and release to 40.");
        if (url is not null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"))
            return Bad("The link must be a web address (https://...).");
        return null;
    }

    private static async Task<IResult> AddWorkItem(Guid id, WorkItemRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (CheckWorkItem(request, out var reference, out var title, out var url, out var status, out var release) is { } bad)
            return bad;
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
        await audit.WriteStaffAsync(user, SupportAuditActions.WorkItem, Target(t), AuditStatus.Success, $"Linked {reference}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> UpdateWorkItem(Guid id, Guid itemId, WorkItemRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var item = await db.Set<TicketWorkItem>().FirstOrDefaultAsync(w => w.Id == itemId && w.TicketId == id, ct);
        if (item is null) return Problem(StatusCodes.Status404NotFound, "That work item wasn't found.");
        if (CheckWorkItem(request, out var reference, out var title, out var url, out var status, out var release) is { } bad)
            return bad;
        (item.Ref, item.Title, item.Url, item.Status, item.Release, item.UpdatedUtc) = (reference, title, url, status, release, desk.Now);
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.WorkItem, Target(t), AuditStatus.Success,
            $"Updated {reference}{(status is null ? "" : $" ({status})")}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> RemoveWorkItem(Guid id, Guid itemId, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var item = await db.Set<TicketWorkItem>().FirstOrDefaultAsync(w => w.Id == itemId && w.TicketId == id, ct);
        if (item is null) return Problem(StatusCodes.Status404NotFound, "That work item wasn't found.");
        db.Set<TicketWorkItem>().Remove(item);
        t.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.WorkItem, Target(t), AuditStatus.Success, $"Removed {item.Ref}.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    /// <summary>
    /// accept: takes the suggested category, severity and priority (new SLA targets), and the suggested owner when nobody
    /// has it yet. dismiss: hides the suggestion.
    /// </summary>
    private static async Task<IResult> Triage(Guid id, TriageRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var action = (request?.Action ?? "").Trim().ToLowerInvariant();
        if (action is not ("accept" or "dismiss")) return Bad("Choose accept or dismiss.");
        var now = desk.Now;
        string detail;
        if (action == "accept")
        {
            var s = await SuggestionAsync(desk, t, ct);
            if (s is null) return Problem(StatusCodes.Status409Conflict, "There's no suggestion for this ticket now.");
            var severityChanged = t.Severity != s.Severity;
            (t.DeskCategory, t.Severity, t.Priority) = (s.Category, s.Severity, s.Priority);
            if (severityChanged) await desk.Sla.ComputeAsync(t, ct);
            detail = $"Accepted the suggestion: {s.CategoryName}, {TicketSeverities.Label(s.Severity)}, {s.Priority} priority";
            if (t.AssigneeId is null && s.AssigneeId is { } assignee)
            {
                SupportDesk.SetAssignee(t, assignee, s.Team);
                desk.Assignment.Record(t, new AssignmentOutcome(assignee, s.AssigneeName, s.Team, null, null,
                    $"Suggested owner accepted by {Me(user).Name}.", ""), AssignmentKinds.Manual);
                detail += $", owner {s.AssigneeName}";
            }
            detail += ".";
        }
        else detail = "Dismissed the suggestion.";
        t.TriageReviewedUtc = now;
        t.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Triage, Target(t), AuditStatus.Success, detail);
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    /// <summary>Records a rating the customer gave another way (for example on the phone). Solved or closed tickets only.</summary>
    private static async Task<IResult> Csat(Guid id, CsatRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (request?.Score is not (>= 1 and <= 5)) return Bad("Choose a score from 1 to 5.");
        var comment = (request.Comment ?? "").Trim();
        if (comment.Length > 1000) return Bad("The comment can be up to 1,000 characters.");
        if (!TicketStatuses.IsSolved(t.Status) && !TicketStatuses.IsClosed(t.Status))
            return Problem(StatusCodes.Status409Conflict, "A ticket can be rated once it's resolved or closed.");
        t.CsatScore = request.Score;
        t.CsatComment = comment.Length == 0 ? null : comment;
        t.CsatUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.Csat, Target(t), AuditStatus.Success,
            $"Recorded a customer rating of {request.Score} out of 5.");
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    // ---------- Assignment rules ----------

    private static async Task<IResult> Rules(BackOfficeDbContext db, CancellationToken ct)
    {
        var rules = await db.Set<AssignmentRule>().AsNoTracking().OrderBy(r => r.Order).ThenBy(r => r.Name).ToListAsync(ct);
        var names = await db.StaffUsers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var items = rules.Select(r => new AssignmentRuleDto(r.Id, r.Order, r.Name, r.Severity, r.Category, r.Module, r.PlanCode,
            r.Source, r.Action, r.Team, r.Skill, r.StaffId, r.StaffId is { } s && names.TryGetValue(s, out var n) ? n : null,
            r.Method, r.IsActive, r.UpdatedUtc)).ToList();
        return Results.Ok(new { items });
    }

    private static async Task<IResult?> ApplyRuleAsync(AssignmentRule rule, AssignmentRuleRequest? r, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var name = (r?.Name ?? "").Trim();
        if (name.Length is 0 or > 100) return Bad("Give the rule a name of up to 100 characters.");
        string? Opt(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        var severity = Opt(r?.Severity)?.ToLowerInvariant();
        if (severity is not null && !TicketSeverities.IsValid(severity)) return Bad("Severity must be S1, S2, S3 or S4, or any.");
        var category = Opt(r?.Category)?.ToLowerInvariant();
        if (category is not null && !await db.Set<SupportCategory>().AnyAsync(c => c.Key == category, ct))
            return Bad("Choose a category from the list, or any.");
        var source = Opt(r?.Source)?.ToLowerInvariant();
        if (source is not null && !TicketSources.All.Contains(source)) return Bad("Source must be kavanii, chat, email, zoho-import or web-chat, or any.");
        var module = Opt(r?.Module);
        var plan = Opt(r?.PlanCode)?.ToUpperInvariant();
        var team = Opt(r?.Team);
        var skill = Opt(r?.Skill)?.ToLowerInvariant();
        if ((module?.Length ?? 0) > 60 || (plan?.Length ?? 0) > 40 || (team?.Length ?? 0) > 60 || (skill?.Length ?? 0) > 40)
            return Bad("Keep the module and team to 60 characters, the plan and skill to 40.");
        var action = (Opt(r?.Action) ?? AssignmentActions.Team).ToLowerInvariant();
        if (!AssignmentActions.All.Contains(action)) return Bad("The action must be team, person or previous-owner.");
        var method = (Opt(r?.Method) ?? AssignmentMethods.SkillWorkload).ToLowerInvariant();
        if (!AssignmentMethods.All.Contains(method))
            return Bad("The method must be round-robin, skill-workload, ownership or lead-on-duty.");
        Guid? staffId = null;
        if (action == AssignmentActions.Person)
        {
            staffId = r?.StaffId;
            var staff = staffId is null ? null : await db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
            if (staff is null || !staff.IsActive || !TicketOwners.CanOwn(staff))
                return Bad(TicketOwners.Rule);
        }
        (rule.Name, rule.Severity, rule.Category, rule.Module, rule.PlanCode, rule.Source) = (name, severity, category, module, plan, source);
        (rule.Action, rule.Team, rule.Skill, rule.StaffId, rule.Method) = (action, team, skill, staffId, method);
        if (r?.IsActive is { } active) rule.IsActive = active;
        return null;
    }

    private static async Task<IResult> CreateRule(AssignmentRuleRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var rule = new AssignmentRule { UpdatedUtc = desk.Now };
        if (await ApplyRuleAsync(rule, request, db, ct) is { } bad) return bad;
        rule.Order = (await db.Set<AssignmentRule>().MaxAsync(r => (int?)r.Order, ct) ?? 0) + 10;
        db.Set<AssignmentRule>().Add(rule);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.RuleSave, $"Assignment rule {rule.Name}", AuditStatus.Success,
            rule.IsActive ? "Created." : "Created, turned off.");
        return await Rules(db, ct);
    }

    private static async Task<IResult> UpdateRule(Guid id, AssignmentRuleRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var rule = await db.Set<AssignmentRule>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return Problem(StatusCodes.Status404NotFound, "That rule wasn't found.");
        if (await ApplyRuleAsync(rule, request, db, ct) is { } bad) return bad;
        rule.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.RuleSave, $"Assignment rule {rule.Name}", AuditStatus.Success,
            rule.IsActive ? "Updated." : "Updated; turned off.");
        return await Rules(db, ct);
    }

    private static async Task<IResult> OrderRules(RuleOrderRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var rules = await db.Set<AssignmentRule>().ToListAsync(ct);
        var ids = request?.Ids ?? [];
        if (ids.Count != rules.Count || ids.Distinct().Count() != ids.Count || rules.Any(r => !ids.Contains(r.Id)))
            return Bad("Send every rule once, in the new order.");
        for (var i = 0; i < ids.Count; i++)
        {
            var rule = rules.First(r => r.Id == ids[i]);
            rule.Order = (i + 1) * 10;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.RuleSave, "Assignment rules", AuditStatus.Success, "Reordered.");
        return await Rules(db, ct);
    }

    // ---------- Team ----------

    private static async Task<IResult> Team(SupportDesk desk, CancellationToken ct)
    {
        var db = desk.Db;
        var agents = await desk.Assignment.AgentsAsync(ct);
        var roles = await db.StaffUsers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Role.ToString(), ct);
        var now = desk.Now;
        var items = agents.Select(a => new TeamMemberDto(a.Id, a.Name, roles.GetValueOrDefault(a.Id, ""), a.Team, a.IsTeamLead,
            a.Max, a.OnLeaveUntilUtc, a.OnLeave(now), a.Skills.OrderBy(s => s).ToList(), a.Open)).ToList();
        var skills = await db.Set<StaffSkill>().AsNoTracking().Select(s => s.Skill).Distinct().OrderBy(s => s).ToListAsync(ct);
        var categories = await db.Set<SupportCategory>().AsNoTracking().Where(c => c.IsActive).Select(c => c.Key).ToListAsync(ct);
        return Results.Ok(new
        {
            items,
            skills = skills.Union(categories).OrderBy(s => s).ToList(),
            teams = items.Select(i => i.Team).Where(t => t is not null).Distinct().OrderBy(t => t).ToList(),
        });
    }

    /// <summary>Saves skills, leave, limit, team and team lead. Going on leave moves their active tickets on at once.</summary>
    private static async Task<IResult> SaveMember(Guid staffId, TeamMemberRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var staff = await db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
        if (staff is null || !TicketOwners.CanOwn(staff))
            return Problem(StatusCodes.Status404NotFound, "That team member wasn't found.");
        if (request is null) return Bad("Send the details to save.");
        var skills = (request.Skills ?? []).Select(s => (s ?? "").Trim().ToLowerInvariant()).Where(s => s.Length > 0).Distinct().ToList();
        if (skills.Count > 30 || skills.Any(s => !SkillShape().IsMatch(s)))
            return Bad("Skills use letters, numbers, spaces, - and _, up to 40 characters each, and up to 30 of them.");
        if (request.MaxOpenTickets is < 1 or > 500) return Bad("The most open tickets must be from 1 to 500, or empty for no limit.");
        var team = (request.Team ?? "").Trim();
        if (team.Length > 60) return Bad("The team can be up to 60 characters.");
        var now = desk.Now;

        var row = await db.Set<StaffAvailability>().FirstOrDefaultAsync(a => a.StaffId == staffId, ct);
        if (row is null)
        {
            row = new StaffAvailability { StaffId = staffId };
            db.Set<StaffAvailability>().Add(row);
        }
        var leaveUntil = request.OnLeaveUntilUtc is { } u ? DateTime.SpecifyKind(u.ToUniversalTime(), DateTimeKind.Utc) : (DateTime?)null;
        var goingOnLeave = leaveUntil > now && !(row.OnLeaveUntilUtc > now);
        (row.OnLeaveUntilUtc, row.MaxOpenTickets, row.Team, row.IsTeamLead, row.UpdatedUtc) =
            (leaveUntil, request.MaxOpenTickets, team.Length == 0 ? null : team, request.IsTeamLead ?? false, now);
        var existing = await db.Set<StaffSkill>().Where(s => s.StaffId == staffId).ToListAsync(ct);
        db.Set<StaffSkill>().RemoveRange(existing.Where(e => !skills.Contains(e.Skill)));
        foreach (var skill in skills.Where(s => existing.All(e => e.Skill != s)))
            db.Set<StaffSkill>().Add(new StaffSkill { StaffId = staffId, Skill = skill });
        await db.SaveChangesAsync(ct);

        var moved = leaveUntil > now ? await desk.ReassignFromLeaveAsync(ct, staffId) : 0;
        await audit.WriteStaffAsync(user, SupportAuditActions.TeamSave, $"{staff.Name} ({staff.Id})", AuditStatus.Success,
            $"Team {row.Team ?? "none"}{(row.IsTeamLead ? " (lead)" : "")}; {skills.Count} skills; " +
            $"limit {(row.MaxOpenTickets?.ToString() ?? "none")}; " +
            (leaveUntil > now ? $"on leave until {leaveUntil:yyyy-MM-dd}" + (goingOnLeave || moved > 0 ? $", {moved} tickets moved" : "") : "working") + ".");
        return await Team(desk, ct);
    }

    // ---------- SLA targets ----------

    private static SlaPolicyDto Dto(SlaPolicy p) =>
        new(p.Id, p.Severity, p.PlanCode, p.RespondMinutes, p.ResolveMinutes, p.BusinessHoursOnly, p.UpdatedUtc);

    private static async Task<IResult> SlaPolicies(SupportDesk desk, CancellationToken ct)
    {
        var items = (await desk.Db.Set<SlaPolicy>().AsNoTracking().ToListAsync(ct))
            .OrderBy(p => p.Severity).ThenBy(p => p.PlanCode ?? "").Select(Dto).ToList();
        var hours = desk.Sla.BusinessHours;
        var day = (int)((hours.Closes == TimeOnly.MaxValue ? TimeSpan.FromDays(1) : hours.Closes.ToTimeSpan()) - hours.Opens.ToTimeSpan()).TotalMinutes;
        return Results.Ok(new { items, businessHours = hours.ToDto(), businessDayMinutes = day });
    }

    private static IResult? CheckSla(SlaPolicyRequest? r)
    {
        if (r?.RespondMinutes is not (>= 1 and <= 100_000) || r.ResolveMinutes is not (>= 1 and <= 200_000))
            return Bad("Enter the response and resolution targets in minutes.");
        if (r.ResolveMinutes < r.RespondMinutes) return Bad("The resolution target can't be shorter than the response target.");
        return null;
    }

    private static async Task<IResult> CreateSla(SlaPolicyRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckSla(request) is { } bad) return bad;
        var severity = TicketSeverities.Read(request!.Severity);
        var plan = (request.PlanCode ?? "").Trim().ToUpperInvariant();
        if (severity is null) return Bad("Severity must be S1, S2, S3 or S4.");
        if (plan.Length is 0 or > 40) return Bad("Enter the plan code (for example KAV102); the targets for everyone are already there.");
        var db = desk.Db;
        if (await db.Set<SlaPolicy>().AnyAsync(p => p.Severity == severity && p.PlanCode == plan, ct))
            return Problem(StatusCodes.Status409Conflict, "That plan already has targets for this severity.");
        var policy = new SlaPolicy
        {
            Severity = severity, PlanCode = plan, RespondMinutes = request.RespondMinutes!.Value,
            ResolveMinutes = request.ResolveMinutes!.Value, BusinessHoursOnly = request.BusinessHoursOnly ?? true, UpdatedUtc = desk.Now,
        };
        db.Set<SlaPolicy>().Add(policy);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.SlaSave, $"SLA {TicketSeverities.Label(severity)} {plan}",
            AuditStatus.Success, "Added: " + SlaEngine.Describe(policy) + ".");
        return await SlaPolicies(desk, ct);
    }

    private static async Task<IResult> UpdateSla(Guid id, SlaPolicyRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckSla(request) is { } bad) return bad;
        var db = desk.Db;
        var policy = await db.Set<SlaPolicy>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null) return Problem(StatusCodes.Status404NotFound, "Those targets weren't found.");
        var before = SlaEngine.Describe(policy);
        policy.RespondMinutes = request!.RespondMinutes!.Value;
        policy.ResolveMinutes = request.ResolveMinutes!.Value;
        if (request.BusinessHoursOnly is { } b) policy.BusinessHoursOnly = b;
        policy.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.SlaSave,
            $"SLA {TicketSeverities.Label(policy.Severity)}{(policy.PlanCode is null ? "" : " " + policy.PlanCode)}",
            AuditStatus.Success, $"Changed from {before} to {SlaEngine.Describe(policy)}.");
        return await SlaPolicies(desk, ct);
    }

    private static async Task<IResult> DeleteSla(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var db = desk.Db;
        var policy = await db.Set<SlaPolicy>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null) return Problem(StatusCodes.Status404NotFound, "Those targets weren't found.");
        if (policy.PlanCode is null) return Problem(StatusCodes.Status409Conflict, "The targets for everyone can be changed but not removed.");
        db.Set<SlaPolicy>().Remove(policy);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.SlaSave,
            $"SLA {TicketSeverities.Label(policy.Severity)} {policy.PlanCode}", AuditStatus.Success, "Removed.");
        return await SlaPolicies(desk, ct);
    }

    // ---------- Categories ----------

    private static CategoryDto Dto(SupportCategory c) => new(c.Id, c.Key, c.Name, c.Keywords, c.Order, c.IsActive);

    private static async Task<IResult> Categories(BackOfficeDbContext db, bool? all, CancellationToken ct)
    {
        var query = db.Set<SupportCategory>().AsNoTracking();
        if (all != true) query = query.Where(c => c.IsActive);
        var items = (await query.OrderBy(c => c.Order).ThenBy(c => c.Name).ToListAsync(ct)).Select(Dto).ToList();
        return Results.Ok(new { items });
    }

    private static IResult? CheckCategory(CategoryRequest? r, out string name, out string? keywords)
    {
        name = (r?.Name ?? "").Trim();
        var words = SupportText.SplitList(r?.Keywords);
        keywords = words.Count == 0 ? null : string.Join(",", words);
        if (name.Length is 0 or > 60) return Bad("Give the category a name of up to 60 characters.");
        if (keywords is { Length: > 1000 }) return Bad("Those keywords are too long together. Use fewer.");
        return null;
    }

    private static async Task<IResult> CreateCategory(CategoryRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckCategory(request, out var name, out var keywords) is { } bad) return bad;
        var db = desk.Db;
        var key = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (key.Length == 0) return Bad("Use letters or numbers in the name.");
        if (key.Length > 40) key = key[..40].TrimEnd('-');
        if (await db.Set<SupportCategory>().AnyAsync(c => c.Key == key || c.Name.ToLower() == name.ToLower(), ct))
            return Problem(StatusCodes.Status409Conflict, "There's already a category with that name.");
        var category = new SupportCategory
        {
            Key = key, Name = name, Keywords = keywords, IsActive = request?.IsActive ?? true,
            Order = request?.Order ?? (await db.Set<SupportCategory>().MaxAsync(c => (int?)c.Order, ct) ?? 0) + 1,
        };
        db.Set<SupportCategory>().Add(category);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.CategorySave, $"Category {name}", AuditStatus.Success, "Created.");
        return Results.Ok(Dto(category));
    }

    private static async Task<IResult> UpdateCategory(Guid id, CategoryRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckCategory(request, out var name, out var keywords) is { } bad) return bad;
        var db = desk.Db;
        var category = await db.Set<SupportCategory>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null) return Problem(StatusCodes.Status404NotFound, "That category wasn't found.");
        if (await db.Set<SupportCategory>().AnyAsync(c => c.Id != id && c.Name.ToLower() == name.ToLower(), ct))
            return Problem(StatusCodes.Status409Conflict, "There's already a category with that name.");
        category.Name = name;
        category.Keywords = keywords;
        if (request?.Order is { } order) category.Order = order;
        if (request?.IsActive is { } active) category.IsActive = active;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.CategorySave, $"Category {name}", AuditStatus.Success,
            category.IsActive ? "Updated." : "Updated; turned off.");
        return Results.Ok(Dto(category));
    }
}

/// <summary>
/// Brings rows made before the service desk up to date, safely and more than once: old statuses become the new ones
/// (open: In progress when someone has it, else New; pending: Pending customer; solved: Resolved; closed stays), every
/// ticket gets its reference (old tickets keep KAV-{Number}), and macros' statuses follow. Run by the support background
/// loop when it starts.
/// </summary>
public static class SupportDataUpgrade
{
    public static async Task<int> RunAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var changed = 0;
        string[] old = [TicketStatuses.Open, TicketStatuses.Pending, TicketStatuses.Solved];
        while (true)
        {
            var batch = await db.SupportTickets
                .Where(t => old.Contains(t.Status) || t.Reference == null)
                .OrderBy(t => t.Number).Take(500).ToListAsync(ct);
            if (batch.Count == 0) break;
            foreach (var t in batch)
            {
                var status = TicketStatuses.Upgrade(t.Status, t.AssigneeId is not null);
                if (status != t.Status)
                {
                    if (status == TicketStatuses.Resolved) t.ResolvedUtc ??= t.SolvedUtc ?? t.UpdatedUtc;
                    if (status == TicketStatuses.PendingCustomer) t.SlaPausedUtc ??= t.UpdatedUtc;
                    t.Status = status;
                }
                if (t.Status == TicketStatuses.Closed) t.ResolvedUtc ??= t.SolvedUtc ?? t.ClosedUtc;
                t.Reference ??= TicketNumbers.Format(t.Number);
            }
            changed += batch.Count;
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var macros = await db.SupportMacros.Where(m => m.SetStatus != null && old.Contains(m.SetStatus)).ToListAsync(ct);
        foreach (var m in macros) m.SetStatus = TicketStatuses.Read(m.SetStatus);
        if (macros.Count > 0) await db.SaveChangesAsync(ct);
        return changed;
    }
}
