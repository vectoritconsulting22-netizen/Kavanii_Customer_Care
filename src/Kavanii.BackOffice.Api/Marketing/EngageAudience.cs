using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>Consent and unsubscribes for subscribers, shared by the staff screens, imports, the public links and STOP replies.</summary>
public static class EngageAudience
{
    public static void RecordConsent(BackOfficeDbContext db, MarketingSubscriber s, string channel, bool given, string source,
        DateTime effective, string by, DateTime now)
    {
        source = source.Length > 200 ? source[..200] : source;
        (bool Given, DateTime? When, string? Source) value = given ? (true, effective, source) : (false, null, null);
        if (channel == "sms") (s.SmsConsent, s.SmsConsentUtc, s.SmsConsentSource) = value;
        else (s.EmailConsent, s.EmailConsentUtc, s.EmailConsentSource) = value;
        s.UpdatedUtc = now;
        db.Set<MarketingConsentEvent>().Add(new MarketingConsentEvent
        {
            SubscriberId = s.Id, Channel = channel, Given = given, Source = source, EffectiveUtc = effective,
            RecordedBy = by.Length > 200 ? by[..200] : by, RecordedUtc = now,
        });
    }

    public static async Task<bool> IsSuppressedAsync(BackOfficeDbContext db, string channel, string? value, CancellationToken ct)
    {
        if (value is null) return false;
        var kind = channel == "sms" ? "phone" : "email";
        return await db.Set<MarketingSuppression>().AnyAsync(x => x.Kind == kind && x.Value == value, ct);
    }

    /// <summary>
    /// Someone unsubscribed (link, one-click, STOP reply or staff): the address is suppressed for good, every
    /// subscriber and lead with it loses consent for that channel, straight away. Saves.
    /// </summary>
    public static async Task WithdrawAsync(BackOfficeDbContext db, string channel, string value, string source, string by,
        DateTime now, CancellationToken ct)
    {
        var kind = channel == "sms" ? "phone" : "email";
        await MarketingEndpoints.SuppressAsync(db, kind, value, source, now, ct);
        await MarketingEndpoints.ApplySuppressionToLeadsAsync(db, kind, value, now, ct);
        var subscribers = channel == "sms"
            ? await db.Set<MarketingSubscriber>().Where(s => s.Mobile == value).ToListAsync(ct)
            : await db.Set<MarketingSubscriber>().Where(s => s.Email == value).ToListAsync(ct);
        foreach (var s in subscribers)
            if (channel == "sms" ? s.SmsConsent : s.EmailConsent) RecordConsent(db, s, channel, false, source, now, by, now);
        if (channel == "email")
        {
            var ids = subscribers.Select(s => s.Id).ToList();
            foreach (var e in await db.Set<NurtureEnrolment>()
                         .Where(e => ids.Contains(e.SubscriberId) && e.Status == EnrolmentStatuses.Active).ToListAsync(ct))
            {
                e.Status = EnrolmentStatuses.Stopped;
                e.StopReason = "Unsubscribed";
                e.UpdatedUtc = now;
            }
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// The subscriber for a lead's contact (made when missing, with the lead's email and SMS consent copied, date and
    /// source included). Null when the lead has no usable email or mobile, or is do-not-contact.
    /// </summary>
    public static async Task<MarketingSubscriber?> EnsureFromLeadAsync(BackOfficeDbContext db, Lead lead, string by, DateTime now,
        CancellationToken ct)
    {
        if (lead.Status == LeadStatuses.DoNotContact) return null;
        var email = EngageRules.Email(lead.ContactEmail);
        var mobile = EngageRules.Mobile(lead.PhoneDigits);
        if (email is null && mobile is null) return null;
        var s = await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.LeadId == lead.Id, ct)
                ?? (email is null ? null : await db.Set<MarketingSubscriber>().FirstOrDefaultAsync(x => x.Email == email, ct))
                ?? db.Set<MarketingSubscriber>().Local.FirstOrDefault(x => x.LeadId == lead.Id || (email != null && x.Email == email));
        if (s is null)
        {
            s = new MarketingSubscriber
            {
                Name = lead.ContactName, PracticeName = lead.PracticeName, Email = email, Mobile = mobile, LeadId = lead.Id,
                Source = SubscriberSources.Lead, CreatedBy = by, CreatedUtc = now, UpdatedUtc = now,
            };
            db.Set<MarketingSubscriber>().Add(s);
        }
        s.LeadId ??= lead.Id;
        s.Mobile ??= mobile;
        if (!s.EmailConsent && lead.EmailConsent && lead.EmailConsentUtc is { } eu && lead.EmailConsentSource is { } es && s.Email is not null &&
            !await IsSuppressedAsync(db, "email", s.Email, ct))
            RecordConsent(db, s, "email", true, "From lead: " + es, eu, by, now);
        if (!s.SmsConsent && lead.SmsConsent && lead.SmsConsentUtc is { } su && lead.SmsConsentSource is { } ss && s.Mobile is not null &&
            !await IsSuppressedAsync(db, "sms", s.Mobile, ct))
            RecordConsent(db, s, "sms", true, "From lead: " + ss, su, by, now);
        return s;
    }

    /// <summary>The lead whose contact email is this address, if exactly one is (for linking a new subscriber).</summary>
    public static async Task<Guid?> LeadForAsync(BackOfficeDbContext db, string? email, CancellationToken ct)
    {
        if (email is null) return null;
        var ids = await db.Set<Lead>().AsNoTracking().Where(l => l.ContactEmail == email).Select(l => l.Id).Take(2).ToListAsync(ct);
        return ids.Count == 1 ? ids[0] : null;
    }
}
