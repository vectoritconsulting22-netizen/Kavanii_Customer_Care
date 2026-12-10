using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using static Kavanii.BackOffice.Api.Support.SupportStaffEndpoints;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// The ticket screen's extras: properties (priority, tags, phone, product, CCs, classification), the resolution, time
/// entries, the history, and macros (saved replies). Support and Admin can change them; Billing can look.
/// </summary>
public static partial class SupportTicketToolsEndpoints
{
    public const int MaxTags = 20;
    public const int MaxTagLength = 40;
    public const int MaxCcs = 10;
    public const int MaxResolution = 20_000;
    public const int MaxMacroText = 20_000;

    public static void MapSupportTicketToolsEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.SupportView);
        view.MapGet("/tickets/{id:guid}/time-entries", TimeEntries);
        view.MapGet("/tickets/{id:guid}/history", History);
        view.MapGet("/macros", Macros);

        var act = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.Support);
        act.MapPost("/tickets/{id:guid}/properties", Properties);
        act.MapPost("/tickets/{id:guid}/resolution", SetResolution);
        act.MapPost("/tickets/{id:guid}/time-entries", AddTime);
        act.MapDelete("/tickets/{id:guid}/time-entries/{entryId:guid}", RemoveTime);
        act.MapPost("/macros", CreateMacro);
        act.MapPut("/macros/{id:guid}", UpdateMacro);

        // Phase 2 service desk: SLA, assignment, triage, links, work items, CSAT and the admin tabs.
        app.MapSupportServiceDeskEndpoints();
    }

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9 _\-]*$")]
    private static partial Regex TagShape();

    // ---------- Properties ----------

    private static async Task<IResult> Properties(Guid id, TicketPropertiesRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (request is null) return Bad("Send the properties to change.");
        var changed = new List<string>();
        var priorityChanged = false;
        var priorityReason = (request.PriorityReason ?? "").Trim();
        if (priorityReason.Length > 500) return Bad("The reason for the priority can be up to 500 characters.");

        if (request.Subject is not null)
        {
            var subject = request.Subject.Trim();
            if (subject.Length is 0 or > 300) return Bad("The subject must be 1 to 300 characters.");
            if (subject != t.Subject) { t.Subject = subject; changed.Add("subject"); }
        }

        if (request.Priority is not null)
        {
            var priority = request.Priority.Trim().ToLowerInvariant();
            if (priority.Length == 0) priority = TicketPriorities.None;
            if (!TicketPriorities.IsValid(priority)) return Bad("Priority must be none, low, medium, high or urgent.");
            if (priority != t.Priority) { changed.Add($"priority {t.Priority} to {priority}"); t.Priority = priority; priorityChanged = true; }
        }

        if (request.Classification is not null)
        {
            var c = request.Classification.Trim().ToLowerInvariant();
            string? value = c.Length == 0 ? null : c;
            if (value is not null && !TicketClassifications.IsValid(value))
                return Bad("Classification must be question, problem, feature, billing or other.");
            if (value != t.Classification)
            {
                changed.Add($"classification {t.Classification ?? "none"} to {value ?? "none"}");
                t.Classification = value;
            }
        }

        if (request.Tags is not null)
        {
            var tags = request.Tags.Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (tags.Count > MaxTags) return Bad($"A ticket can have up to {MaxTags} tags.");
            if (tags.Any(x => x.Length > MaxTagLength || !TagShape().IsMatch(x)))
                return Bad($"Tags can use letters, numbers, spaces, - and _, up to {MaxTagLength} characters each.");
            var joined = tags.Count == 0 ? null : string.Join(",", tags);
            if (joined is { Length: > 500 }) return Bad("Those tags are too long together. Use fewer.");
            if (joined != t.Tags) { t.Tags = joined; changed.Add("tags"); }
        }

        if (request.Phone is not null)
        {
            var phone = request.Phone.Trim();
            if (phone.Length > 40) return Bad("The phone number can be up to 40 characters.");
            var value = phone.Length == 0 ? null : phone;
            if (value != t.Phone) { t.Phone = value; changed.Add("phone"); }
        }

        if (request.ProductName is not null)
        {
            var product = request.ProductName.Trim();
            if (product.Length > 100) return Bad("The product name can be up to 100 characters.");
            var value = product.Length == 0 ? null : product;
            if (value != t.ProductName) { t.ProductName = value; changed.Add("product"); }
        }

        if (request.CcEmails is not null)
        {
            var ccs = request.CcEmails.Select(x => (x ?? "").Trim().ToLowerInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (ccs.Count > MaxCcs) return Bad($"A ticket can have up to {MaxCcs} secondary contacts.");
            var wrong = ccs.FirstOrDefault(x => !SupportText.LooksLikeEmail(x));
            if (wrong is not null) return Bad($"\"{wrong}\" isn't an email address.");
            var joined = ccs.Count == 0 ? null : string.Join(",", ccs);
            if (joined is { Length: > 1000 }) return Bad("Those addresses are too long together. Use fewer.");
            if (joined != t.CcEmails) { t.CcEmails = joined; changed.Add($"secondary contacts ({ccs.Count})"); }
        }

        if (request.RequesterName is not null)
        {
            var name = request.RequesterName.Trim();
            if (name.Length > 200) return Bad("The contact name can be up to 200 characters.");
            var value = name.Length == 0 ? null : name;
            if (value != t.RequesterName) { t.RequesterName = value; changed.Add("contact name"); }
        }

        if (request.RequesterEmail is not null)
        {
            var email = request.RequesterEmail.Trim().ToLowerInvariant();
            if (email.Length > 0 && !SupportText.LooksLikeEmail(email)) return Bad("The contact email isn't an email address.");
            var value = email.Length == 0 ? null : email;
            if (value != t.RequesterEmail) { t.RequesterEmail = value; changed.Add("contact email"); }
        }

        var severityChanged = false;
        if (request.Severity is not null)
        {
            var severity = TicketSeverities.Read(request.Severity);
            if (severity is null) return Bad("Severity must be S1, S2, S3 or S4.");
            if (severity != t.Severity)
            {
                changed.Add($"severity {TicketSeverities.Label(t.Severity)} to {TicketSeverities.Label(severity)}");
                t.Severity = severity;
                severityChanged = true;
            }
        }

        if (request.DeskCategory is not null)
        {
            var key = request.DeskCategory.Trim().ToLowerInvariant();
            string? value = key.Length == 0 ? null : key;
            if (value is not null && !await db.Set<SupportCategory>().AnyAsync(c => c.Key == value, ct))
                return Bad("Choose a category from the list.");
            if (value != t.DeskCategory)
            {
                changed.Add($"category {t.DeskCategory ?? "none"} to {value ?? "none"}");
                t.DeskCategory = value;
            }
        }

        if (request.Module is not null)
        {
            var module = request.Module.Trim();
            if (module.Length > 60) return Bad("The module can be up to 60 characters.");
            var value = module.Length == 0 ? null : module;
            if (value != t.Module) { t.Module = value; changed.Add("module"); }
        }

        if (request.Environment is not null)
        {
            var env = request.Environment.Trim().ToLowerInvariant();
            if (!TicketEnvironments.All.Contains(env)) return Bad("Environment must be production, staging or training.");
            if (env != t.Environment) { changed.Add($"environment {t.Environment} to {env}"); t.Environment = env; }
        }

        if (request.AssignedTeam is not null)
        {
            var team = request.AssignedTeam.Trim();
            if (team.Length > 60) return Bad("The team can be up to 60 characters.");
            var value = team.Length == 0 ? null : team;
            if (value != t.AssignedTeam) { changed.Add($"team {t.AssignedTeam ?? "none"} to {value ?? "none"}"); t.AssignedTeam = value; }
        }

        if (priorityChanged || severityChanged)
        {
            // From now on the priority is the agent's: the AI set it once, when the ticket arrived.
            t.PrioritySource = PrioritySources.Agent;
            t.PriorityConfidence = null;
            t.PriorityCheckNeeded = false;
            t.PrioritySetUtc = desk.Now;
            t.PriorityReasons = priorityReason.Length == 0 ? null : priorityReason;
            if (priorityReason.Length > 0) changed.Add($"reason: {priorityReason}");
        }

        if (changed.Count > 0)
        {
            // New severity, new targets (from when the ticket was raised).
            if (severityChanged) await desk.Sla.ComputeAsync(t, ct);
            if (request.Severity is not null || request.DeskCategory is not null) t.TriageReviewedUtc ??= desk.Now;
            t.UpdatedUtc = desk.Now;
            await db.SaveChangesAsync(ct);
            await live.ChangedAsync(LiveKinds.Ticket, t.Id);
            await audit.WriteStaffAsync(user, SupportAuditActions.Properties, Target(t), AuditStatus.Success,
                "Changed " + string.Join("; ", changed) + ".");
        }
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    // ---------- Resolution ----------

    private static async Task<IResult> SetResolution(Guid id, ResolutionRequest? request, ClaimsPrincipal user,
        SupportDesk desk, AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var text = (request?.Text ?? "").Trim();
        if (text.Length > MaxResolution) return Bad("A resolution can be up to 20,000 characters.");
        var value = text.Length == 0 ? null : text;
        if (value != t.Resolution)
        {
            var now = desk.Now;
            t.Resolution = value;
            t.ResolutionBy = value is null ? null : Me(user).Name;
            t.ResolutionUtc = value is null ? null : now;
            t.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await live.ChangedAsync(LiveKinds.Ticket, t.Id);
            await audit.WriteStaffAsync(user, SupportAuditActions.Resolution, Target(t), AuditStatus.Success,
                value is null ? "Resolution cleared." : "Resolution saved.");
        }
        return Results.Ok(await DetailAsync(desk, t, ct));
    }

    // ---------- Time entries ----------

    private static TimeEntryDto Dto(SupportTimeEntry e) =>
        new(e.Id, e.StaffId, e.StaffName, e.Minutes, e.Note, e.WorkDateUtc, e.CreatedUtc);

    private static async Task<IResult> TimeEntries(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.SupportTickets.AnyAsync(t => t.Id == id, ct)) return TicketNotFound();
        var rows = await db.SupportTimeEntries.AsNoTracking().Where(e => e.TicketId == id)
            .OrderByDescending(e => e.WorkDateUtc).ThenByDescending(e => e.CreatedUtc).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(Dto), totalMinutes = rows.Sum(e => e.Minutes) });
    }

    private static async Task<IResult> AddTime(Guid id, TimeEntryRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        if (request?.Minutes is not (>= 1 and <= 1440)) return Bad("Enter the time spent, from 1 minute to 24 hours.");
        var note = (request.Note ?? "").Trim();
        if (note.Length > 500) return Bad("A note can be up to 500 characters.");
        var now = desk.Now;
        var day = request.WorkDate ?? DateOnly.FromDateTime(now);
        // A day ahead is fine (Sydney is ahead of UTC); later than that isn't.
        if (day > DateOnly.FromDateTime(now).AddDays(1)) return Bad("The day can't be in the future.");
        if (day < DateOnly.FromDateTime(now).AddYears(-1)) return Bad("The day must be within the last year.");

        var me = Me(user);
        var entry = new SupportTimeEntry
        {
            TicketId = t.Id, StaffId = me.Id, StaffName = me.Name, Minutes = request.Minutes.Value,
            Note = note.Length == 0 ? null : note, WorkDateUtc = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            CreatedUtc = now,
        };
        db.SupportTimeEntries.Add(entry);
        t.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.TimeAdd, Target(t), AuditStatus.Success,
            $"Logged {entry.Minutes} min for {day:yyyy-MM-dd}.");
        return Results.Ok(Dto(entry));
    }

    /// <summary>People remove their own entries; Admins can remove anyone's.</summary>
    private static async Task<IResult> RemoveTime(Guid id, Guid entryId, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, SupportLive live, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var entry = await db.SupportTimeEntries.FirstOrDefaultAsync(e => e.Id == entryId && e.TicketId == id, ct);
        if (entry is null) return Problem(StatusCodes.Status404NotFound, "That time entry wasn't found.");
        var me = Me(user);
        var isAdmin = Perms.Can(user, Perms.DeskSupervise);
        if (entry.StaffId != me.Id && !isAdmin)
            return Problem(StatusCodes.Status403Forbidden, "You can only remove your own time entries.");
        db.SupportTimeEntries.Remove(entry);
        await db.SaveChangesAsync(ct);
        await live.ChangedAsync(LiveKinds.Ticket, t.Id);
        await audit.WriteStaffAsync(user, SupportAuditActions.TimeRemove, Target(t), AuditStatus.Success,
            $"Removed {entry.Minutes} min logged by {entry.StaffName} for {entry.WorkDateUtc:yyyy-MM-dd}.");
        return Results.NoContent();
    }

    // ---------- History ----------

    /// <summary>
    /// What happened to the ticket, newest first, from the audit log: staff actions, email in, and Kavanii's calls. The
    /// audit log never holds the words of a reply or note, so neither does this.
    /// </summary>
    private static async Task<IResult> History(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var t = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return TicketNotFound();
        var target = Target(t);
        var number = t.NumberText;
        var idText = t.Id.ToString();
        var items = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Target == target || e.Target == number || (e.Target != null && e.Target.Contains(idText)))
            .OrderByDescending(e => e.Id).Take(500)
            .Select(e => new TicketHistoryDto(e.Id, e.ActorName, e.ActorType, e.Action, e.Detail, e.OccurredUtc))
            .ToListAsync(ct);
        var decisions = await db.Set<AssignmentDecision>().AsNoTracking().Where(d => d.TicketId == id)
            .OrderByDescending(d => d.Id).Take(200)
            .Select(d => new AssignmentDecisionDto(d.Id, d.Kind, d.RuleId, d.RuleName, d.ChosenStaffId, d.ChosenName, d.Team,
                d.Reason, d.Candidates, d.CreatedUtc))
            .ToListAsync(ct);
        return Results.Ok(new { items, decisions, createdUtc = t.CreatedUtc, source = t.Source });
    }

    // ---------- Macros ----------

    private static MacroDto Dto(SupportMacro m) => new(m.Id, m.Name, m.Text, m.SetStatus, m.IsActive, m.UpdatedUtc);

    private static async Task<IResult> Macros(BackOfficeDbContext db, bool? all, CancellationToken ct)
    {
        var query = db.SupportMacros.AsNoTracking();
        if (all != true) query = query.Where(m => m.IsActive);
        var items = (await query.OrderBy(m => m.Name).ToListAsync(ct)).Select(Dto).ToList();
        return Results.Ok(new { items });
    }

    private static IResult? CheckMacro(MacroRequest? r, out string name, out string text, out string? status)
    {
        name = (r?.Name ?? "").Trim();
        text = (r?.Text ?? "").Trim();
        status = string.IsNullOrWhiteSpace(r?.SetStatus) ? null : TicketStatuses.Read(r!.SetStatus) ?? "?";
        if (name.Length is 0 or > 100) return Bad("Give the macro a name of up to 100 characters.");
        if (text.Length == 0) return Bad("Write the reply the macro puts in.");
        if (text.Length > MaxMacroText) return Bad("A macro's reply can be up to 20,000 characters.");
        if (status is not null && (!TicketStatuses.IsValid(status) || TicketStatuses.IsClosed(status)))
            return Bad("A macro can set any status except Closed, Duplicate or Junk, or leave it.");
        return null;
    }

    private static async Task<IResult> CreateMacro(MacroRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckMacro(request, out var name, out var text, out var status) is { } bad) return bad;
        var db = desk.Db;
        var lower = name.ToLowerInvariant();
        if (await db.SupportMacros.AnyAsync(m => m.Name.ToLower() == lower, ct))
            return Problem(StatusCodes.Status409Conflict, "There's already a macro with that name.");
        var now = desk.Now;
        var macro = new SupportMacro
        {
            Name = name, Text = text, SetStatus = status, IsActive = request?.IsActive ?? true, CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.SupportMacros.Add(macro);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.MacroSave, $"Macro {name}", AuditStatus.Success, "Created.");
        return Results.Ok(Dto(macro));
    }

    private static async Task<IResult> UpdateMacro(Guid id, MacroRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        if (CheckMacro(request, out var name, out var text, out var status) is { } bad) return bad;
        var db = desk.Db;
        var macro = await db.SupportMacros.FirstOrDefaultAsync(m => m.Id == id, ct);
        if (macro is null) return Problem(StatusCodes.Status404NotFound, "That macro wasn't found.");
        var lower = name.ToLowerInvariant();
        if (await db.SupportMacros.AnyAsync(m => m.Id != id && m.Name.ToLower() == lower, ct))
            return Problem(StatusCodes.Status409Conflict, "There's already a macro with that name.");
        macro.Name = name;
        macro.Text = text;
        macro.SetStatus = status;
        if (request?.IsActive is { } active) macro.IsActive = active;
        macro.UpdatedUtc = desk.Now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.MacroSave, $"Macro {name}", AuditStatus.Success,
            macro.IsActive ? "Updated." : "Updated and turned off.");
        return Results.Ok(Dto(macro));
    }
}
