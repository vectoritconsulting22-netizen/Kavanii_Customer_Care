using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record AudienceMember(string RecipientType, Guid RecipientId, string Name, string Address, string Basis);

public sealed record AudienceExclusion(string Name, string? Address, string Reason);

public sealed record AudiencePreview(int Included, int Excluded, IReadOnlyList<AudienceMember> Recipients,
    IReadOnlyList<AudienceExclusion> Exclusions, string? Note);

/// <summary>
/// Works out who a campaign would reach, strictly respecting consent, do-not-contact and unsubscribes. Leads need
/// express consent (with a date and source) for the channel. Customers' business contacts have inferred consent
/// through the existing business relationship, while their account is a trial or a current subscription.
/// </summary>
public sealed class MarketingAudience(BackOfficeDbContext db)
{
    public const int PreviewLimit = 200;

    private static readonly string[] CurrentCustomer =
        [BillingStatuses.Trial, BillingStatuses.Active, BillingStatuses.PastDue];

    public async Task<AudiencePreview> ResolveAsync(MarketingCampaign c, CancellationToken ct)
    {
        if (!CampaignChannels.IsMessage(c.Channel))
            return new AudiencePreview(0, 0, [], [],
                "Ads and social campaigns aren't sent to people from here, so there's no recipient list.");

        var sms = c.Channel == CampaignChannels.Sms;
        var suppressed = (await db.Set<MarketingSuppression>().AsNoTracking()
                .Where(s => s.Kind == (sms ? "phone" : "email")).Select(s => s.Value).ToListAsync(ct))
            .ToHashSet();
        var included = new List<AudienceMember>();
        var excluded = new List<AudienceExclusion>();
        var seen = new HashSet<string>();

        if (c.AudienceKind == "customers")
        {
            var accounts = db.BillingAccounts.AsNoTracking().Where(a => CurrentCustomer.Contains(a.Status));
            if (!string.IsNullOrWhiteSpace(c.PlanCode)) accounts = accounts.Where(a => a.PlanCode == c.PlanCode);
            if (!string.IsNullOrWhiteSpace(c.Specialty))
            {
                var sp = c.Specialty.ToLower();
                accounts = accounts.Where(a => a.Specialty != null && a.Specialty.ToLower() == sp);
            }
            var list = await accounts.Select(a => new { a.Id, a.PracticeName }).ToListAsync(ct);
            var ids = list.Select(a => a.Id).ToList();
            var names = list.ToDictionary(a => a.Id, a => a.PracticeName);
            var contacts = await db.Set<CustomerContact>().AsNoTracking()
                .Where(x => ids.Contains(x.AccountId) && !x.IsArchived).ToListAsync(ct);
            foreach (var x in contacts)
            {
                var label = $"{x.Name} ({names.GetValueOrDefault(x.AccountId)})";
                var address = sms ? Mobile(x.PhoneDigits) : x.Email?.ToLowerInvariant();
                if (address is null)
                {
                    excluded.Add(new AudienceExclusion(label, null, sms ? "No mobile number" : "No email address"));
                    continue;
                }
                if (suppressed.Contains(address)) { excluded.Add(new AudienceExclusion(label, address, "Unsubscribed")); continue; }
                if (!seen.Add(address)) continue;
                included.Add(new AudienceMember("contact", x.Id, label, address, "Inferred: existing customer relationship"));
            }
        }
        else
        {
            var statuses = (c.LeadStatuses ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(LeadStatuses.All.Contains).ToList();
            if (statuses.Count == 0) statuses = [.. LeadStatuses.Open];
            var leads = db.Set<Lead>().AsNoTracking().Where(l => statuses.Contains(l.Status));
            if (!string.IsNullOrWhiteSpace(c.Specialty))
            {
                var sp = c.Specialty.ToLower();
                leads = leads.Where(l => l.Specialty != null && l.Specialty.ToLower() == sp);
            }
            if (!string.IsNullOrWhiteSpace(c.State)) leads = leads.Where(l => l.State == c.State.ToUpper());
            if (!string.IsNullOrWhiteSpace(c.Suburb))
            {
                var sub = c.Suburb.ToLower();
                leads = leads.Where(l => l.Suburb != null && l.Suburb.ToLower() == sub);
            }
            foreach (var l in await leads.OrderBy(l => l.PracticeName).ToListAsync(ct))
            {
                var label = l.ContactName is null ? l.PracticeName : $"{l.ContactName} ({l.PracticeName})";
                var address = sms ? Mobile(l.PhoneDigits) : l.ContactEmail?.ToLowerInvariant();
                var (consent, when, source) = sms
                    ? (l.SmsConsent, l.SmsConsentUtc, l.SmsConsentSource)
                    : (l.EmailConsent, l.EmailConsentUtc, l.EmailConsentSource);
                string? reason =
                    l.Status == LeadStatuses.DoNotContact ? "Do not contact"
                    : l.LinkedAccountId is not null ? "Now a customer (use a customer campaign)"
                    : address is null ? (sms ? "No mobile number" : "No email address")
                    : suppressed.Contains(address) ? "Unsubscribed"
                    : !consent ? "No consent"
                    : when is null || string.IsNullOrWhiteSpace(source) ? "Consent has no date or source"
                    : null;
                if (reason is not null) { excluded.Add(new AudienceExclusion(label, address, reason)); continue; }
                if (!seen.Add(address!)) continue;
                included.Add(new AudienceMember("lead", l.Id, label, address!,
                    $"Express consent {when:d MMM yyyy} ({source})"));
            }
        }
        return new AudiencePreview(included.Count, excluded.Count, included, excluded, null);
    }

    /// <summary>Australian mobiles only (04xxxxxxxx) for SMS.</summary>
    private static string? Mobile(string? digits) => digits is { Length: 10 } d && d.StartsWith("04") ? d : null;
}

/// <summary>Signed, unguessable unsubscribe tokens (ASP.NET Core Data Protection). They don't expire.</summary>
public sealed class UnsubscribeTokens(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Kavanii.Marketing.Unsubscribe.v1");

    public string Create(string kind, string value) => _protector.Protect($"{kind}|{value}");

    public (string Kind, string Value)? Read(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var parts = _protector.Unprotect(token).Split('|', 2);
            return parts.Length == 2 && parts[0] is "email" or "phone" ? (parts[0], parts[1]) : null;
        }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }
}
