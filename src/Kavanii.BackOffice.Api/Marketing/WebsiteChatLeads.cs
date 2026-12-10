using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What a website chat tells the pipeline about a practice (only what the visitor said, cleared of clinical text).</summary>
public sealed record ChatLeadInput(
    string? PracticeName,
    string ContactName,
    string ContactEmail,
    string? Phone,
    string? Specialty,
    string? SizeEstimate,
    string? CurrentSoftware,
    string ChatNumber,
    string? Notes);

public static partial class MarketingEndpoints
{
    internal static readonly ClaimsPrincipal WebsiteChatActor =
        new(new ClaimsIdentity([new Claim(StaffClaims.Name, "Website chat")], "website-chat"));

    public const string WebsiteChatBy = "Website chat";

    /// <summary>
    /// The pipeline side of a qualifying website chat (D4): a chat lead, or the existing lead with the same email or
    /// phone (merged, keeping the richer data), with the visit that brought them and a "chatted" signal. Saves.
    /// Returns the lead.
    /// </summary>
    internal static async Task<Lead> RecordWebsiteChatLeadAsync(BackOfficeDbContext db, AuditLog audit, ChatLeadInput input,
        LeadTouchRequest? touch, DateTime now, CancellationToken ct)
    {
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now, Source = LeadSources.Chat };
        var name = string.IsNullOrWhiteSpace(input.PracticeName) ? $"{input.ContactName} (website chat)" : input.PracticeName;
        if (ApplyLead(lead, new LeadRequest(LeadSources.Chat, name, input.ContactName, input.ContactEmail, input.Phone, null,
                input.Specialty, null, null, null, input.SizeEstimate, input.Notes, input.CurrentSoftware)) is { } error)
            throw new InvalidOperationException(error);
        var (saved, _) = await SaveOrMergeLeadAsync(db, lead, WebsiteChatActor, $"website chat {input.ChatNumber}", audit, now, ct);
        if (touch is not null && HasTouch(touch)) RecordTouch(db, saved, touch, WebsiteChatBy, now);
        RecordSignal(db, saved, IntentSignals.Chat, $"chat {input.ChatNumber}", WebsiteChatBy, now);
        saved.UpdatedUtc = now;
        await RescoreAsync(db, saved, ct);
        await db.SaveChangesAsync(ct);
        return saved;
    }

    /// <summary>Records an intent signal that Kavanii noticed (not a person), re-scores and saves.</summary>
    internal static async Task RecordKavaniiSignalAsync(BackOfficeDbContext db, Lead lead, string kind, string? detail,
        DateTime now, CancellationToken ct)
    {
        RecordSignal(db, lead, kind, detail, WebsiteChatBy, now);
        lead.UpdatedUtc = now;
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Records an intent signal Kavanii noticed in a chat. Doesn't save or re-score.</summary>
    internal static void RecordSignalFromChat(BackOfficeDbContext db, Lead lead, string kind, string? detail, DateTime now) =>
        RecordSignal(db, lead, kind, detail, WebsiteChatBy, now);

    internal static Task RescoreLeadAsync(BackOfficeDbContext db, Lead lead, CancellationToken ct) => RescoreAsync(db, lead, ct);
}
