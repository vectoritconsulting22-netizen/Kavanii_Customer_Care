using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

public sealed record SalesSignOffRequest(string? SignerRole, bool SpamAct, bool DoNotCallRegisterAct, bool TelemarketingStandard,
    bool CallingHours, bool RecordingNotice, bool ScriptReviewed, string? ScriptVersion, string? Notes);

public sealed record SalesRevokeRequest(string? Reason);

public sealed record SalesCampaignRequest(string? Name, string[]? LeadStatuses, Guid? OwnerId, int? MaxAttempts, int? RetryHours,
    string? Status);

/// <summary>
/// AI sales calls for staff (<c>/api/calls/sales</c>, needs Outbound AI calls). Signing off and revoking the compliance
/// review needs marketing oversight (admins).
/// </summary>
public static class SalesCallEndpoints
{
    public const string SignOffAudit = "calls.sales-sign-off";
    public const string CampaignAudit = "calls.sales-campaign";

    public static void MapSalesCallEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/calls/sales").WithTags("Contact centre: AI sales calls")
            .RequireAuthorization(ContactCentrePolicies.OutboundAi);
        g.MapGet("", Overview);
        g.MapPost("/sign-off", SignOff);
        g.MapPost("/sign-off/revoke", Revoke);
        g.MapPost("/campaigns", CreateCampaign);
        g.MapPut("/campaigns/{id:guid}", UpdateCampaign);
        g.MapPost("/campaigns/{id:guid}/enrol", Enrol);
        g.MapPost("/campaigns/{id:guid}/wash", Wash);
        g.MapPost("/campaigns/{id:guid}/call-next", CallNext);
        g.MapGet("/campaigns/{id:guid}/targets", Targets);
    }

    public static bool CanSignOff(ClaimsPrincipal user) => Perms.Can(user, Perms.MarketingOversight);

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);
    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);
    private static string Name(ClaimsPrincipal user) => ContactCentreEndpoints.StaffName(user);
    private static string? Clean(string? v, int max) =>
        string.IsNullOrWhiteSpace(v) ? null : ContactCentreService.Cut(v.Trim(), max);

    private static async Task<IResult> Overview(ClaimsPrincipal user, BackOfficeDbContext db, ContactCentreService cc,
        IDncrWashClient dncr, CancellationToken ct)
    {
        var latest = await db.Set<SalesCallSignOff>().AsNoTracking().OrderByDescending(s => s.SignedUtc).FirstOrDefaultAsync(ct);
        var (active, locked) = SalesCallRules.Active(latest);
        var automation = await Automation.LoadAsync(db, ct);
        var campaigns = await db.Set<SalesCallCampaign>().AsNoTracking().OrderByDescending(c => c.CreatedUtc).Take(50).ToListAsync(ct);
        var ids = campaigns.Select(c => c.Id).ToList();
        var counts = await db.Set<SalesCallTarget>().AsNoTracking().Where(t => ids.Contains(t.CampaignId))
            .GroupBy(t => new { t.CampaignId, t.State, t.Outcome })
            .Select(x => new { x.Key.CampaignId, x.Key.State, x.Key.Outcome, Count = x.Count() }).ToListAsync(ct);
        var now = cc.Now;
        var washes = await db.Set<DncrWashResult>().AsNoTracking()
            .GroupBy(w => 1)
            .Select(x => new
            {
                Total = x.Count(), Current = x.Count(w => w.ExpiresUtc > now),
                Registered = x.Count(w => w.Registered && w.ExpiresUtc > now), Last = x.Max(w => (DateTime?)w.WashedUtc),
            }).FirstOrDefaultAsync(ct);
        var recent = await RowsAsync(db, db.Set<SalesCallTarget>().AsNoTracking().Where(t => t.LastAttemptUtc != null)
            .OrderByDescending(t => t.LastAttemptUtc).Take(30), now, ct);
        return Results.Ok(new
        {
            signOff = new
            {
                active = active is not null, locked, latest, canSignOff = CanSignOff(user),
                scriptVersion = SalesCallScript.Version,
                script = SalesCallScript.Lines.Select(l => new { key = l.Key, text = l.Text }),
                items = SignOffItems,
            },
            mode = automation.AiSalesCallsMode,
            outboundStopped = automation.StopOutbound,
            switchOn = cc.Options.AiOutboundEnabled,
            twilioConnected = cc.Twilio.IsConfigured,
            aiConnected = cc.Ai.IsConfigured,
            dncr = new
            {
                configured = dncr.IsConfigured, washed = washes?.Total ?? 0, current = washes?.Current ?? 0,
                registered = washes?.Registered ?? 0, lastWashUtc = washes?.Last,
                policy = dncr.IsConfigured
                    ? "Numbers are washed before dialling; a result is valid for 30 days, and numbers on the Register are never called."
                    : "The wash service isn't set up (Settings → Do Not Call Register). Until it is, only leads with recorded express " +
                      "consent to be called can be dialled (the outbound gate requires it for every AI call), and numbers marked " +
                      "Do Not Call never are.",
            },
            campaigns = campaigns.Select(c => new
            {
                c.Id, c.Name, leadStatuses = SalesCallRules.Statuses(c.LeadStatuses), c.OwnerId, c.Status, c.MaxAttempts, c.RetryHours,
                c.CreatedBy, c.CreatedUtc, c.LastDialUtc,
                states = counts.Where(x => x.CampaignId == c.Id).GroupBy(x => x.State).ToDictionary(x => x.Key, x => x.Sum(y => y.Count)),
                outcomes = counts.Where(x => x.CampaignId == c.Id && x.Outcome != null).GroupBy(x => x.Outcome!)
                    .ToDictionary(x => x.Key, x => x.Sum(y => y.Count)),
            }),
            recent,
            callableStatuses = SalesCallRules.CallableStatuses,
            outcomeLabels = SalesCallOutcomes.All.ToDictionary(o => o, SalesCallOutcomes.Label),
            live = await db.Set<SalesCallTarget>().AsNoTracking().AnyAsync(t => t.State == SalesTargetStates.Calling, ct),
        });
    }

    public static readonly object[] SignOffItems =
    [
        new { key = "spamAct", label = "Spam Act 2003", help = "The call identifies Kavanii, and no marketing email or SMS follows without consent." },
        new { key = "doNotCallRegisterAct", label = "Do Not Call Register Act 2006", help = "Numbers are washed (or have recorded consent); registered numbers aren't called." },
        new { key = "telemarketingStandard", label = "Telemarketing and Research Industry Standard 2017", help = "The caller identifies itself and the purpose, gives a way to opt out, and ends the call when asked." },
        new { key = "callingHours", label = "Calling hours", help = "9am to 8pm weekdays and 9am to 5pm Saturday where the person is; never Sunday or national public holidays (state holidays are listed in ContactCentre:PublicHolidays)." },
        new { key = "recordingNotice", label = "Call recording notice by state", help = "If calls are recorded, the notice plays first, which covers all-party consent states." },
        new { key = "scriptReviewed", label = "Script review", help = "The AI's script below was read in full: disclosure, purpose, permission, questions, opt-out and hand-off." },
    ];

    private static async Task<List<object>> RowsAsync(BackOfficeDbContext db, IQueryable<SalesCallTarget> q, DateTime now,
        CancellationToken ct)
    {
        var rows = await q.Join(db.Set<Lead>().AsNoTracking(), t => t.LeadId, l => l.Id, (t, l) => new { t, l })
            .ToListAsync(ct);
        var digits = rows.Select(r => r.l.PhoneDigits).Where(d => d != null).Distinct().ToList();
        var washes = await db.Set<DncrWashResult>().AsNoTracking().Where(w => digits.Contains(w.PhoneDigits)).ToListAsync(ct);
        return rows.Select(r =>
        {
            var w = washes.FirstOrDefault(x => x.PhoneDigits == r.l.PhoneDigits);
            return (object)new
            {
                r.t.Id, r.t.CampaignId, r.t.LeadId, lead = r.l.PracticeName, r.l.ContactName, leadStatus = r.l.Status, leadState = r.l.State,
                r.t.State, r.t.Attempts, r.t.LastAttemptUtc, r.t.NextAttemptUtc, r.t.BlockedReason, r.t.Outcome,
                outcomeLabel = SalesCallOutcomes.Label(r.t.Outcome), r.t.Answers, r.t.Summary, r.t.LastCallId,
                wash = w is null ? "not washed" : w.Registered ? "on the Register" : w.ExpiresUtc > now ? "clear" : "expired",
                washExpiresUtc = w?.ExpiresUtc,
                consent = r.l.CallConsent, r.l.DoNotCall,
            };
        }).ToList();
    }

    private static async Task<IResult> SignOff(SalesSignOffRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!CanSignOff(user)) return Problem(StatusCodes.Status403Forbidden, "Only an admin (marketing oversight) can sign off AI sales calls.");
        if (r is null) return Bad("Complete the sign-off.");
        var role = Clean(r.SignerRole, 100);
        if (role is null) return Bad("Enter your role or title.");
        if (!(r.SpamAct && r.DoNotCallRegisterAct && r.TelemarketingStandard && r.CallingHours && r.RecordingNotice && r.ScriptReviewed))
            return Bad("Confirm every item. Each one must have been reviewed before calls can start.");
        if (r.ScriptVersion != SalesCallScript.Version)
            return Problem(StatusCodes.Status409Conflict, "The script has changed since you opened it. Review it again.");
        var row = new SalesCallSignOff
        {
            SignedById = Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty,
            SignedByName = ContactCentreService.Cut(Name(user), 200), SignerRole = role, SpamAct = true, DoNotCallRegisterAct = true,
            TelemarketingStandard = true, CallingHours = true, RecordingNotice = true, ScriptReviewed = true,
            ScriptVersion = SalesCallScript.Version, Notes = Clean(r.Notes, 2000), SignedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.Set<SalesCallSignOff>().Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SignOffAudit, $"sign-off {row.Id}", AuditStatus.Success,
            $"Signed off as {role}, script {row.ScriptVersion}.");
        return Results.Ok(row);
    }

    private static async Task<IResult> Revoke(SalesRevokeRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!CanSignOff(user)) return Problem(StatusCodes.Status403Forbidden, "Only an admin (marketing oversight) can revoke the sign-off.");
        var latest = await db.Set<SalesCallSignOff>().OrderByDescending(s => s.SignedUtc).FirstOrDefaultAsync(ct);
        if (latest is null || latest.RevokedUtc is not null) return Problem(StatusCodes.Status409Conflict, "There's no sign-off to revoke.");
        latest.RevokedUtc = clock.GetUtcNow().UtcDateTime;
        latest.RevokedBy = ContactCentreService.Cut(Name(user), 200);
        latest.RevokeReason = Clean(r?.Reason, 500);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SignOffAudit, $"sign-off {latest.Id}", AuditStatus.Success,
            $"Revoked{(latest.RevokeReason is { } why ? ": " + why : "")}.");
        return Results.Ok(latest);
    }

    private static async Task<IResult> CreateCampaign(SalesCampaignRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        SalesCallRunner runner, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var name = Clean(r?.Name, 200);
        if (name is null) return Bad("Name the campaign.");
        var statuses = SalesCallRules.Statuses(string.Join(',', r!.LeadStatuses ?? []));
        if (statuses.Count == 0) return Bad("Choose at least one lead status to call (closed and do-not-contact leads can't be called).");
        var now = clock.GetUtcNow().UtcDateTime;
        var c = new SalesCallCampaign
        {
            Name = name, LeadStatuses = string.Join(',', statuses), OwnerId = r.OwnerId,
            MaxAttempts = Math.Clamp(r.MaxAttempts ?? 2, 1, SalesCallRules.MaxAttemptsCap),
            RetryHours = Math.Clamp(r.RetryHours ?? 24, SalesCallRules.MinRetryHours, 24 * 14),
            CreatedBy = ContactCentreService.Cut(Name(user), 200), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<SalesCallCampaign>().Add(c);
        await db.SaveChangesAsync(ct);
        var enrolled = await runner.EnrolAsync(c, ct);
        await audit.WriteStaffAsync(user, CampaignAudit, $"campaign {c.Id}", AuditStatus.Success,
            $"Created \"{c.Name}\" ({c.LeadStatuses}), {enrolled} leads.");
        return Results.Json(new { campaign = c, enrolled }, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateCampaign(Guid id, SalesCampaignRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<SalesCallCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return Problem(StatusCodes.Status404NotFound, "That campaign wasn't found.");
        if (r is null) return Bad("Nothing to change.");
        if (r.Status is { } status)
        {
            if (!SalesCampaignStatuses.All.Contains(status)) return Bad("Choose draft, active, paused or finished.");
            if (status == SalesCampaignStatuses.Active && await SalesCallRules.SignOffAsync(db, ct) is (null, { } locked))
                return Problem(StatusCodes.Status409Conflict, locked);
            c.Status = status;
        }
        if (Clean(r.Name, 200) is { } name) c.Name = name;
        if (r.LeadStatuses is not null)
        {
            var statuses = SalesCallRules.Statuses(string.Join(',', r.LeadStatuses));
            if (statuses.Count == 0) return Bad("Choose at least one lead status to call.");
            c.LeadStatuses = string.Join(',', statuses);
        }
        if (r.MaxAttempts is { } max) c.MaxAttempts = Math.Clamp(max, 1, SalesCallRules.MaxAttemptsCap);
        if (r.RetryHours is { } hours) c.RetryHours = Math.Clamp(hours, SalesCallRules.MinRetryHours, 24 * 14);
        c.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, CampaignAudit, $"campaign {c.Id}", AuditStatus.Success,
            $"Updated \"{c.Name}\": {c.Status}, {c.MaxAttempts} attempts, {c.RetryHours}h apart.");
        return Results.Ok(c);
    }

    private static async Task<IResult> Enrol(Guid id, BackOfficeDbContext db, SalesCallRunner runner, CancellationToken ct)
    {
        var c = await db.Set<SalesCallCampaign>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return Problem(StatusCodes.Status404NotFound, "That campaign wasn't found.");
        return Results.Ok(new { enrolled = await runner.EnrolAsync(c, ct) });
    }

    private static async Task<IResult> Wash(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IDncrWashClient dncr,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!dncr.IsConfigured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The Do Not Call Register wash service isn't set up (Settings → Do Not Call Register).");
        var leadIds = db.Set<SalesCallTarget>().Where(t => t.CampaignId == id && t.State == SalesTargetStates.Pending).Select(t => t.LeadId);
        var digits = await db.Set<Lead>().Where(l => leadIds.Contains(l.Id) && l.PhoneDigits != null).Select(l => l.PhoneDigits!).ToListAsync(ct);
        try
        {
            var (washed, registered) = await DncrWash.WashStaleAsync(db, dncr, digits, Name(user), clock.GetUtcNow().UtcDateTime, ct);
            await audit.WriteStaffAsync(user, CampaignAudit, $"campaign {id}", AuditStatus.Success,
                $"Washed {washed} numbers against the Do Not Call Register; {registered} listed.");
            return Results.Ok(new { washed, registered });
        }
        catch (DncrException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> CallNext(Guid id, ClaimsPrincipal user, SalesCallRunner runner, CancellationToken ct)
    {
        var result = await runner.PlaceNextAsync(id, scheduled: false, Name(user), ct);
        if (!result.Placed)
            return Results.Json(new { title = "No call was placed. " + string.Join(" ", result.Reasons), status = 409, reasons = result.Reasons },
                statusCode: StatusCodes.Status409Conflict);
        return Results.Ok(result);
    }

    private static async Task<IResult> Targets(Guid id, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await RowsAsync(db, db.Set<SalesCallTarget>().AsNoTracking().Where(t => t.CampaignId == id)
            .OrderByDescending(t => t.UpdatedUtc).Take(300), clock.GetUtcNow().UtcDateTime, ct));
}
