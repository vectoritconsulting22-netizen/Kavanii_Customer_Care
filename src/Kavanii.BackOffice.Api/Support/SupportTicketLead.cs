using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// What the ticket would become as a lead, for the agent to check and change. <see cref="FromCalendly"/>: read from a
/// Calendly booking email (the invitee, not Calendly, is the contact). <see cref="ExistingLeadId"/>: a lead with the same
/// email or phone, which the ticket would be added to instead. <see cref="AlreadyCustomer"/>: it can't be a lead.
/// </summary>
public sealed record TicketLeadDraftDto(string Source, string? PracticeName, string? ContactName, string? ContactEmail,
    string? ContactPhone, string? Notes, DateTime? DemoAtUtc, bool FromCalendly, Guid? ExistingLeadId,
    string? ExistingLeadName, bool AlreadyCustomer);

public sealed record TicketLeadRequest(string? PracticeName, string? ContactName, string? ContactEmail, string? ContactPhone,
    string? Notes, DateTime? DemoAtUtc, bool? CloseTicket);

public sealed record TicketLeadResultDto(Guid LeadId, string LeadName, bool Merged, StaffTicketDetailDto Ticket);

/// <summary>
/// Convert to lead: a ticket that is really a sales enquiry (a Calendly booking that came in before those were read
/// automatically, or an email asking about Kavanii) becomes a lead, and the ticket is closed without anything being
/// sent to the sender. Any agent who can act on tickets can do it; it's audited on both sides.
/// </summary>
public static class SupportTicketLeadEndpoints
{
    public const string Tag = "lead";

    public static void MapSupportTicketLeadEndpoints(this IEndpointRouteBuilder app)
    {
        var act = app.MapGroup("/api/support/tickets").WithTags("Support desk: leads").RequireAuthorization(Policies.Support);
        act.MapGet("/{id:guid}/lead-draft", Draft);
        act.MapPost("/{id:guid}/convert-to-lead", Convert);
    }

    private static async Task<IResult> Draft(Guid id, SupportDesk desk, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return t is null ? SupportStaffEndpoints.TicketNotFound() : Results.Ok(await DraftAsync(desk.Db, t, ct));
    }

    internal static async Task<TicketLeadDraftDto> DraftAsync(BackOfficeDbContext db, SupportTicket t, CancellationToken ct)
    {
        var first = await db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == t.Id && m.From == MessageFrom.Customer)
            .OrderBy(m => m.CreatedUtc).ThenBy(m => m.Id).Select(m => m.Text).FirstOrDefaultAsync(ct) ?? "";

        string source, notes;
        string? practice, name, email, phone;
        DateTime? demo = null;
        var calendly = CalendlyEmails.IsFromCalendly(t.RequesterEmail) ? CalendlyEmails.Parse(t.Subject, first) : null;
        if (calendly is not null)
        {
            source = LeadSources.Website;
            practice = calendly.PracticeName ?? $"{calendly.InviteeName} (Calendly booking)";
            (name, email, phone) = (calendly.InviteeName, calendly.InviteeEmail, calendly.Phone);
            if (calendly.Kind != CalendlyKind.Canceled) demo = calendly.StartUtc;
            var what = calendly.EventType is null ? "a demo" : $"\"{calendly.EventType}\"";
            notes = $"Booked {what} on Calendly for {calendly.WhenText ?? "the time in the ticket"} (support ticket {t.NumberText}).";
            if (calendly.Answers is not null) notes += $"\n\nTheir answers:\n{calendly.Answers}";
        }
        else
        {
            source = LeadSources.Manual;
            name = t.RequesterName;
            email = t.RequesterEmail;
            phone = null;
            practice = t.PracticeName ?? (string.IsNullOrWhiteSpace(t.RequesterName) ? null : t.RequesterName);
            var body = first.Length > 1500 ? first[..1500] + "…" : first;
            notes = $"From support ticket {t.NumberText}: {t.Subject}\n\n{body}".Trim();
        }

        var existing = await LeadQualification.FindDuplicateAsync(db, email?.Trim().ToLowerInvariant(), phone, null, ct);
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        var customer = index.Match(calendly?.PracticeName ?? t.PracticeName, phone, null, email) is not null;
        return new TicketLeadDraftDto(source, practice, name, email, phone, notes, demo, calendly is not null,
            existing?.Id, existing?.PracticeName, customer);
    }

    private static async Task<IResult> Convert(Guid id, TicketLeadRequest? request, ClaimsPrincipal user, SupportDesk desk,
        AuditLog audit, CancellationToken ct)
    {
        var db = desk.Db;
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return SupportStaffEndpoints.TicketNotFound();
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Enter the lead's details.");

        var draft = await DraftAsync(db, t, ct);
        var demo = request.DemoAtUtc is { } at
            ? at.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : at.ToUniversalTime()
            : (DateTime?)null;
        var outcome = await MarketingEndpoints.RecordTicketLeadAsync(db, audit, user,
            new TicketLeadInput(draft.Source, request.PracticeName, request.ContactName, request.ContactEmail,
                request.ContactPhone, request.Notes, demo, t.NumberText, t.AssigneeId), desk.Now, ct);
        if (outcome.Lead is not { } lead)
            return Problem(outcome.Customer ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest, outcome.Error!);

        var me = SupportStaffEndpoints.Me(user);
        t.Tags = WithTag(t.Tags);
        await desk.AddSystemMessageAsync(t,
            $"{(outcome.Merged ? "Added to the existing lead" : "Converted to a lead")} \"{lead.PracticeName}\" by {me.Name}." +
            (request.CloseTicket != false ? " Closed; nothing was sent to the sender." : ""), false, ct);
        if (request.CloseTicket != false && !TicketStatuses.IsClosed(t.Status))
            await desk.SetStatusAsync(t, TicketStatuses.Closed, ct);
        else
        {
            t.UpdatedUtc = desk.Now;
            await db.SaveChangesAsync(ct);
        }
        await audit.WriteStaffAsync(user, SupportAuditActions.ConvertToLead, SupportStaffEndpoints.Target(t), AuditStatus.Success,
            $"{(outcome.Merged ? "Added to lead" : "Converted to lead")} {lead.Id}.");
        return Results.Ok(new TicketLeadResultDto(lead.Id, lead.PracticeName, outcome.Merged,
            await SupportStaffEndpoints.DetailAsync(desk, t, ct)));
    }

    internal static string WithTag(string? tags)
    {
        var list = SupportText.SplitList(tags).ToList();
        if (!list.Contains(Tag, StringComparer.OrdinalIgnoreCase)) list.Add(Tag);
        return string.Join(",", list);
    }

    private static IResult Problem(int status, string title) => Results.Problem(title: title, statusCode: status);
}
