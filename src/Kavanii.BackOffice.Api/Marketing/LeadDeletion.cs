using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Insights;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Kavanii.BackOffice.Api.Visitors;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Delete a lead for good (<see cref="Perms.LeadsDelete"/>, Platform owner by default): test leads and ones added by
/// mistake. What belongs only to the lead goes with it (its history, briefings, hot alerts, form submissions, AI call
/// targets and follow-up drafts); what is a record of its own (website visits, chats, sign-ups, research places,
/// prospects, subscribers) stays and just loses the link. Calls and sent campaign records are kept. A do-not-contact
/// lead is never deleted, so that wish is kept.
/// </summary>
public static partial class MarketingEndpoints
{
    public const string LeadDeleteAction = "marketing.lead.delete";

    public static void MapLeadDeletion(this IEndpointRouteBuilder app) =>
        app.MapDelete("/api/marketing/leads/{id:guid}", DeleteLead).WithTags("Marketing")
            .RequireAuthorization(Perms.Policy(Perms.LeadsDelete));

    private static async Task<IResult> DeleteLead(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (lead.Status == LeadStatuses.DoNotContact)
            return Problem(StatusCodes.Status409Conflict,
                "This lead asked not to be contacted. It's kept so they're never contacted again.");

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Set<LeadEvent>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);
            await db.Set<LeadBriefing>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);
            await db.Set<LeadHotAlert>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);
            await db.Set<LeadFormSubmission>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);
            await db.Set<SalesCallTarget>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);
            await db.Set<SalesFollowUpDraft>().Where(x => x.LeadId == id).ExecuteDeleteAsync(ct);

            await db.Set<MarketPlace>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<Prospect>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<MarketingSubscriber>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<WebsiteSignup>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<ChatProfile>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<WebVisitor>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);
            await db.Set<WebSession>().Where(x => x.LeadId == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.LeadId, (Guid?)null), ct);

            await db.Set<Lead>().Where(x => x.Id == id).ExecuteDeleteAsync(ct);
            await tx.CommitAsync(ct);
        }
        await audit.WriteStaffAsync(user, LeadDeleteAction, $"lead {id}", AuditStatus.Success,
            Clean($"Deleted \"{lead.PracticeName}\" ({lead.Status}, source {lead.Source}).", 500));
        return Results.NoContent();
    }
}
