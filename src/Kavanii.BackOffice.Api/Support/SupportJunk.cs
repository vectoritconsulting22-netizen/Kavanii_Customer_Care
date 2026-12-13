using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.PracticeAccess;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Technical;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// Junk by hand. Any agent who can act on tickets marks a ticket as junk (it leaves the queues, nothing is sent to the
/// sender) or takes it back out. Only people with <see cref="Perms.TicketsDelete"/> (Platform owner by default) delete
/// junk tickets for good, one at a time or all at once. A ticket must be junk before it can be deleted, and one tied to
/// a live chat, a website chat, a callback or a technical case is kept.
/// </summary>
public static class SupportJunkEndpoints
{
    /// <summary>Most tickets one "Delete all junk" removes; the answer says how many are left.</summary>
    public const int DeleteBatch = 200;

    public static void MapSupportJunkEndpoints(this IEndpointRouteBuilder app)
    {
        var act = app.MapGroup("/api/support/tickets").WithTags("Support desk: junk").RequireAuthorization(Policies.Support);
        act.MapPost("/{id:guid}/junk", MarkJunk);
        act.MapPost("/{id:guid}/not-junk", NotJunk);

        var delete = app.MapGroup("/api/support/tickets").WithTags("Support desk: junk")
            .RequireAuthorization(Perms.Policy(Perms.TicketsDelete));
        delete.MapDelete("/{id:guid}", DeleteOne);
        delete.MapPost("/junk/delete-all", DeleteAll);
    }

    private static async Task<IResult> MarkJunk(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return SupportStaffEndpoints.TicketNotFound();
        if (t.Status != TicketStatuses.Junk)
        {
            var me = SupportStaffEndpoints.Me(user);
            var before = t.Status;
            await desk.AddSystemMessageAsync(t, $"Marked as junk by {me.Name}. Nothing was sent to the sender.", false, ct);
            await desk.SetStatusAsync(t, TicketStatuses.Junk, ct);
            await audit.WriteStaffAsync(user, SupportAuditActions.Junk, SupportStaffEndpoints.Target(t), AuditStatus.Success,
                $"Marked as junk (was {TicketStatuses.Label(before)}).");
        }
        return Results.Ok(await SupportStaffEndpoints.DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> NotJunk(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return SupportStaffEndpoints.TicketNotFound();
        if (t.Status == TicketStatuses.Junk)
        {
            var me = SupportStaffEndpoints.Me(user);
            await desk.AddSystemMessageAsync(t, $"Taken out of junk by {me.Name}.", false, ct);
            // New, or Assigned when it has an owner; its reply and resolve times start now (SetStatusAsync).
            await desk.SetStatusAsync(t, TicketStatuses.New, ct);
            await audit.WriteStaffAsync(user, SupportAuditActions.NotJunk, SupportStaffEndpoints.Target(t), AuditStatus.Success,
                $"Taken out of junk ({TicketStatuses.Label(t.Status)}).");
        }
        return Results.Ok(await SupportStaffEndpoints.DetailAsync(desk, t, ct));
    }

    private static async Task<IResult> DeleteOne(Guid id, ClaimsPrincipal user, SupportDesk desk, AuditLog audit,
        SupportLive live, CancellationToken ct)
    {
        var t = await desk.Db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return SupportStaffEndpoints.TicketNotFound();
        if (t.Status != TicketStatuses.Junk)
            return SupportStaffEndpoints.Problem(StatusCodes.Status409Conflict,
                "Only junk tickets can be deleted. Mark it as junk first.");
        var kept = await TicketDeletion.KeptAsync(desk.Db, [id], ct);
        if (kept.Count > 0)
            return SupportStaffEndpoints.Problem(StatusCodes.Status409Conflict,
                "This ticket is tied to a chat, a callback or a technical case, so it's kept. It stays in Junk.");

        await TicketDeletion.DeleteAsync(desk.Db, [id], ct);
        await audit.WriteStaffAsync(user, SupportAuditActions.TicketDeleted, $"{t.NumberText} ({t.Id})", AuditStatus.Success,
            $"Deleted junk ticket {t.NumberText} (channel {t.Source}) for good.");
        await live.ChangedAsync(LiveKinds.Ticket, id, TicketLiveEvents.Updated);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAll(ClaimsPrincipal user, SupportDesk desk, AuditLog audit, SupportLive live,
        CancellationToken ct)
    {
        var db = desk.Db;
        var junk = await db.SupportTickets.AsNoTracking().Where(t => t.Status == TicketStatuses.Junk)
            .OrderBy(t => t.CreatedUtc).Select(t => new { t.Id, t.Number, t.Reference, t.Source })
            .Take(DeleteBatch * 2).ToListAsync(ct);
        var kept = await TicketDeletion.KeptAsync(db, junk.Select(t => t.Id).ToList(), ct);
        var doomed = junk.Where(t => !kept.Contains(t.Id)).Take(DeleteBatch).ToList();

        if (doomed.Count > 0)
        {
            await TicketDeletion.DeleteAsync(db, doomed.Select(t => t.Id).ToList(), ct);
            foreach (var t in doomed)
            {
                var number = t.Reference ?? TicketNumbers.Format(t.Number);
                await audit.WriteStaffAsync(user, SupportAuditActions.TicketDeleted, $"{number} ({t.Id})", AuditStatus.Success,
                    $"Deleted junk ticket {number} (channel {t.Source}) for good (Delete all junk).");
            }
            await live.ChangedAsync(LiveKinds.Ticket, null, TicketLiveEvents.Updated);
        }

        var left = await db.SupportTickets.CountAsync(t => t.Status == TicketStatuses.Junk, ct);
        return Results.Ok(new JunkDeleteResultDto(doomed.Count, kept.Count, left));
    }
}

public sealed record JunkDeleteResultDto(int Deleted, int Kept, int Left);

/// <summary>Deletes tickets and everything that belongs only to them, in one transaction.</summary>
public static class TicketDeletion
{
    /// <summary>Of these tickets, the ones that must be kept: tied to a chat, a website chat, a callback, a technical case or a chat profile.</summary>
    public static async Task<HashSet<Guid>> KeptAsync(Data.BackOfficeDbContext db, List<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var kept = new HashSet<Guid>();
        kept.UnionWith(await db.Set<SupportChat>().Where(x => ids.Contains(x.TicketId)).Select(x => x.TicketId).ToListAsync(ct));
        kept.UnionWith(await db.Set<SupportChatSession>().Where(x => ids.Contains(x.TicketId)).Select(x => x.TicketId).ToListAsync(ct));
        kept.UnionWith(await db.Set<CallbackRequest>().Where(x => ids.Contains(x.TicketId)).Select(x => x.TicketId).ToListAsync(ct));
        kept.UnionWith(await db.Set<TechnicalRecord>().Where(x => ids.Contains(x.TicketId)).Select(x => x.TicketId).ToListAsync(ct));
        kept.UnionWith(await db.Set<ChatProfile>().Where(x => ids.Contains(x.TicketId)).Select(x => x.TicketId).ToListAsync(ct));
        return kept;
    }

    public static async Task DeleteAsync(Data.BackOfficeDbContext db, List<Guid> ids, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SupportAttachments.Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.SupportMessages.Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.SupportTimeEntries.Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.Set<TicketLink>().Where(x => ids.Contains(x.TicketId) || ids.Contains(x.RelatedTicketId)).ExecuteDeleteAsync(ct);
        await db.Set<TicketWorkItem>().Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.Set<AssignmentDecision>().Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.Set<KbTicketLink>().Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.SupportTicketReads.Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.SupportTicketEvents.Where(x => ids.Contains(x.TicketId)).ExecuteDeleteAsync(ct);
        await db.SupportOutbox.Where(x => x.TicketId != null && ids.Contains(x.TicketId.Value)).ExecuteDeleteAsync(ct);
        // Records that outlive the ticket just lose the link.
        await db.Set<CallRecord>().Where(x => x.TicketId != null && ids.Contains(x.TicketId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TicketId, (Guid?)null), ct);
        await db.Set<CallSms>().Where(x => x.TicketId != null && ids.Contains(x.TicketId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TicketId, (Guid?)null), ct);
        await db.Set<PasswordResetRequest>().Where(x => x.TicketId != null && ids.Contains(x.TicketId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.TicketId, (Guid?)null), ct);
        await db.SupportTickets.Where(x => x.DuplicateOfId != null && ids.Contains(x.DuplicateOfId.Value))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.DuplicateOfId, (Guid?)null), ct);
        await db.SupportTickets.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }
}
