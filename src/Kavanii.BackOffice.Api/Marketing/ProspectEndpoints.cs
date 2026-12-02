using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- DTOs ----------

public sealed record ProspectDto(Guid Id, Guid CampaignId, string? PlaceId, string Name, string? Address, string? Suburb,
    string? State, string? Postcode, string? Phone, string? Email, string? Website, string? Specialty, double? Rating,
    int? ReviewCount, string SourceName, string SourceUrl, DateTime RetrievedUtc, bool IsSample, string Status,
    string? ReviewedBy, DateTime? ReviewedUtc, string? RejectReason, Guid? LeadId, DateTime? PushedUtc,
    string? ContactCheck, string? ContactCheckNote, IReadOnlyList<string> FoundEmails, IReadOnlyList<string> FoundPhones,
    IReadOnlyList<string> PagesRead, DateTime? ContactCheckedUtc, IReadOnlyList<string> FilledFromWebsite,
    bool CanPush, string? PushBlockedReason);

public sealed record ProspectResearchRequest(Guid? CampaignId, string? Specialty, string? Area, double? Latitude,
    double? Longitude, double? RadiusKm, string? PageToken, bool? Sample);

public sealed record ProspectUpdateRequest(string? Email, string? Phone);

public sealed record ProspectRejectRequest(string? Reason);

public sealed record ProspectBulkRequest(Guid? CampaignId, IReadOnlyList<Guid>? Ids, string? Action, string? Reason);

public sealed record ProspectBulkRow(Guid Id, bool Ok, string? Result, string? Error);

public static class ProspectAuditActions
{
    public const string Research = "marketing.prospect.research";
    public const string Update = "marketing.prospect.update";
    public const string Approve = "marketing.prospect.approve";
    public const string Reject = "marketing.prospect.reject";
    public const string Contacts = "marketing.prospect.contacts";
    public const string Push = "marketing.prospect.push";
    public const string LeadMerge = "marketing.lead.merge";
    public const string LeadSignal = "marketing.lead.signal";
    public const string LeadTouch = "marketing.lead.touch";
    public const string LeadHandover = "marketing.lead.handover";
    public const string LeadNextAction = "marketing.lead.next-action";
}

/// <summary>
/// Prospect review: research results for a campaign become prospects (each with its source and when it was
/// retrieved), a person reviews them (edit, approve, reject), contact details are looked up on the practice's own
/// website, and only approved prospects with an email or phone are pushed to the leads list. Research and pushes go
/// through <see cref="ICampaignGate"/>, so a paused or unapproved campaign stops them.
/// </summary>
public static partial class MarketingEndpoints
{
    public const int MaxBulk = 50;

    internal static void MapProspectEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/prospects", Prospects);
        manage.MapPost("/prospects/research", ResearchProspects);
        manage.MapPut("/prospects/{id:guid}", UpdateProspect);
        manage.MapPost("/prospects/{id:guid}/approve", ApproveProspect);
        manage.MapPost("/prospects/{id:guid}/reject", RejectProspect);
        manage.MapPost("/prospects/{id:guid}/find-contacts", FindProspectContacts);
        manage.MapPost("/prospects/{id:guid}/push", PushProspect);
        manage.MapPost("/prospects/bulk", BulkProspects);
    }

    // ---------- Rules ----------

    /// <summary>The Google Maps link for a place: the prospect's source.</summary>
    public static string PlaceSourceUrl(string placeId) =>
        "https://www.google.com/maps/place/?q=place_id:" + Uri.EscapeDataString(placeId);

    /// <summary>A prospect from a Places result, or null when the result has no source (no Place ID): those are dropped.</summary>
    public static Prospect? ProspectFromPlace(PlaceResult p, Guid campaignId, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(p.PlaceId) || string.IsNullOrWhiteSpace(p.Name)) return null;
        var row = new Prospect { CampaignId = campaignId, PlaceId = p.PlaceId, CreatedUtc = now };
        ApplyPlace(row, p, now);
        return row;
    }

    private static void ApplyPlace(Prospect row, PlaceResult p, DateTime now)
    {
        row.Name = Clean(p.Name, 300) ?? row.Name;
        row.Address = Clean(p.Address, 500);
        row.Suburb = Clean(p.Suburb, 100);
        row.State = Clean(p.State, 10);
        row.Postcode = Clean(p.Postcode, 10);
        row.Latitude = p.Latitude;
        row.Longitude = p.Longitude;
        row.Phone ??= Clean(p.Phone, 40);
        row.Website = Clean(p.Website, 500);
        row.Specialty = MarketingRules.GuessSpecialty(p.Name, p.Types);
        row.Rating = p.Rating;
        row.ReviewCount = p.ReviewCount;
        row.SourceName = ProspectSources.GooglePlaces;
        row.SourceUrl = PlaceSourceUrl(p.PlaceId);
        row.RetrievedUtc = now;
        row.UpdatedUtc = now;
    }

    /// <summary>Why this prospect can't be pushed to a lead yet, or null when it can (the campaign is checked separately).</summary>
    public static string? CannotPush(Prospect p)
    {
        if (p.Status == ProspectStatuses.Pushed) return "This prospect is already a lead.";
        if (p.IsSample) return "Sample rows are for trying the screen out; they can't become leads.";
        if (p.Status != ProspectStatuses.Approved) return "Approve this prospect before pushing it to the leads list.";
        if (string.IsNullOrWhiteSpace(p.Email) && string.IsNullOrWhiteSpace(p.Phone))
            return "Add an email or phone number before pushing it to the leads list.";
        return null;
    }

    private static List<string> SplitList(string? value, char separator = ',') =>
        string.IsNullOrWhiteSpace(value) ? [] : value.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static ProspectDto ProspectDtoOf(Prospect p)
    {
        var blocked = CannotPush(p);
        return new ProspectDto(p.Id, p.CampaignId, p.PlaceId, p.Name, p.Address, p.Suburb, p.State, p.Postcode, p.Phone,
            p.Email, p.Website, p.Specialty, p.Rating, p.ReviewCount, p.SourceName, p.SourceUrl, p.RetrievedUtc, p.IsSample,
            p.Status, p.ReviewedBy, p.ReviewedUtc, p.RejectReason, p.LeadId, p.PushedUtc, p.ContactCheck,
            p.ContactCheckNote, SplitList(p.FoundEmails), SplitList(p.FoundPhones), SplitList(p.PagesRead, '\n'),
            p.ContactCheckedUtc, SplitList(p.FilledFromWebsite), blocked is null, blocked);
    }

    private static IResult GateRefused(CampaignGateResult gate) => Results.Problem(
        title: gate.Reason ?? "This campaign doesn't allow that right now.", statusCode: gate.Status is >= 400 ? gate.Status : 409,
        extensions: new Dictionary<string, object?> { ["code"] = "campaign_blocked" });

    // ---------- List ----------

    private static async Task<IResult> Prospects(Guid? campaignId, string? status, string? q, BackOfficeDbContext db,
        CancellationToken ct)
    {
        if (campaignId is not { } cid) return Bad("Choose a campaign.");
        var query = db.Set<Prospect>().AsNoTracking().Where(p => p.CampaignId == cid);
        var counts = await query.GroupBy(p => p.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        if (Clean(status, 20) is { } st) query = query.Where(p => p.Status == st);
        if (Clean(q, 100)?.ToLowerInvariant() is { } text)
            query = query.Where(p => p.Name.ToLower().Contains(text) || (p.Suburb != null && p.Suburb.ToLower().Contains(text)));
        var rows = await query.OrderBy(p => p.Status == ProspectStatuses.Pending ? 0 : p.Status == ProspectStatuses.Approved ? 1 : 2)
            .ThenBy(p => p.Name).Take(500).ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(ProspectDtoOf).ToList(),
            counts = ProspectStatuses.All.ToDictionary(x => x, x => counts.FirstOrDefault(c => c.Status == x)?.Count ?? 0),
        });
    }

    // ---------- Research ----------

    private static readonly (string Name, string Suburb, string State, string Postcode, string Specialty)[] SampleRows =
    [
        ("Sample Harbourside Physiotherapy", "Sydney", "NSW", "2000", "physiotherapy"),
        ("Sample Northside Podiatry", "Chatswood", "NSW", "2067", "podiatry"),
        ("Sample Bayside Chiropractic", "Brighton", "VIC", "3186", "chiropractic"),
        ("Sample River City Psychology", "Brisbane City", "QLD", "4000", "psychology"),
        ("Sample Swan Valley Osteopathy", "Midland", "WA", "6056", "osteopathy"),
    ];

    private static async Task<IResult> ResearchProspects(ProspectResearchRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, MarketingSettings s, PlacesClient places, ICampaignGate gate, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (request?.CampaignId is not { } campaignId || campaignId == Guid.Empty) return Bad("Choose a campaign.");
        var check = await gate.CheckAsync(campaignId, null, ct);
        if (!check.Allowed) return GateRefused(check);
        var now = Now(clock);

        if (request.Sample == true)
        {
            var existingSamples = await db.Set<Prospect>().Where(p => p.CampaignId == campaignId && p.IsSample)
                .Select(p => p.Name).ToListAsync(ct);
            var added = new List<Prospect>();
            foreach (var (name, suburb, state, postcode, kind) in SampleRows)
            {
                if (existingSamples.Contains(name)) continue;
                var row = new Prospect
                {
                    CampaignId = campaignId, Name = name, Suburb = suburb, State = state, Postcode = postcode,
                    Specialty = kind, SourceName = ProspectSources.Sample, SourceUrl = "sample:kavanii-practice-data",
                    IsSample = true, RetrievedUtc = now, CreatedUtc = now, UpdatedUtc = now,
                };
                db.Set<Prospect>().Add(row);
                added.Add(row);
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, ProspectAuditActions.Research, $"campaign {campaignId}", AuditStatus.Success,
                $"{added.Count} sample rows");
            return Results.Ok(new
            {
                items = added.Select(ProspectDtoOf).ToList(), added = added.Count, updated = 0, dropped = 0,
                skippedCustomers = 0, nextPageToken = (string?)null,
            });
        }

        var specialty = Clean(request.Specialty, 100);
        var area = Clean(request.Area, 200);
        if (specialty is null) return Bad("Choose a specialty, for example physiotherapy.");
        if (area is null && (request.Latitude is null || request.Longitude is null))
            return Bad("Enter a suburb or postcode, or a location and radius.");
        if (request.RadiusKm is { } r && r is <= 0 or > 50) return Bad("The radius is 1 to 50 km.");

        return await Google(async () =>
        {
            var query = area is null ? $"{specialty} practice" : $"{specialty} practice in {area}, Australia";
            var result = await places.SearchAsync(s, query, request.Latitude, request.Longitude, request.RadiusKm,
                request.PageToken, ct);
            var index = await MarketingRules.CustomerIndexAsync(db, ct);
            var ids = result.Places.Select(p => p.PlaceId).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
            var existing = await db.Set<Prospect>().Where(p => p.CampaignId == campaignId && p.PlaceId != null && ids.Contains(p.PlaceId))
                .ToDictionaryAsync(p => p.PlaceId!, ct);
            int added = 0, updated = 0, dropped = 0, customers = 0;
            var rows = new List<Prospect>();
            foreach (var found in result.Places)
            {
                if (index.Match(found.Name, found.Phone, found.Website) is not null) { customers++; continue; }
                if (existing.TryGetValue(found.PlaceId ?? "", out var row))
                {
                    if (row.Status is ProspectStatuses.Pending or ProspectStatuses.Approved) ApplyPlace(row, found, now);
                    updated++;
                    rows.Add(row);
                    continue;
                }
                if (ProspectFromPlace(found, campaignId, now) is not { } fresh) { dropped++; continue; }
                db.Set<Prospect>().Add(fresh);
                existing[fresh.PlaceId!] = fresh;
                rows.Add(fresh);
                added++;
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, ProspectAuditActions.Research, $"campaign {campaignId}", AuditStatus.Success,
                Clean($"{specialty} | {area} | {added} added, {updated} updated, {dropped} dropped, {customers} customers skipped", 500));
            return Results.Ok(new
            {
                items = rows.Select(ProspectDtoOf).ToList(), added, updated, dropped, skippedCustomers = customers,
                nextPageToken = result.NextPageToken,
            });
        });
    }

    // ---------- Review ----------

    private static async Task<IResult> UpdateProspect(Guid id, ProspectUpdateRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<Prospect>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prospect");
        if (p.Status == ProspectStatuses.Pushed) return Problem(StatusCodes.Status409Conflict, "This prospect is already a lead; edit the lead instead.");
        var email = LeadQualification.NormaliseEmail(Clean(request?.Email, 254));
        if (email is not null && (!email.Contains('@') || email.Contains(' ') || email.StartsWith('@') || email.EndsWith('@')))
            return Bad("That email address doesn't look right.");
        var phone = Clean(request?.Phone, 40);
        if (phone is not null && PhoneNumbers.Normalise(phone) is not { Length: >= 8 })
            return Bad("That phone number doesn't look right.");
        p.Email = email;
        p.Phone = phone;
        p.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.Update, $"prospect {p.Id}", AuditStatus.Success);
        return Results.Ok(ProspectDtoOf(p));
    }

    private static async Task<IResult> ApproveProspect(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactFinder finder, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<Prospect>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prospect");
        if (await ApproveAsync(db, p, user, finder, audit, Now(clock), ct) is { } error)
            return Problem(StatusCodes.Status409Conflict, error);
        return Results.Ok(ProspectDtoOf(p));
    }

    /// <summary>Approves and then looks up contact details on the practice's website. Returns an error, or null.</summary>
    private static async Task<string?> ApproveAsync(BackOfficeDbContext db, Prospect p, ClaimsPrincipal user,
        ContactFinder finder, AuditLog audit, DateTime now, CancellationToken ct)
    {
        if (p.Status == ProspectStatuses.Pushed) return "This prospect is already a lead.";
        if (p.Status == ProspectStatuses.Approved) return null;
        p.Status = ProspectStatuses.Approved;
        p.ReviewedBy = StaffName(user);
        p.ReviewedUtc = now;
        p.RejectReason = null;
        p.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.Approve, $"prospect {p.Id}", AuditStatus.Success);
        if (p.ContactCheckedUtc is null && !string.IsNullOrWhiteSpace(p.Website) && !p.IsSample)
            await FindContactsAsync(db, p, user, finder, audit, now, ct);
        return null;
    }

    private static async Task<IResult> RejectProspect(Guid id, ProspectRejectRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<Prospect>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prospect");
        if (Reject(p, user, Clean(request?.Reason, 500), Now(clock)) is { } error) return Problem(StatusCodes.Status409Conflict, error);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.Reject, $"prospect {p.Id}", AuditStatus.Success);
        return Results.Ok(ProspectDtoOf(p));
    }

    private static string? Reject(Prospect p, ClaimsPrincipal user, string? reason, DateTime now)
    {
        if (p.Status == ProspectStatuses.Pushed) return "This prospect is already a lead.";
        p.Status = ProspectStatuses.Rejected;
        p.ReviewedBy = StaffName(user);
        p.ReviewedUtc = now;
        p.RejectReason = reason;
        p.UpdatedUtc = now;
        return null;
    }

    // ---------- Contact finder ----------

    private static async Task<IResult> FindProspectContacts(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactFinder finder, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<Prospect>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prospect");
        if (p.Status is ProspectStatuses.Pushed or ProspectStatuses.Rejected)
            return Problem(StatusCodes.Status409Conflict, "Only prospects still being reviewed can be checked.");
        if (p.IsSample) return Problem(StatusCodes.Status409Conflict, "Sample rows have no real website to check.");
        await FindContactsAsync(db, p, user, finder, audit, Now(clock), ct);
        return Results.Ok(ProspectDtoOf(p));
    }

    /// <summary>Reads the practice's website, records what was found and which pages were read, and fills only blank fields.</summary>
    internal static async Task FindContactsAsync(BackOfficeDbContext db, Prospect p, ClaimsPrincipal user,
        ContactFinder finder, AuditLog audit, DateTime now, CancellationToken ct)
    {
        var result = await finder.FindAsync(p.Website, ct);
        var filled = new List<string>();
        if (string.IsNullOrWhiteSpace(p.Email) && result.BestEmail(p.Website) is { } email)
        {
            p.Email = Clean(email, 254);
            filled.Add("email");
        }
        if (string.IsNullOrWhiteSpace(p.Phone) && result.BestPhone is { } phone)
        {
            p.Phone = Clean(phone, 40);
            filled.Add("phone");
        }
        p.ContactCheck = result.Outcome;
        p.ContactCheckNote = Clean(result.Note + (filled.Count > 0 ? $" Filled the blank {string.Join(" and ", filled)}." : ""), 1000);
        p.FoundEmails = Clean(string.Join(", ", result.Emails), 2000);
        p.FoundPhones = Clean(string.Join(", ", result.Phones), 1000);
        p.PagesRead = Clean(string.Join('\n', result.PagesRead), 4000);
        p.ContactCheckedUtc = now;
        var all = SplitList(p.FilledFromWebsite).Union(filled).ToList();
        p.FilledFromWebsite = all.Count == 0 ? null : string.Join(",", all);
        p.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.Contacts, $"prospect {p.Id}", AuditStatus.Success,
            $"{result.Outcome}, {result.PagesRead.Count} pages, filled {(filled.Count == 0 ? "nothing" : string.Join("+", filled))}");
    }

    // ---------- Push to a lead ----------

    private static async Task<IResult> PushProspect(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<Prospect>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prospect");
        var outcome = await PushAsync(db, p, user, gate, audit, Now(clock), ct);
        if (outcome.Error is { } e) return outcome.Gate is { } g ? GateRefused(g) : Problem(outcome.Status, e);
        return Results.Ok(new { prospect = ProspectDtoOf(p), result = outcome.Result, leadId = p.LeadId });
    }

    private sealed record PushOutcome(string? Result, string? Error = null, int Status = 409, CampaignGateResult? Gate = null);

    private static async Task<PushOutcome> PushAsync(BackOfficeDbContext db, Prospect p, ClaimsPrincipal user,
        ICampaignGate gate, AuditLog audit, DateTime now, CancellationToken ct)
    {
        if (CannotPush(p) is { } why) return new PushOutcome(null, why);
        var check = await gate.CheckAsync(p.CampaignId, null, ct);
        if (!check.Allowed) return new PushOutcome(null, check.Reason ?? "The campaign doesn't allow this.", check.Status, check);
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(p.Name, p.Phone, p.Website, p.Email) is not null)
            return new PushOutcome(null, "This practice is already a customer, so it can't be a lead.");

        var incoming = new Lead
        {
            Source = LeadSources.Places, PlaceId = p.PlaceId, PracticeName = p.Name, ContactEmail = p.Email,
            ContactPhone = p.Phone, PhoneDigits = PhoneNumbers.Normalise(p.Phone), Website = p.Website,
            Specialty = p.Specialty, Suburb = p.Suburb, State = p.State, Postcode = p.Postcode, Latitude = p.Latitude,
            Longitude = p.Longitude, Rating = p.Rating, ReviewCount = p.ReviewCount, SourceCampaignId = p.CampaignId,
            Channel = AttributionChannels.Research, FirstTouchUtc = now,
            OwnerId = user.IsInRole(nameof(StaffRole.Sales)) ? StaffId(user) : null, CreatedUtc = now, UpdatedUtc = now,
        };
        var (lead, merged) = await SaveOrMergeLeadAsync(db, incoming, user, $"campaign research ({check.CampaignName})",
            audit, now, ct);
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Touch, Code = AttributionChannels.Research, CreatedBy = StaffName(user),
            UtmCampaign = Clean(check.CampaignName, 200), OccurredUtc = now,
            Detail = Clean($"Found by research for the campaign \"{check.CampaignName}\". Source: {p.SourceUrl} (retrieved {p.RetrievedUtc:yyyy-MM-dd HH:mm} UTC).", 1000),
        });
        p.Status = ProspectStatuses.Pushed;
        p.LeadId = lead.Id;
        p.PushedUtc = now;
        p.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ProspectAuditActions.Push, $"prospect {p.Id}", AuditStatus.Success,
            $"{(merged ? "merged into" : "created")} lead {lead.Id}");
        return new PushOutcome(merged ? "merged" : "created");
    }

    // ---------- Bulk ----------

    private static async Task<IResult> BulkProspects(ProspectBulkRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, ContactFinder finder, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var action = request?.Action;
        if (action is not ("approve" or "reject" or "push" or "find-contacts"))
            return Bad("Choose approve, reject, push or find contacts.");
        List<Prospect> rows;
        if (action == "find-contacts" && request!.Ids is not { Count: > 0 })
        {
            // "Find contacts for approved": every approved prospect in the campaign that hasn't been checked.
            if (request.CampaignId is not { } cid) return Bad("Choose a campaign.");
            rows = await db.Set<Prospect>().Where(p => p.CampaignId == cid && p.Status == ProspectStatuses.Approved &&
                                                       p.ContactCheckedUtc == null && p.Website != null && !p.IsSample)
                .OrderBy(p => p.Name).Take(MaxBulk).ToListAsync(ct);
        }
        else
        {
            var ids = request!.Ids?.Distinct().ToList() ?? [];
            if (ids.Count == 0) return Bad("Choose at least one prospect.");
            if (ids.Count > MaxBulk) return Bad($"Choose at most {MaxBulk} prospects at a time.");
            rows = await db.Set<Prospect>().Where(p => ids.Contains(p.Id)).ToListAsync(ct);
        }

        var now = Now(clock);
        var results = new List<ProspectBulkRow>();
        foreach (var p in rows)
        {
            switch (action)
            {
                case "approve":
                    var error = await ApproveAsync(db, p, user, finder, audit, now, ct);
                    results.Add(new ProspectBulkRow(p.Id, error is null, error is null ? p.Status : null, error));
                    break;
                case "reject":
                    var rejectError = Reject(p, user, Clean(request.Reason, 500), now);
                    if (rejectError is null)
                    {
                        await db.SaveChangesAsync(ct);
                        await audit.WriteStaffAsync(user, ProspectAuditActions.Reject, $"prospect {p.Id}", AuditStatus.Success);
                    }
                    results.Add(new ProspectBulkRow(p.Id, rejectError is null, rejectError is null ? p.Status : null, rejectError));
                    break;
                case "push":
                    var pushed = await PushAsync(db, p, user, gate, audit, now, ct);
                    results.Add(new ProspectBulkRow(p.Id, pushed.Error is null, pushed.Result, pushed.Error));
                    break;
                default:
                    if (p.IsSample || p.Status is ProspectStatuses.Pushed or ProspectStatuses.Rejected)
                    {
                        results.Add(new ProspectBulkRow(p.Id, false, null, "Only real prospects still being reviewed can be checked."));
                        break;
                    }
                    await FindContactsAsync(db, p, user, finder, audit, now, ct);
                    results.Add(new ProspectBulkRow(p.Id, true, p.ContactCheck, null));
                    break;
            }
        }
        return Results.Ok(new
        {
            results, done = results.Count(r => r.Ok), failed = results.Count(r => !r.Ok),
            items = rows.Select(ProspectDtoOf).ToList(),
        });
    }
}
