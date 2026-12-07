using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Notices;

public sealed record NoticeTemplateDto(int Version, string Title, string Message, string Link, string CreatedBy, DateTime CreatedUtc);

public sealed record NoticeRuleDto(string Trigger, string Name, string When, bool Enabled, string Severity, string[] Channels,
    int? Days, string? DaysLabel, bool Manual, int TemplateVersion, NoticeTemplateDto Template, int Versions, string UpdatedBy,
    DateTime UpdatedUtc);

public sealed record UpdateNoticeRuleRequest(bool? Enabled, string? Severity, string[]? Channels, int? Days);

public sealed record NoticeTemplateRequest(string? Title, string? Message, string? Link);

public sealed record NoticePreviewRequest(string? Trigger, string? Title, string? Message, string? Link);

public sealed record NoticePreviewDto(string Title, string Message, string Link, string? Problem);

public sealed record NoticeDeliveryDto(string Channel, string? UserId, string? Address, string Status, string? Detail, int Attempts,
    DateTime UpdatedUtc);

public sealed record NoticeSendDto(long Id, string NoticeId, Guid AccountId, string PracticeName, string Trigger, string TriggerName,
    string Severity, string[] Channels, int TemplateVersion, string Title, string Message, string Link, string? Route, string Status,
    string StatusLabel, int Attempts, DateTime? NextAttemptUtc, DateTime? SentUtc, string? LastError, string CreatedBy,
    DateTime CreatedUtc, bool CanResend, IReadOnlyList<NoticeDeliveryDto> Deliveries);

public sealed record NoticeSendPage(IReadOnlyList<NoticeSendDto> Items, int Total, int Page, int PageSize);

public sealed record NoticesHeldRequest(bool Held, string? Reason);

/// <summary>Staff: notice rules and wording, the send log, resending, and holding notices back for a practice.</summary>
public static class NoticeEndpoints
{
    public const int PageSize = 50;

    public static void MapNoticeEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/billing/notices").WithTags("Billing: notices").RequireAuthorization(Perms.Policy(Perms.NoticesView));
        view.MapGet("/rules", Rules);
        view.MapGet("/rules/{trigger}/templates", Templates);
        view.MapPost("/preview", Preview);
        view.MapGet("/sends", Sends);
        view.MapGet("/sends/{id:long}", Send);
        view.MapPost("/sends/{id:long}/refresh", Refresh);

        var edit = app.MapGroup("/api/billing").WithTags("Billing: notices").RequireAuthorization(Perms.Policy(Perms.NoticesEdit));
        edit.MapPut("/notices/rules/{trigger}", UpdateRule);
        edit.MapPost("/notices/rules/{trigger}/templates", NewTemplate);
        edit.MapPost("/notices/sends/{id:long}/resend", Resend);
        edit.MapPost("/notices/run", Run);
        edit.MapPut("/accounts/{id:guid}/notices-held", SetHeld);
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static async Task<IResult> Rules(BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await NoticeService.EnsureRulesAsync(db, clock.GetUtcNow().UtcDateTime, ct);
        var rules = await db.Set<NoticeRule>().AsNoTracking().ToDictionaryAsync(r => r.Trigger, ct);
        var templates = await db.Set<NoticeTemplate>().AsNoTracking().ToListAsync(ct);
        var list = new List<NoticeRuleDto>();
        foreach (var info in NoticeTriggers.All)
        {
            if (!rules.TryGetValue(info.Key, out var rule)) continue;
            var mine = templates.Where(t => t.Trigger == info.Key).ToList();
            var current = mine.FirstOrDefault(t => t.Version == rule.TemplateVersion) ?? mine.OrderByDescending(t => t.Version).First();
            list.Add(ToDto(info, rule, current, mine.Count));
        }
        return Results.Ok(list);
    }

    private static NoticeRuleDto ToDto(NoticeTriggerInfo info, NoticeRule rule, NoticeTemplate template, int versions) =>
        new(info.Key, info.Name, info.When, rule.Enabled, rule.Severity, NoticeService.AllowedChannels(rule.Severity, rule.Channels),
            rule.Days, info.DaysLabel, info.Manual, rule.TemplateVersion, ToDto(template), versions, rule.UpdatedBy, rule.UpdatedUtc);

    private static NoticeTemplateDto ToDto(NoticeTemplate t) => new(t.Version, t.Title, t.Message, t.Link, t.CreatedBy, t.CreatedUtc);

    private static async Task<IResult> Templates(string trigger, BackOfficeDbContext db, CancellationToken ct)
    {
        if (NoticeTriggers.Find(trigger) is null) return Problem(StatusCodes.Status404NotFound, "That notice doesn't exist.");
        var list = await db.Set<NoticeTemplate>().AsNoTracking().Where(t => t.Trigger == trigger).OrderByDescending(t => t.Version)
            .ToListAsync(ct);
        return Results.Ok(list.Select(ToDto));
    }

    private static async Task<IResult> UpdateRule(string trigger, UpdateNoticeRuleRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var info = NoticeTriggers.Find(trigger);
        if (info is null) return Problem(StatusCodes.Status404NotFound, "That notice doesn't exist.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Send the changes.");
        var now = clock.GetUtcNow().UtcDateTime;
        await NoticeService.EnsureRulesAsync(db, now, ct);
        var rule = await db.Set<NoticeRule>().FirstAsync(r => r.Trigger == trigger, ct);

        var severity = request.Severity is null ? rule.Severity : request.Severity.Trim().ToLowerInvariant();
        if (!NoticeSeverities.All.Contains(severity)) return Problem(StatusCodes.Status400BadRequest, "Choose info, warning or critical.");
        var asked = request.Channels is null ? NoticeChannels.Parse(rule.Channels) : NoticeChannels.Parse(string.Join(",", request.Channels));
        if (request.Channels is not null && request.Channels.Any(c => !NoticeChannels.All.Contains((c ?? "").Trim().ToLowerInvariant())))
            return Problem(StatusCodes.Status400BadRequest, "Channels are bell, email and SMS.");
        if (asked.Contains(NoticeChannels.Sms) && severity != NoticeSeverities.Critical)
            return Problem(StatusCodes.Status400BadRequest, "Text messages (SMS) are only for critical notices.");
        if (asked.Length == 0) return Problem(StatusCodes.Status400BadRequest, "Choose at least one way to send it.");
        int? days = rule.Days;
        if (request.Days is { } d)
        {
            if (info.DaysLabel is null) return Problem(StatusCodes.Status400BadRequest, "This notice doesn't have a number of days.");
            if (d is < 0 or > 90) return Problem(StatusCodes.Status400BadRequest, "Choose between 0 and 90 days.");
            days = d;
        }

        var before = $"{(rule.Enabled ? "on" : "off")}, {rule.Severity}, {rule.Channels}" + (rule.Days is null ? "" : $", {rule.Days} days");
        rule.Enabled = request.Enabled ?? rule.Enabled;
        rule.Severity = severity;
        rule.Channels = NoticeChannels.Join(asked);
        rule.Days = days;
        rule.UpdatedBy = NoticeText.Cut(user.FindFirst(StaffClaims.Name)?.Value ?? "staff", 200);
        rule.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        var after = $"{(rule.Enabled ? "on" : "off")}, {rule.Severity}, {rule.Channels}" + (rule.Days is null ? "" : $", {rule.Days} days");
        await audit.WriteStaffAsync(user, NoticeService.AuditRule, $"Notice: {info.Name}", AuditStatus.Success,
            $"Changed from {before} to {after}.");

        var template = await db.Set<NoticeTemplate>().AsNoTracking().FirstAsync(t => t.Trigger == trigger && t.Version == rule.TemplateVersion, ct);
        var count = await db.Set<NoticeTemplate>().CountAsync(t => t.Trigger == trigger, ct);
        return Results.Ok(ToDto(info, rule, template, count));
    }

    private static async Task<IResult> NewTemplate(string trigger, NoticeTemplateRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var info = NoticeTriggers.Find(trigger);
        if (info is null) return Problem(StatusCodes.Status404NotFound, "That notice doesn't exist.");
        var title = request?.Title?.Trim();
        var message = request?.Message?.Trim();
        var link = string.IsNullOrWhiteSpace(request?.Link) ? NoticeTriggers.DefaultLink : request!.Link!.Trim();
        if (NoticeText.Check(title, message, link) is { } problem) return Problem(StatusCodes.Status400BadRequest, problem);
        var now = clock.GetUtcNow().UtcDateTime;
        await NoticeService.EnsureRulesAsync(db, now, ct);
        var rule = await db.Set<NoticeRule>().FirstAsync(r => r.Trigger == trigger, ct);
        var current = await db.Set<NoticeTemplate>().AsNoTracking().Where(t => t.Trigger == trigger).OrderByDescending(t => t.Version)
            .FirstAsync(ct);
        if (current.Title == title && current.Message == message && current.Link == link && rule.TemplateVersion == current.Version)
            return Problem(StatusCodes.Status400BadRequest, "Nothing has changed.");

        var by = NoticeText.Cut(user.FindFirst(StaffClaims.Name)?.Value ?? "staff", 200);
        var template = new NoticeTemplate
        {
            Trigger = trigger, Version = current.Version + 1, Title = title!, Message = message!, Link = link, CreatedBy = by, CreatedUtc = now,
        };
        db.Set<NoticeTemplate>().Add(template);
        rule.TemplateVersion = template.Version;
        rule.UpdatedBy = by;
        rule.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, NoticeService.AuditTemplate, $"Notice: {info.Name}", AuditStatus.Success,
            $"New wording, version {template.Version}. Title: \"{NoticeText.Cut(title!, 120)}\".");
        return Results.Ok(ToDto(info, rule, template, template.Version));
    }

    private static async Task<IResult> Preview(NoticePreviewRequest? request, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var trigger = request?.Trigger ?? "";
        if (NoticeTriggers.Find(trigger) is null) return Problem(StatusCodes.Status404NotFound, "That notice doesn't exist.");
        await NoticeService.EnsureRulesAsync(db, clock.GetUtcNow().UtcDateTime, ct);
        var rule = await db.Set<NoticeRule>().AsNoTracking().FirstAsync(r => r.Trigger == trigger, ct);
        var saved = await db.Set<NoticeTemplate>().AsNoTracking().FirstAsync(t => t.Trigger == trigger && t.Version == rule.TemplateVersion, ct);
        var title = request?.Title ?? saved.Title;
        var message = request?.Message ?? saved.Message;
        var link = request?.Link ?? saved.Link;
        var values = NoticeText.Sample(trigger);
        return Results.Ok(new NoticePreviewDto(NoticeText.Fill(title, values), NoticeText.Fill(message, values), link,
            NoticeText.Check(title, message, link)));
    }

    private static async Task<IResult> Sends(string? status, string? trigger, Guid? accountId, string? search, DateTime? from,
        DateTime? to, int? page, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<NoticeSend>().AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status == "problem")
                q = q.Where(s => s.Status == NoticeSendStatuses.Failed || s.Status == NoticeSendStatuses.Retrying ||
                                 s.Deliveries.Any(d => d.Status == "failed"));
            else q = q.Where(s => s.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(trigger)) q = q.Where(s => s.Trigger == trigger);
        if (accountId is { } account) q = q.Where(s => s.AccountId == account);
        if (from is { } f) q = q.Where(s => s.CreatedUtc >= f);
        if (to is { } t) q = q.Where(s => s.CreatedUtc < t.Date.AddDays(1));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var matching = await db.BillingAccounts.AsNoTracking().Where(a => a.PracticeName.Contains(term)).Select(a => a.Id).ToListAsync(ct);
            q = q.Where(s => matching.Contains(s.AccountId) || s.NoticeId.Contains(term) || s.Title.Contains(term));
        }
        var total = await q.CountAsync(ct);
        var number = Math.Max(1, page ?? 1);
        var rows = await q.Include(s => s.Deliveries).OrderByDescending(s => s.CreatedUtc).ThenByDescending(s => s.Id)
            .Skip((number - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        return Results.Ok(new NoticeSendPage(await ToDtosAsync(db, rows, ct), total, number, PageSize));
    }

    internal static async Task<IReadOnlyList<NoticeSendDto>> ToDtosAsync(BackOfficeDbContext db, IReadOnlyList<NoticeSend> rows,
        CancellationToken ct)
    {
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        return rows.Select(s => new NoticeSendDto(s.Id, s.NoticeId, s.AccountId, names.GetValueOrDefault(s.AccountId) ?? "(removed)",
            s.Trigger, NoticeTriggers.Find(s.Trigger)?.Name ?? s.Trigger, s.Severity, NoticeChannels.Parse(s.Channels), s.TemplateVersion,
            s.Title, s.Message, s.Link, s.Route, s.Status, NoticeSendStatuses.Label(s.Status), s.Attempts,
            NoticeSendStatuses.Due.Contains(s.Status) ? s.NextAttemptUtc : null, s.SentUtc, s.LastError, s.CreatedBy, s.CreatedUtc,
            NoticeService.CanResend(s),
            s.Deliveries.OrderBy(d => Array.IndexOf(NoticeChannels.All, d.Channel)).ThenBy(d => d.Id)
                .Select(d => new NoticeDeliveryDto(d.Channel, d.UserId, d.Address, d.Status, d.Detail, d.Attempts, d.UpdatedUtc)).ToList()))
            .ToList();
    }

    private static async Task<IResult> Send(long id, BackOfficeDbContext db, CancellationToken ct)
    {
        var send = await db.Set<NoticeSend>().AsNoTracking().Include(s => s.Deliveries).FirstOrDefaultAsync(s => s.Id == id, ct);
        if (send is null) return Problem(StatusCodes.Status404NotFound, "That notice wasn't found.");
        return Results.Ok((await ToDtosAsync(db, [send], ct))[0]);
    }

    private static async Task<IResult> Refresh(long id, BackOfficeDbContext db, NoticeService notices, CancellationToken ct)
    {
        var send = await db.Set<NoticeSend>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (send is null) return Problem(StatusCodes.Status404NotFound, "That notice wasn't found.");
        try
        {
            if (!await notices.RefreshAsync(send, ct))
                return Problem(StatusCodes.Status409Conflict, "There's nothing newer to fetch for this notice.");
        }
        catch (KavaniiServiceException e)
        {
            return Problem(StatusCodes.Status502BadGateway, "Kavanii couldn't be reached: " + e.Message);
        }
        await db.Entry(send).Collection(s => s.Deliveries).LoadAsync(ct);
        return Results.Ok((await ToDtosAsync(db, [send], ct))[0]);
    }

    private static async Task<IResult> Resend(long id, ClaimsPrincipal user, BackOfficeDbContext db, NoticeService notices,
        AuditLog audit, CancellationToken ct)
    {
        var send = await db.Set<NoticeSend>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (send is null) return Problem(StatusCodes.Status404NotFound, "That notice wasn't found.");
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == send.AccountId, ct);
        if (account is { NoticesHeld: true })
            return Problem(StatusCodes.Status409Conflict, "Notices are held back for this practice. Turn that off first.");
        var target = $"{account?.PracticeName ?? "(removed)"} {send.NoticeId}";
        if (!await notices.ResendAsync(send, ct))
            return Problem(StatusCodes.Status409Conflict, "Only notices that weren't sent (or had a failed delivery) can be sent again.");
        await audit.WriteStaffAsync(user, NoticeService.AuditResend, target,
            send.Status == NoticeSendStatuses.Sent ? AuditStatus.Success : AuditStatus.Failure,
            $"Sent again by hand. Now: {NoticeSendStatuses.Label(send.Status)}." + (send.LastError is null ? "" : $" {send.LastError}"));
        return Results.Ok((await ToDtosAsync(db, [send], ct))[0]);
    }

    private static async Task<IResult> Run(ClaimsPrincipal user, NoticeEngine engine, NoticeService notices, AuditLog audit,
        CancellationToken ct)
    {
        var scan = await engine.ScanAsync(ct);
        var sent = await notices.DeliverDueAsync(ct);
        var detail = $"Checked {scan.Checked} practices, made {scan.Queued} notices. Sent {sent.Sent}, trying again {sent.Retrying}, " +
                     $"not sent {sent.Failed}, held back {sent.Held}.";
        await audit.WriteStaffAsync(user, NoticeService.AuditSend, "Billing notices: run now", AuditStatus.Success, detail);
        return Results.Ok(new { scan.Checked, scan.Queued, scan.ByTrigger, sent.Sent, sent.Retrying, sent.Failed, sent.Held, message = detail });
    }

    private static async Task<IResult> SetHeld(Guid id, NoticesHeldRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return Problem(StatusCodes.Status404NotFound, "That billing account wasn't found.");
        if (request is null) return Problem(StatusCodes.Status400BadRequest, "Say whether to hold notices back.");
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : NoticeText.Cut(request.Reason.Trim(), 200);
        if (request.Held && reason is null) return Problem(StatusCodes.Status400BadRequest, "Say why, for example \"QA test practice\".");
        a.NoticesHeld = request.Held;
        a.NoticesHeldReason = request.Held ? reason : null;
        a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, NoticeService.AuditHold, $"{a.PracticeName} ({a.PracticeId})", AuditStatus.Success,
            request.Held ? $"Notices held back: {reason}." : "Notices turned back on.");
        return Results.Ok(new { held = a.NoticesHeld, reason = a.NoticesHeldReason });
    }
}
