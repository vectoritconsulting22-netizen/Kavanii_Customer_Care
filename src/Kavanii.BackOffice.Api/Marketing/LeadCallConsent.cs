using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Consent for outbound AI calls that also honours Marketing's records. For a call about a lead, the lead's own call
/// consent is what counts; and any lead with the number that is marked do not contact or Do Not Call, or a suppressed
/// number, blocks the call whatever the contact centre recorded.
/// </summary>
public sealed class LeadAwareConsentSource(BackOfficeDbContext db, CallConsentSource callConsent) : IOutboundConsentSource
{
    public async Task<ConsentFacts?> GetAsync(string? relatedType, string? relatedId, string phoneDigits, CancellationToken ct)
    {
        var recorded = await callConsent.GetAsync(relatedType, relatedId, phoneDigits, ct);
        Lead? lead = null;
        if (relatedType == "lead" && Guid.TryParse(relatedId, out var leadId))
            lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == leadId, ct);
        var samePhone = phoneDigits.Length == 0 ? []
            : await db.Set<Lead>().AsNoTracking().Where(l => l.PhoneDigits == phoneDigits)
                .Select(l => new { l.Status, l.DoNotCall }).ToListAsync(ct);
        var suppressed = phoneDigits.Length > 0 &&
                         await db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "phone" && s.Value == phoneDigits, ct);
        return LeadCallConsentRules.Combine(recorded, lead, samePhone.Any(l => l.Status == LeadStatuses.DoNotContact || l.DoNotCall),
            suppressed);
    }
}

public static class LeadCallConsentRules
{
    /// <summary>
    /// The facts the gate sees. Do Not Call if anything says so (the contact centre's record, the lead, any lead with
    /// the number, or a suppression). Consent comes from the lead when the call is about one, else from the record.
    /// </summary>
    public static ConsentFacts? Combine(ConsentFacts? recorded, Lead? lead, bool anyLeadBlocks, bool suppressed)
    {
        var doNotCall = recorded?.DoNotCall == true || anyLeadBlocks || suppressed ||
                        lead is { DoNotCall: true } || lead?.Status == LeadStatuses.DoNotContact;
        if (lead is not null)
            return new ConsentFacts(lead.CallConsent, lead.CallConsentUtc, lead.CallConsentSource, doNotCall);
        if (recorded is null) return doNotCall ? new ConsentFacts(false, null, null, true) : null;
        return recorded with { DoNotCall = doNotCall };
    }
}
