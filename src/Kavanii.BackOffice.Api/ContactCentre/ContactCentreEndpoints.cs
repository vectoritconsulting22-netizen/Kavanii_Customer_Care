using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.PracticeAccess;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// The contact centre for staff (<c>/api/calls</c>, Support, Sales, Admin and Platform Owner): the browser softphone's
/// token, live queues, the screen pop, Verify caller, a ticket from a call, outcomes, call history, call-backs and missed
/// calls; plus Twilio's webhooks (<see cref="ContactCentreWebhooks"/>).
/// </summary>
public static class ContactCentreEndpoints
{
    public const int MaxNotes = 4000;
    public const int MaxCodeTries = 3;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan LiveWindow = TimeSpan.FromHours(4);

    public static void MapContactCentreEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/calls").WithTags("Contact centre").RequireAuthorization(ContactCentrePolicies.Calls);
        g.MapGet("/status", Status);
        g.MapGet("/token", Token);
        g.MapGet("/live", Live);
        g.MapGet("", List);
        g.MapGet("/agents", Agents);
        g.MapPost("/presence", Presence);
        g.MapGet("/callbacks", Callbacks);
        g.MapPost("/callbacks/{id:guid}/done", CallbackDone);
        g.MapPost("/dial", Dial);
        g.MapGet("/{id:guid}", Detail);
        g.MapGet("/{id:guid}/pop", Pop);
        g.MapPost("/{id:guid}/outcome", Outcome);
        g.MapPost("/{id:guid}/seen", Seen);
        g.MapPost("/{id:guid}/hold", Hold);
        g.MapPost("/{id:guid}/transfer", Transfer);
        g.MapPost("/{id:guid}/to-ai", ToAi);
        g.MapPost("/{id:guid}/verify", Verify);
        g.MapPost("/{id:guid}/verify/send-code", SendCode);
        g.MapPost("/{id:guid}/verify/code", CheckCode);
        g.MapPost("/{id:guid}/ticket", TicketFromCall);

        var sales = app.MapGroup("/api/calls").WithTags("Contact centre")
            .RequireAuthorization(ContactCentrePolicies.OutboundAi);
        sales.MapPost("/ai-outbound", AiOutbound);
        sales.MapGet("/consent", GetConsent);
        sales.MapPost("/consent", SetConsent);

        app.MapSalesCallEndpoints();
        app.MapContactCentreWebhooks();
    }

    // ---------- Helpers ----------

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);
    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);
    private static IResult Conflict(string message) => Problem(StatusCodes.Status409Conflict, message);
    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That call wasn't found.");
    private static IResult NotConnected() =>
        Problem(StatusCodes.Status503ServiceUnavailable, "Twilio isn't connected on this server.");

    internal static Guid StaffId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty;

    internal static string StaffName(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Name)?.Value ?? "Kavanii staff";

    private static Task<CallRecord?> CallAsync(BackOfficeDbContext db, Guid id, CancellationToken ct) =>
        db.Set<CallRecord>().FirstOrDefaultAsync(c => c.Id == id, ct);

    internal static async Task<List<CallRowDto>> RowsAsync(BackOfficeDbContext db, IReadOnlyList<CallRecord> calls,
        CancellationToken ct)
    {
        var accountIds = calls.Where(c => c.AccountId != null).Select(c => c.AccountId!.Value).Distinct().ToList();
        var accounts = accountIds.Count == 0
            ? []
            : await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => new { a.PracticeName, a.OrgNumber }, ct);
        var ticketIds = calls.Where(c => c.TicketId != null).Select(c => c.TicketId!.Value).Distinct().ToList();
        var tickets = ticketIds.Count == 0
            ? []
            : (await db.SupportTickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
                .Select(t => new { t.Id, t.Reference, t.Number }).ToListAsync(ct))
            .ToDictionary(t => t.Id, t => t.Reference ?? TicketNumbers.Format(t.Number));

        return calls.Select(c =>
        {
            var a = c.AccountId is { } aid && accounts.TryGetValue(aid, out var x) ? x : null;
            var label = a is null ? null
                : c.Verified ? "verified on this call"
                : c.Direction == CallDirections.Outbound && c.RelatedType is not null ? "chosen by staff"
                : "matched by number, not verified";
            return new CallRowDto(c.Id, c.Direction, c.From, E164.Display(c.From), c.To, E164.Display(c.To), c.State,
                c.Handler, c.OnHold, c.Queue, c.Outcome, c.Notes, c.StaffId, c.StaffName, c.AccountId, a?.PracticeName,
                a is null ? null : OrgNumbers.Format(a.OrgNumber), label, c.StartedUtc, c.AnsweredUtc, c.EndedUtc,
                c.DurationSeconds, c.TicketId, c.TicketId is { } tid ? tickets.GetValueOrDefault(tid) : null, c.Verified,
                c.VerifiedBy, c.RecordingUrl, !string.IsNullOrEmpty(c.TranscriptText), c.AiSummary, c.RelatedType,
                c.RelatedId);
        }).ToList();
    }

    private static async Task<CallRowDto> RowAsync(BackOfficeDbContext db, CallRecord c, CancellationToken ct) =>
        (await RowsAsync(db, [c], ct))[0];

    // ---------- Status, token, presence ----------

    private static IResult Status(ClaimsPrincipal user, ContactCentreService cc)
    {
        var t = cc.Twilio;
        return Results.Ok(new ContactCentreStatusDto(t.IsConfigured, t.Missing(), t.SupportNumber, t.SalesNumber,
            t.RecordCalls, t.Transcribe, cc.Options.AiFirst, cc.Ai.IsConfigured, cc.Options.AiOutboundEnabled, cc.IsOpen,
            cc.Hours.ToDto().Text, TwilioAccessToken.Identity(StaffId(user)), CallQueues.All,
            ContactCentrePolicies.CanUseOutboundAi(user)));
    }

    /// <summary>A Voice access token for this staff member's browser (never logged).</summary>
    private static IResult Token(ClaimsPrincipal user, ContactCentreService cc, TimeProvider clock)
    {
        var t = cc.Twilio;
        if (!t.IsConfigured) return NotConnected();
        var now = clock.GetUtcNow();
        var identity = TwilioAccessToken.Identity(StaffId(user));
        var token = TwilioAccessToken.CreateVoiceToken(t, identity, now);
        return Results.Ok(new VoiceTokenDto(token, identity, (now + TwilioAccessToken.DefaultLifetime).UtcDateTime,
            t.CallerIdForSales));
    }

    /// <summary>Available or away for calls. Shares the support presence (an available Support agent also gets chats).</summary>
    private static async Task<IResult> Presence(PresenceRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, CancellationToken ct)
    {
        var status = (request?.Status ?? "").Trim().ToLowerInvariant();
        if (status is not (AgentStatuses.Available or AgentStatuses.Away)) return Bad("Status must be available or away.");
        var me = StaffId(user);
        var row = await db.SupportAgentPresence.FirstOrDefaultAsync(p => p.StaffUserId == me, ct);
        if (row is null)
        {
            row = new SupportAgentPresence { StaffUserId = me };
            db.SupportAgentPresence.Add(row);
        }
        var changed = row.Status != status;
        row.Status = status;
        row.LastSeenUtc = cc.Now;
        if (changed) row.UpdatedUtc = cc.Now;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { status });
    }

    private static async Task<List<Guid>> AvailableAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now - SupportDesk.OnlineWindow;
        return await (from p in db.SupportAgentPresence.AsNoTracking()
                      join s in db.StaffUsers.AsNoTracking().Where(Perms.Any(Perms.CallsUse)) on p.StaffUserId equals s.Id
                      where p.Status == AgentStatuses.Available && p.LastSeenUtc >= since && s.IsActive
                      select s.Id).ToListAsync(ct);
    }

    /// <summary>Who a call can be transferred to.</summary>
    private static async Task<IResult> Agents(BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var available = (await AvailableAsync(db, cc.Now, ct)).ToHashSet();
        var staff = await db.StaffUsers.AsNoTracking().Where(s => s.IsActive).Where(Perms.Any(Perms.CallsUse))
            .OrderBy(s => s.Name).ToListAsync(ct);
        return Results.Ok(new
        {
            items = staff.Select(s => new StaffOptionDto(s.Id, s.Name, s.Role.ToString(), available.Contains(s.Id)))
                .OrderByDescending(s => s.Available).ThenBy(s => s.Name).ToList(),
        });
    }

    // ---------- Live, history, detail ----------

    private static async Task<IResult> Live(ClaimsPrincipal user, BackOfficeDbContext db, ContactCentreService cc,
        CancellationToken ct)
    {
        var now = cc.Now;
        var since = now - LiveWindow;
        var me = StaffId(user);
        var live = await db.Set<CallRecord>().AsNoTracking()
            .Where(c => c.StartedUtc >= since && CallStates.Live.Contains(c.State))
            .OrderBy(c => c.StartedUtc).Take(100).ToListAsync(ct);
        var queues = CallQueues.All.Select(q => new QueueCountDto(q,
            live.Count(c => c.Queue == q && c.State == CallStates.Queued && !c.OnHold))).ToList();
        var incoming = live.Where(c => c.Direction == CallDirections.Inbound && !c.OnHold &&
                                       (c.State == CallStates.Queued ||
                                        (c.State == CallStates.Ringing && c.Handler == CallHandlers.Person) ||
                                        (c.Handler == CallHandlers.Ai && c.State == CallStates.InProgress)))
            .Take(20).ToList();
        var mine = live.Where(c => c.StaffId == me && (c.State == CallStates.InProgress || c.OnHold ||
                                                      (c.Direction == CallDirections.Outbound && c.State == CallStates.Ringing)))
            .ToList();
        var weekAgo = now.AddDays(-7);
        var missed = await db.Set<CallRecord>().AsNoTracking()
            .Where(c => c.Direction == CallDirections.Inbound && c.StartedUtc >= weekAgo &&
                        (c.State == CallStates.Missed || c.State == CallStates.Voicemail) &&
                        c.MissedSeenUtc == null && c.Outcome == null)
            .OrderByDescending(c => c.StartedUtc).Take(20).ToListAsync(ct);
        var presence = await db.SupportAgentPresence.AsNoTracking().Where(p => p.StaffUserId == me)
            .Select(p => new { p.Status, p.LastSeenUtc }).FirstOrDefaultAsync(ct);
        var available = await AvailableAsync(db, now, ct);
        return Results.Ok(new LiveDto(cc.Twilio.IsConfigured, queues, await RowsAsync(db, incoming, ct),
            await RowsAsync(db, mine, ct), await RowsAsync(db, missed, ct), available.Count,
            presence is { Status: AgentStatuses.Available } p && p.LastSeenUtc >= now - SupportDesk.OnlineWindow
                ? AgentStatuses.Available : AgentStatuses.Away));
    }

    private static async Task<IResult> List(ClaimsPrincipal user, BackOfficeDbContext db, string? direction, string? state,
        string? outcome, string? search, bool? mine, Guid? accountId, int? page, int? pageSize, CancellationToken ct)
    {
        var query = db.Set<CallRecord>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(direction))
        {
            var d = direction.Trim().ToLowerInvariant();
            if (d is not (CallDirections.Inbound or CallDirections.Outbound)) return Bad("Direction must be inbound or outbound.");
            query = query.Where(c => c.Direction == d);
        }
        if (!string.IsNullOrWhiteSpace(state))
        {
            var s = state.Trim().ToLowerInvariant();
            if (!CallStates.All.Contains(s)) return Bad("Choose a call state from the list.");
            query = query.Where(c => c.State == s);
        }
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            var o = outcome.Trim().ToLowerInvariant();
            if (o == "none") query = query.Where(c => c.Outcome == null);
            else if (!CallOutcomes.IsValid(o)) return Bad("Choose an outcome from the list.");
            else query = query.Where(c => c.Outcome == o);
        }
        if (mine == true)
        {
            var me = StaffId(user);
            query = query.Where(c => c.StaffId == me);
        }
        if (accountId is { } acc) query = query.Where(c => c.AccountId == acc);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            var e164 = E164.From(text);
            var lower = text.ToLowerInvariant();
            var accounts = db.BillingAccounts.Where(a => a.PracticeName.ToLower().Contains(lower)).Select(a => a.Id);
            query = query.Where(c => (e164 != null && (c.From == e164 || c.To == e164)) ||
                                     (c.AccountId != null && accounts.Contains(c.AccountId.Value)));
        }
        var size = Math.Clamp(pageSize ?? 50, 1, 100);
        var number = Math.Max(1, page ?? 1);
        var total = await query.CountAsync(ct);
        var rows = await query.OrderByDescending(c => c.StartedUtc).Skip((number - 1) * size).Take(size).ToListAsync(ct);
        return Results.Ok(new CallPageDto(await RowsAsync(db, rows, ct), total, number, size));
    }

    private static async Task<IResult> Detail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var c = await db.Set<CallRecord>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var events = await db.Set<CallEvent>().AsNoTracking().Where(e => e.CallId == id).OrderBy(e => e.Id).Take(200)
            .Select(e => new CallEventDto(e.Kind, e.Status, e.Detail, e.OccurredUtc)).ToListAsync(ct);
        var sms = await db.Set<CallSms>().AsNoTracking().Where(s => s.CallId == id).OrderBy(s => s.CreatedUtc)
            .Select(s => new CallSmsDto(s.To, s.State, s.Error, s.CreatedUtc)).ToListAsync(ct);
        return Results.Ok(new CallDetailDto(await RowAsync(db, c, ct), events, await TurnsAsync(db, id, ct), sms,
            c.TranscriptText));
    }

    private static async Task<List<AiTurnDto>> TurnsAsync(BackOfficeDbContext db, Guid callId, CancellationToken ct) =>
        await db.Set<CallAiTurn>().AsNoTracking().Where(t => t.CallId == callId).OrderBy(t => t.Id)
            .Select(t => new AiTurnDto(t.Turn, t.CallerText, t.AgentText, t.Action, t.Reason, t.OccurredUtc)).ToListAsync(ct);

    // ---------- Screen pop ----------

    /// <summary>
    /// Who might be calling: customers with a contact on the number (marked "matched by number, not verified" until Verify
    /// caller passes), their open tickets, known issues for their modules, and recent calls and chats.
    /// </summary>
    private static async Task<IResult> Pop(Guid id, BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var c = await db.Set<CallRecord>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound();
        var phone = c.Direction == CallDirections.Inbound ? c.From : c.To;
        var matches = await cc.MatchAsync(phone, ct);
        var accounts = matches.Select(m => m.Account).ToList();
        if (c.AccountId is { } chosen && accounts.All(a => a.Id != chosen) &&
            await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == chosen, ct) is { } extra)
            accounts.Add(extra);
        accounts = accounts.DistinctBy(a => a.Id).ToList();
        foreach (var a in accounts.Where(a => a.OrgNumber == null)) a.OrgNumber = await OrgNumberAssigner.EnsureAsync(db, a.Id, ct);

        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, ct);
        var managerIds = accounts.Where(a => a.AccountManagerId != null).Select(a => a.AccountManagerId!.Value).ToList();
        var managers = await db.StaffUsers.AsNoTracking().Where(s => managerIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var verifications = await db.Set<CallVerification>().AsNoTracking().Where(v => v.CallId == id).ToListAsync(ct);

        var popMatches = accounts.Select(a =>
        {
            var contact = matches.FirstOrDefault(m => m.Account.Id == a.Id)?.Contact;
            var verified = c.Verified && c.AccountId == a.Id;
            var label = verified ? $"verified on this call by {c.VerifiedBy}"
                : contact is null ? "chosen by staff, not verified"
                : "matched by number, not verified";
            return new PopMatchDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName,
                a.PlanCode is { } pc ? plans.GetValueOrDefault(pc, pc) : null, a.Status,
                a.AccountManagerId is { } m ? managers.GetValueOrDefault(m) : null, contact?.Name,
                contact is null ? null : ContactRoles.Label(contact.Role), label, verified, $"#/customers/{a.Id}");
        }).ToList();

        var practiceIds = accounts.Select(a => (Guid?)a.PracticeId).ToList();
        var open = await db.SupportTickets.AsNoTracking()
            .Where(t => practiceIds.Contains(t.PracticeId) && TicketStatuses.Active.Contains(t.Status))
            .OrderByDescending(t => t.UpdatedUtc).Take(20).ToListAsync(ct);
        var openDtos = open.Select(t => new PopTicketDto(t.Id, t.NumberText, t.Subject, t.Status,
            TicketStatuses.Label(t.Status), t.Module ?? t.ProductName, t.UpdatedUtc, $"#/support/tickets/{t.Id}")).ToList();

        // Known issues for the modules their tickets are about; with none known, the latest active ones.
        var modules = open.Select(t => t.Module ?? t.ProductName).Where(m => !string.IsNullOrWhiteSpace(m))
            .Select(m => m!.Trim().ToLower()).Distinct().ToList();
        var issueQuery = db.Set<KbArticle>().AsNoTracking().Where(a => a.Kind == KbKinds.KnownIssue &&
            a.IssueState == KbIssueStates.Active && a.PublishedVersion != null && a.Status != KbStatuses.Archived);
        var forModules = modules.Count > 0 &&
                         await issueQuery.AnyAsync(a => a.Module != null && modules.Contains(a.Module.ToLower()), ct);
        if (forModules) issueQuery = issueQuery.Where(a => a.Module != null && modules.Contains(a.Module.ToLower()));
        var issues = await issueQuery.OrderByDescending(a => a.UpdatedUtc).Take(5)
            .Select(a => new PopIssueDto(a.Id, a.PublishedTitle ?? a.Title, a.Module, a.UpdatedUtc)).ToListAsync(ct);

        var interactions = new List<PopInteractionDto>();
        var accountIds = accounts.Select(a => (Guid?)a.Id).ToList();
        var previous = await db.Set<CallRecord>().AsNoTracking()
            .Where(x => x.Id != id && (x.From == phone || x.To == phone || accountIds.Contains(x.AccountId)))
            .OrderByDescending(x => x.StartedUtc).Take(5).ToListAsync(ct);
        interactions.AddRange(previous.Select(x => new PopInteractionDto("call", x.StartedUtc,
            $"{(x.Direction == CallDirections.Inbound ? "Call in" : "Call out")}: {x.State}" +
            (x.Outcome is null ? "" : $", {x.Outcome}"), x.Notes ?? x.AiSummary, null)));
        var chats = await db.SupportChats.AsNoTracking().Where(ch => practiceIds.Contains(ch.PracticeId))
            .Join(db.SupportTickets.AsNoTracking(), ch => ch.TicketId, t => t.Id, (ch, t) => new { ch, t })
            .OrderByDescending(x => x.ch.StartedUtc).Take(5).ToListAsync(ct);
        interactions.AddRange(chats.Select(x => new PopInteractionDto("chat", x.ch.StartedUtc,
            $"Chat {x.t.NumberText}", x.t.Subject, $"#/chats/{x.ch.Id}")));

        var note = c.Verified ? $"Caller verified on this call by {c.VerifiedBy}." : ContactCentreService.NotVerifiedNote;
        return Results.Ok(new ScreenPopDto(await RowAsync(db, c, ct), note, popMatches, openDtos, issues, forModules,
            interactions.OrderByDescending(i => i.WhenUtc).Take(8).ToList(), await TurnsAsync(db, id, ct),
            verifications.Select(VerificationOf).ToList()));
    }

    // ---------- Outcome, seen ----------

    private static async Task<IResult> Outcome(Guid id, OutcomeRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        var outcome = (request?.Outcome ?? "").Trim().ToLowerInvariant();
        if (!CallOutcomes.IsValid(outcome))
            return Bad("Outcome must be answered, voicemail, no-answer, wrong-number or follow-up.");
        var notes = (request?.Notes ?? "").Trim();
        if (notes.Length > MaxNotes) return Bad($"Notes can be up to {MaxNotes:N0} characters.");
        c.Outcome = outcome;
        c.Notes = notes.Length == 0 ? null : PatientDataMask.Mask(notes, out _);
        c.MissedSeenUtc ??= cc.Now;
        c.StaffId ??= StaffId(user);
        c.StaffName ??= StaffName(user);
        cc.AddEvent(c, "outcome", outcome, $"Outcome set by {StaffName(user)}.");
        await db.SaveChangesAsync(ct);
        // Never the notes' text in the audit log.
        await cc.AuditStaffAsync(user, c, CallAuditActions.Outcome, $"Call outcome: {outcome}.", ct);
        return Results.Ok(await RowAsync(db, c, ct));
    }

    private static async Task<IResult> Seen(Guid id, BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        c.MissedSeenUtc ??= cc.Now;
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    // ---------- Click-to-call ----------

    /// <summary>
    /// Makes the outbound call's record; the browser then connects with <c>{ To, CallRecordId }</c> and Twilio dials from
    /// the sales number. <c>relatedType</c> customer|trial|lead and <c>relatedId</c> link it to where it was made from.
    /// </summary>
    private static async Task<IResult> Dial(DialRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, CancellationToken ct)
    {
        if (!cc.Twilio.IsConfigured) return NotConnected();
        var to = E164.From(request?.Phone);
        if (to is null) return Bad("That phone number doesn't look right. Use a format like 0412 345 678 or +61 412 345 678.");
        var relatedType = string.IsNullOrWhiteSpace(request?.RelatedType) ? null : request!.RelatedType!.Trim().ToLowerInvariant();
        if (relatedType is not null && !CallRelatedTypes.IsValid(relatedType)) return Bad("relatedType must be customer, trial or lead.");
        var relatedId = string.IsNullOrWhiteSpace(request?.RelatedId) ? null : request!.RelatedId!.Trim();
        if (relatedId is { Length: > 100 }) return Bad("relatedId is too long.");

        Guid? accountId = null;
        if (relatedType is CallRelatedTypes.Customer or CallRelatedTypes.Trial && Guid.TryParse(relatedId, out var rid) &&
            await db.BillingAccounts.AnyAsync(a => a.Id == rid || a.PracticeId == rid, ct))
            accountId = await db.BillingAccounts.Where(a => a.Id == rid || a.PracticeId == rid).Select(a => a.Id).FirstAsync(ct);
        if (accountId is null)
        {
            var matches = (await cc.MatchAsync(to, ct)).Select(m => m.Account.Id).Distinct().ToList();
            if (matches.Count == 1) accountId = matches[0];
        }

        var now = cc.Now;
        var c = new CallRecord
        {
            Direction = CallDirections.Outbound, From = cc.Twilio.CallerIdForSales, To = to, AccountId = accountId,
            RelatedType = relatedType, RelatedId = relatedId,
            LeadRef = relatedType == CallRelatedTypes.Lead ? relatedId : null,
            StaffId = StaffId(user), StaffName = StaffName(user),
            Queue = user.IsInRole(nameof(StaffRole.Sales)) ? CallQueues.Sales : CallQueues.Support,
            State = CallStates.Ringing, StartedUtc = now, UpdatedUtc = now,
        };
        db.Set<CallRecord>().Add(c);
        cc.AddEvent(c, "dial", "requested", $"Click-to-call by {StaffName(user)}.");
        await db.SaveChangesAsync(ct);
        await cc.AuditStaffAsync(user, c, CallAuditActions.Outbound, $"Outbound call to {E164.Display(to)}.", ct);
        return Results.Json(new DialDto(c.Id, to, c.From), statusCode: StatusCodes.Status201Created);
    }

    // ---------- Hold, transfer, AI ----------

    private static IResult? LiveInbound(CallRecord c)
    {
        if (c.Direction != CallDirections.Inbound || string.IsNullOrEmpty(c.TwilioCallSid))
            return Conflict("Hold and transfer work on incoming calls. On an outgoing call, use mute.");
        if (CallStates.IsFinal(c.State)) return Conflict("That call has ended.");
        return null;
    }

    private static async Task<IResult> Hold(Guid id, HoldRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, CancellationToken ct)
    {
        if (!cc.Twilio.IsConfigured) return NotConnected();
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        if (LiveInbound(c) is { } problem) return problem;
        var queue = CallQueues.HoldQueue(c.Id);
        if (request?.Hold == true)
        {
            var twiml = new Twiml().Say("Please hold for a moment.")
                .Enqueue(queue, cc.CallUrl("/webhooks/twilio/queue/done", c.Id), cc.CallUrl("/webhooks/twilio/hold-wait", c.Id));
            try
            {
                await cc.Gateway.UpdateCallAsync(c.TwilioCallSid!, twiml.ToString(), ct);
            }
            catch (TwilioException e)
            {
                return Problem(StatusCodes.Status502BadGateway, e.Message);
            }
            c.OnHold = true;
            cc.AddEvent(c, "hold", "on", $"Put on hold by {StaffName(user)}.");
            await db.SaveChangesAsync(ct);
        }
        // Taking it back: the browser connects to "queue:<hold queue>"; the answered webhook clears OnHold.
        return Results.Ok(new { onHold = c.OnHold, resume = "queue:" + queue });
    }

    private static async Task<IResult> Transfer(Guid id, TransferRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        if (!cc.Twilio.IsConfigured) return NotConnected();
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        if (LiveInbound(c) is { } problem) return problem;

        Twiml twiml;
        string detail;
        if (request?.StaffId is { } staffId)
        {
            var target = await db.StaffUsers.AsNoTracking().Where(Perms.Any(Perms.CallsUse))
                .FirstOrDefaultAsync(s => s.Id == staffId && s.IsActive, ct);
            if (target is null) return Bad("Choose an active Support, Sales, Admin or Platform Owner staff member.");
            twiml = new Twiml().Say("Transferring you now.").Add(new System.Xml.Linq.XElement("Dial",
                new System.Xml.Linq.XAttribute("timeout", 20),
                new System.Xml.Linq.XAttribute("action", cc.CallUrl("/webhooks/twilio/transfer/done", c.Id)),
                new System.Xml.Linq.XAttribute("method", "POST"),
                new System.Xml.Linq.XElement("Client", TwilioAccessToken.Identity(target.Id))));
            c.StaffId = target.Id;
            c.StaffName = target.Name;
            detail = $"Transferred to {target.Name} by {StaffName(user)}.";
        }
        else
        {
            var queue = (request?.Queue ?? "").Trim().ToLowerInvariant();
            if (!CallQueues.IsValid(queue)) return Bad("Choose the support or sales queue, or a person.");
            twiml = new Twiml().Say("Transferring you now. Please hold.")
                .Enqueue(queue, cc.CallUrl("/webhooks/twilio/queue/done", c.Id), cc.CallUrl("/webhooks/twilio/queue/wait", c.Id));
            c.Queue = queue;
            c.State = CallStates.Queued;
            detail = $"Transferred to the {queue} queue by {StaffName(user)}.";
        }
        try
        {
            await cc.Gateway.UpdateCallAsync(c.TwilioCallSid!, twiml.ToString(), ct);
        }
        catch (TwilioException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
        c.OnHold = false;
        cc.AddEvent(c, "transfer", null, detail);
        await db.SaveChangesAsync(ct);
        await cc.AuditStaffAsync(user, c, CallAuditActions.Transfer, detail, ct);
        return Results.Ok(await RowAsync(db, c, ct));
    }

    /// <summary>"Send to AI agent": the ringing or waiting caller goes to the AI phone agent.</summary>
    private static async Task<IResult> ToAi(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, ContactCentreService cc,
        CancellationToken ct)
    {
        if (!cc.Twilio.IsConfigured) return NotConnected();
        if (!cc.Ai.IsConfigured) return Conflict("AI isn't connected on this server, so the AI agent can't take calls.");
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        if (LiveInbound(c) is { } problem) return problem;
        try
        {
            await cc.Gateway.UpdateCallAsync(c.TwilioCallSid!,
                new Twiml().Redirect(cc.CallUrl("/webhooks/twilio/ai/start", c.Id)).ToString(), ct);
        }
        catch (TwilioException e)
        {
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
        cc.AddEvent(c, "ai", "sent", $"Sent to the AI agent by {StaffName(user)}.");
        await db.SaveChangesAsync(ct);
        return Results.Ok(await RowAsync(db, c, ct));
    }

    // ---------- Verify caller ----------

    private static VerificationDto VerificationOf(CallVerification v) => new(v.AccountId, v.NameConfirmed, v.AbnConfirmed,
        v.AbnUnavailable, v.CodeHash is not null, v.CodeSentToMasked, v.CodeHash is null ? null : v.CodeExpiresUtc,
        Math.Max(0, MaxCodeTries - v.CodeTries), v.CodeConfirmed, IsVerified(v));

    private static bool IsVerified(CallVerification v) => v.NameConfirmed && (v.AbnConfirmed || v.AbnUnavailable) && v.CodeConfirmed;

    private static async Task<(CallRecord? Call, CallVerification? Row, BillingAccount? Account, IResult? Problem)> VerificationAsync(
        Guid id, Guid? accountId, BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var c = await CallAsync(db, id, ct);
        if (c is null) return (null, null, null, NotFound());
        var aid = accountId ?? c.AccountId;
        if (aid is null) return (c, null, null, Bad("Choose which customer the caller says they're from."));
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == aid, ct);
        if (account is null) return (c, null, null, Problem(StatusCodes.Status404NotFound, "That customer wasn't found."));
        var row = await db.Set<CallVerification>().FirstOrDefaultAsync(v => v.CallId == c.Id && v.AccountId == account.Id, ct);
        if (row is null)
        {
            row = new CallVerification { CallId = c.Id, AccountId = account.Id, CreatedUtc = cc.Now, UpdatedUtc = cc.Now };
            db.Set<CallVerification>().Add(row);
        }
        return (c, row, account, null);
    }

    private static string Digits(string? v) => new((v ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>Name on the account (staff tick it) and the ABN's last 3 digits (compared here against Kavanii's summary).</summary>
    private static async Task<IResult> Verify(Guid id, VerifyRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, KavaniiServiceClient kavanii, CancellationToken ct)
    {
        var (c, v, account, problem) = await VerificationAsync(id, request?.AccountId, db, cc, ct);
        if (problem is not null) return problem;
        if (request?.NameOnAccount == true) v!.NameConfirmed = true;

        if (!kavanii.IsConfigured) v!.AbnUnavailable = true;
        else if (!string.IsNullOrWhiteSpace(request?.AbnLast3) && !v!.AbnConfirmed)
        {
            var given = Digits(request.AbnLast3);
            if (given.Length != 3) return Bad("Type the last 3 digits of the ABN.");
            string abn;
            try
            {
                abn = Digits((await kavanii.GetPracticeSummaryAsync(account!.PracticeId, ct))?.Abn);
            }
            catch (KavaniiServiceException e)
            {
                return Problem(StatusCodes.Status502BadGateway, e.Message);
            }
            if (abn.Length < 3) v.AbnUnavailable = true;
            else if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(abn[^3..]), Encoding.ASCII.GetBytes(given)))
            {
                await db.SaveChangesAsync(ct);
                await cc.AuditStaffAsync(user, c!, CallAuditActions.Verified, "Verify caller: ABN digits didn't match.", ct);
                return Bad("Those aren't the last 3 digits of the practice's ABN.");
            }
            else v.AbnConfirmed = true;
        }
        v!.UpdatedUtc = cc.Now;
        await db.SaveChangesAsync(ct);
        return Results.Ok(VerificationOf(v));
    }

    /// <summary>
    /// Emails a 6-digit code to the owner on the account (the CRM's owner contact, else Kavanii's practice master). Stored
    /// as an HMAC keyed by the verification id, the same way Practice access does; never logged or returned.
    /// </summary>
    private static async Task<IResult> SendCode(Guid id, VerifyRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, KavaniiServiceClient kavanii, IEmailSender email, IOptionsMonitor<EmailOptions> emailOptions,
        CancellationToken ct)
    {
        var (c, v, account, problem) = await VerificationAsync(id, request?.AccountId, db, cc, ct);
        if (problem is not null) return problem;
        if (!kavanii.IsConfigured) v!.AbnUnavailable = true;
        if (!v!.NameConfirmed || !(v.AbnConfirmed || v.AbnUnavailable))
        {
            await db.SaveChangesAsync(ct);
            return Conflict("Confirm the name on the account and the ABN's last 3 digits first.");
        }

        var owner = await db.Set<CustomerContact>().AsNoTracking()
            .Where(x => x.AccountId == account!.Id && !x.IsArchived && x.Role == ContactRoles.Owner && x.Email != null)
            .OrderByDescending(x => x.IsPrimary).Select(x => new { x.Name, x.Email }).FirstOrDefaultAsync(ct);
        string? to = owner?.Email, toName = owner?.Name;
        if (to is null && kavanii.IsConfigured)
        {
            try
            {
                var master = (await kavanii.GetPracticeOwnersAsync(account!.PracticeId, ct))?.Owners.FirstOrDefault(o => o.IsMaster);
                to = master?.Email;
                toName = master?.Name;
            }
            catch (KavaniiServiceException e)
            {
                return Problem(StatusCodes.Status502BadGateway, e.Message);
            }
        }
        if (string.IsNullOrWhiteSpace(to) || !SupportText.LooksLikeEmail(to))
        {
            await db.SaveChangesAsync(ct);
            return Conflict("There's no owner email on this customer, so no code can be sent. Ask a team lead how to verify this caller.");
        }

        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        v.CodeHash = PracticeAccessEndpoints.HashCode(v.Id, code);
        v.CodeExpiresUtc = cc.Now + CodeLifetime;
        v.CodeTries = 0;
        v.CodeSentToMasked = PracticeAccessEndpoints.MaskEmail(to);
        v.UpdatedUtc = cc.Now;
        var text =
            $"Hi {toName ?? "there"},\n\n" +
            $"Someone on the phone to Kavanii is asking about {account!.PracticeName}'s account.\n\n" +
            $"If that's you or someone you trust, they can read this code to us: {code}\n\n" +
            "It works once and expires in 10 minutes. Kavanii will never ask for your password.\n\n" +
            "If you don't know about this call, don't share the code, and reply to this email so we can check.\n\nKavanii Support";
        try
        {
            await email.SendAsync(new OutboundEmail(to, toName, "Your Kavanii verification code", text,
                $"<call-verify-{Guid.NewGuid():N}@{emailOptions.CurrentValue.MessageIdDomain}>", null), ct);
        }
        catch (Exception e) when (e is SmtpException or InvalidOperationException or IOException)
        {
            return Problem(StatusCodes.Status502BadGateway, "The code email couldn't be sent. Try again in a minute.");
        }
        await db.SaveChangesAsync(ct);
        await cc.AuditStaffAsync(user, c!, PracticeAccessAuditActions.CodeSent,
            $"Verify caller: 6-digit code emailed to the owner ({v.CodeSentToMasked}), valid 10 minutes.", ct);
        return Results.Ok(VerificationOf(v));
    }

    private static async Task<IResult> CheckCode(Guid id, VerifyCodeBody? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var (c, v, account, problem) = await VerificationAsync(id, request?.AccountId, db, cc, ct);
        if (problem is not null) return problem;
        if (v!.CodeHash is null || v.CodeExpiresUtc is not { } expires) return Conflict("Send the code first.");
        if (v.CodeTries >= MaxCodeTries) return Conflict("Too many wrong codes. Send a new one.");
        if (cc.Now >= expires) return Conflict("That code has expired. Send a new one.");
        var given = Digits(request?.Code);
        if (given.Length != 6) return Bad("Type the 6-digit code.");
        var hash = PracticeAccessEndpoints.HashCode(v.Id, given);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(v.CodeHash)))
        {
            v.CodeTries++;
            await db.SaveChangesAsync(ct);
            return Bad($"That code isn't right. {Math.Max(0, MaxCodeTries - v.CodeTries)} tries left.");
        }
        v.CodeConfirmed = true;
        v.CodeHash = null;
        v.UpdatedUtc = cc.Now;
        if (IsVerified(v))
        {
            c!.Verified = true;
            c.VerifiedBy = StaffName(user);
            c.AccountId = account!.Id;
            cc.AddEvent(c, "verify", "verified", $"Caller verified by {c.VerifiedBy}.");
        }
        await db.SaveChangesAsync(ct);
        if (c!.Verified)
            await cc.AuditStaffAsync(user, c, CallAuditActions.Verified,
                "Caller verified: name on account" + (v.AbnConfirmed ? ", ABN digits" : "") + " and emailed code.", ct);
        return Results.Ok(VerificationOf(v));
    }

    // ---------- Ticket from this call ----------

    private static async Task<IResult> TicketFromCall(Guid id, TicketFromCallRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ContactCentreService cc, CancellationToken ct)
    {
        var c = await CallAsync(db, id, ct);
        if (c is null) return NotFound();
        if (c.TicketId is not null) return Conflict("This call already has a ticket.");
        var summary = (request?.Summary ?? "").Trim();
        if (summary.Length == 0) return Bad("Write a short summary of the call.");
        if (summary.Length > MaxNotes) return Bad($"The summary can be up to {MaxNotes:N0} characters.");
        var module = string.IsNullOrWhiteSpace(request?.Module) ? null : request!.Module!.Trim();
        if (request?.AccountId is { } aid && !await db.BillingAccounts.AnyAsync(a => a.Id == aid, ct))
            return Problem(StatusCodes.Status404NotFound, "That customer wasn't found.");

        var firstLine = summary.Split('\n')[0].Trim();
        var subject = (module is null ? "" : module + ": ") + (firstLine.Length <= 150 ? firstLine : firstLine[..150] + "…");
        var verifiedNote = c.Verified ? $"Caller verified by {c.VerifiedBy}." : ContactCentreService.NotVerifiedNote;
        var ticket = await cc.CreateTicketAsync(c, request?.AccountId, subject,
            $"Phone call ({E164.Display(c.Direction == CallDirections.Inbound ? c.From : c.To)}). {verifiedNote}\n\n{summary}",
            module, new AgentRef(StaffId(user), StaffName(user)), ct);
        await cc.AuditStaffAsync(user, c, CallAuditActions.Ticket, $"Ticket {ticket.NumberText} made from a phone call.", ct);

        var smsState = "not-sent";
        if (request?.SendSms != false)
        {
            var sms = await cc.SendTicketSmsAsync(c, ticket, ct);
            smsState = sms?.State ?? (cc.Twilio.IsConfigured ? "not-a-mobile" : "not-connected");
        }
        var assignee = ticket.AssigneeId is { } sid
            ? await db.StaffUsers.AsNoTracking().Where(s => s.Id == sid).Select(s => s.Name).FirstOrDefaultAsync(ct)
            : null;
        return Results.Json(new TicketFromCallDto(ticket.Id, ticket.NumberText, assignee, smsState),
            statusCode: StatusCodes.Status201Created);
    }

    // ---------- Call-backs ----------

    private static async Task<IResult> Callbacks(BackOfficeDbContext db, string? state, ClaimsPrincipal user,
        CancellationToken ct)
    {
        var query = db.Set<CallbackRequest>().AsNoTracking();
        var me = StaffId(user);
        query = (state ?? "open").Trim().ToLowerInvariant() switch
        {
            "done" => query.Where(c => c.DoneUtc != null),
            "mine" => query.Where(c => c.DoneUtc == null && c.AssigneeId == me),
            _ => query.Where(c => c.DoneUtc == null),
        };
        var rows = await query.OrderBy(c => c.CreatedUtc).Take(100)
            .Join(db.SupportTickets.AsNoTracking(), c => c.TicketId, t => t.Id, (c, t) => new { c, t.Reference, t.Number })
            .ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.Select(x => new CallbackRowDto(x.c.Id, x.c.TicketId, x.Reference ?? TicketNumbers.Format(x.Number),
                x.c.Name, x.c.Phone, E164.From(x.c.Phone), x.c.PreferredTime, x.c.Note, x.c.RequestedBy, x.c.CreatedUtc,
                x.c.PracticeId)).ToList(),
        });
    }

    private static async Task<IResult> CallbackDone(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, Audit.AuditLog audit, CancellationToken ct)
    {
        var row = await db.Set<CallbackRequest>().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (row is null) return Problem(StatusCodes.Status404NotFound, "That call-back wasn't found.");
        if (row.DoneUtc is null)
        {
            row.DoneUtc = cc.Now;
            row.DoneBy = StaffName(user);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, SupportAuditActions.Callback, row.TicketId.ToString(),
                Audit.AuditStatus.Success, "Call-back marked done.");
        }
        return Results.NoContent();
    }

    // ---------- Outbound AI (off by default) ----------

    private static async Task<IResult> AiOutbound(AiOutboundRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, IOutboundConsentSource consents, CancellationToken ct)
    {
        var e164 = E164.From(request?.Phone);
        var digits = Customers.PhoneNumbers.Normalise(e164) ?? "";
        var relatedType = request?.RelatedType?.Trim().ToLowerInvariant();
        var consent = digits.Length == 0 ? null : await consents.GetAsync(relatedType, request?.RelatedId, digits, ct);
        var gate = OutboundAiGate.Check(cc.Options.AiOutboundEnabled, consent, e164, request?.TimeZone, cc.Now,
            OutboundAiGate.Holidays(cc.Options.PublicHolidays));
        if (await Marketing.Automation.StoppedAsync(db, Marketing.AutomationStops.Outbound, ct) is { } stopped)
            gate = gate with { Allowed = false, Reasons = [.. gate.Reasons, stopped] };
        if (gate.Allowed && !cc.Twilio.IsConfigured) return NotConnected();
        if (gate.Allowed && !cc.Ai.IsConfigured)
            gate = gate with { Allowed = false, Reasons = ["AI isn't connected on this server."] };
        if (!gate.Allowed)
            return Results.Json(new { title = "This AI call can't be made.", status = 409, reasons = gate.Reasons },
                statusCode: StatusCodes.Status409Conflict);

        var now = cc.Now;
        var c = new CallRecord
        {
            Direction = CallDirections.Outbound, From = cc.Twilio.CallerIdForSales, To = e164!, Handler = CallHandlers.Ai,
            RelatedType = CallRelatedTypes.IsValid(relatedType) ? relatedType : null, RelatedId = request?.RelatedId,
            LeadRef = relatedType == CallRelatedTypes.Lead ? request?.RelatedId : null, StaffId = StaffId(user),
            StaffName = StaffName(user), Queue = CallQueues.Sales, State = CallStates.Ringing, StartedUtc = now,
            UpdatedUtc = now,
        };
        db.Set<CallRecord>().Add(c);
        await db.SaveChangesAsync(ct);
        try
        {
            c.TwilioCallSid = await cc.Gateway.CreateCallAsync(e164!, c.From, cc.CallUrl("/webhooks/twilio/ai/outbound", c.Id),
                cc.Url("/webhooks/twilio/status"), ct);
        }
        catch (TwilioException e)
        {
            c.State = CallStates.Failed;
            await db.SaveChangesAsync(ct);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
        cc.AddEvent(c, "dial", "ai-outbound", "Outbound AI call started.");
        await db.SaveChangesAsync(ct);
        await cc.AuditStaffAsync(user, c, CallAuditActions.AiOutbound,
            $"Outbound AI call to {E164.Display(e164)} (consent recorded {consent?.ConsentUtc:yyyy-MM-dd}).", ct);
        return Results.Json(await RowAsync(db, c, ct), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> GetConsent(string? phone, BackOfficeDbContext db, CancellationToken ct)
    {
        var digits = Customers.PhoneNumbers.Normalise(phone);
        if (digits is not { Length: >= 8 }) return Bad("Enter a phone number.");
        var row = await db.Set<CallConsent>().AsNoTracking().FirstOrDefaultAsync(c => c.PhoneDigits == digits, ct);
        return Results.Ok(row is null
            ? new ConsentDto(digits, false, null, null, false)
            : new ConsentDto(digits, row.Consent, row.ConsentUtc, row.ConsentSource, row.DoNotCall));
    }

    private static async Task<IResult> SetConsent(ConsentRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ContactCentreService cc, Audit.AuditLog audit, CancellationToken ct)
    {
        var digits = Customers.PhoneNumbers.Normalise(request?.Phone);
        if (request is null || digits is not { Length: >= 8 }) return Bad("Enter a phone number.");
        var source = (request.Source ?? "").Trim();
        if (request.Consent && source.Length == 0) return Bad("Say where the consent was given (for example the web form).");
        if (source.Length > 200) return Bad("The source can be up to 200 characters.");
        var row = await db.Set<CallConsent>().FirstOrDefaultAsync(c => c.PhoneDigits == digits, ct);
        if (row is null)
        {
            row = new CallConsent { PhoneDigits = digits };
            db.Set<CallConsent>().Add(row);
        }
        if (request.Consent && !row.Consent) row.ConsentUtc = cc.Now;
        if (!request.Consent) row.ConsentUtc = null;
        row.Consent = request.Consent;
        row.ConsentSource = source.Length == 0 ? null : source;
        row.DoNotCall = request.DoNotCall;
        row.UpdatedBy = StaffName(user);
        row.UpdatedUtc = cc.Now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, CallAuditActions.Consent, $"phone ending {digits[^3..]}", Audit.AuditStatus.Success,
            $"Call consent {(row.Consent ? "recorded" : "cleared")}{(row.DoNotCall ? ", Do Not Call" : "")}.");
        return Results.Ok(new ConsentDto(digits, row.Consent, row.ConsentUtc, row.ConsentSource, row.DoNotCall));
    }
}
