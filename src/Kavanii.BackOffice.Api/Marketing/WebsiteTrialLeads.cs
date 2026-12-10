using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public static partial class MarketingEndpoints
{
    private static readonly ClaimsPrincipal WebsiteTrialSignup =
        new(new ClaimsIdentity([new Claim(StaffClaims.Name, "Website trial sign-up")], "website-trial"));

    /// <summary>
    /// The pipeline side of a website trial sign-up (contract 11, decision D6): a website lead, at the Trial stage and
    /// linked to the new account, with the visit that brought them. An existing lead with the same email is updated
    /// instead of a second one being made. Saves. Returns the lead id.
    /// </summary>
    internal static async Task<Guid> RecordWebsiteTrialLeadAsync(BackOfficeDbContext db, AuditLog audit, Guid accountId,
        string practiceName, string contactName, string email, bool emailConsent, LeadTouchRequest? touch, DateTime now,
        CancellationToken ct)
    {
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Website };
        if (ApplyLead(lead, new LeadRequest(LeadSources.Website, practiceName, contactName, email, null, null, null, null,
                null, null, null, "Started a free trial on the website.")) is { } error)
            throw new InvalidOperationException(error);
        if (emailConsent)
        {
            lead.EmailConsent = true;
            lead.EmailConsentUtc = now;
            lead.EmailConsentSource = "website trial sign-up";
        }
        var (saved, _) = await SaveOrMergeLeadAsync(db, lead, WebsiteTrialSignup, "the website trial sign-up", audit, now, ct);
        if (touch is not null) RecordTouch(db, saved, touch, "Website trial sign-up", now);
        RecordSignal(db, saved, IntentSignals.WebsiteForm, "Started a free trial", "Website trial sign-up", now);
        saved.IntentTrials++; // counted for the trial weight; the history row above already says it
        if (saved.Status != LeadStatuses.Trial)
        {
            db.Set<LeadEvent>().Add(new LeadEvent
            {
                LeadId = saved.Id, Kind = LeadEventKinds.Status, Code = LeadStatuses.Trial,
                Detail = $"{saved.Status} -> {LeadStatuses.Trial} (started a free trial on the website)", CreatedBy = "System",
                OccurredUtc = now,
            });
            saved.Status = LeadStatuses.Trial;
        }
        saved.LinkedAccountId = accountId;
        if (saved.CampaignId is null && AttributionRules.CampaignPrefix(touch?.UtmCampaign) is { } prefix)
        {
            var ids = await db.Set<MarketingProgram>().AsNoTracking().Select(p => p.Id).ToListAsync(ct);
            saved.CampaignId = ids.FirstOrDefault(id => id.ToString("N").StartsWith(prefix, StringComparison.Ordinal)) is { } id && id != Guid.Empty ? id : null;
        }
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        return saved.Id;
    }
}
