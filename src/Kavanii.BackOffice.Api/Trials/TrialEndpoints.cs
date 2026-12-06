using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Trials;

public sealed record TrialCardDto(Guid AccountId, string OrgNumber, string PracticeName, string Status, string Lane,
    int Day, int LengthDays, int DaysLeft, DateTime StartedUtc, DateTime EndsUtc, Guid? SalesRepId, string? RepName,
    int? OnboardingPercent, DateTime? LastActiveUtc, int Likelihood, IReadOnlyList<LikelihoodReason> Reasons,
    bool Likely, bool TaskMade, bool HasSubscription);

public sealed record TrialLaneDto(string Id, string Label, int Count, IReadOnlyList<TrialCardDto> Items);

public sealed record TrialBoardDto(IReadOnlyList<TrialLaneDto> Lanes, TrialLaneDto RecentlyExpired,
    int DefaultTrialDays, int LikelyThreshold, bool StripeConnected);

public sealed record TrialExtensionDto(Guid Id, int Days, string Reason, DateTime? OldEndUtc, DateTime NewEndUtc,
    string StaffName, DateTime CreatedUtc);

public sealed record TrialHistoryItemDto(long Id, string Action, string? ActorName, string ActorType, string? Detail,
    string Status, DateTime OccurredUtc);

public sealed record SalesTaskDto(Guid Id, Guid AccountId, string OrgNumber, string PracticeName, Guid? AssigneeId,
    string? AssigneeName, string Kind, string Title, DateTime? DueUtc, DateTime? DoneUtc, string CreatedBy,
    DateTime CreatedUtc);

public sealed record TrialDetailDto(TrialCardDto Trial, Guid PracticeId, string? PlanCode, string Interval,
    bool HasLiveSubscription, bool StripeConnected, IReadOnlyList<TrialExtensionDto> Extensions,
    IReadOnlyList<TrialHistoryItemDto> History, IReadOnlyList<SalesTaskDto> Tasks,
    IReadOnlyList<OnboardingStepDto>? Onboarding = null, DateTime? ActivitySyncedUtc = null);

public sealed record OnboardingStepDto(string Key, string Label, bool Done);

public sealed record TrialRepDto(Guid Id, string Name, string Role);

public sealed record TrialExtendRequest(int? Days, string? Reason);

public sealed record TrialAssignRepRequest(Guid? StaffId);

public sealed record TrialProgressRequest(int? OnboardingPercent, DateTime? LastActiveUtc);

public sealed record TrialSubscribeLinkRequest(string? PlanCode, string? Interval);

public static class TrialAuditActions
{
    public const string Extend = "trials.extend";
    public const string Reactivate = "trials.reactivate";
    public const string AssignRep = "trials.assign-rep";
    public const string Progress = "trials.progress";
    public const string SubscribeLink = "trials.subscribe-link";
    public const string TaskDone = "trials.task-done";
}

/// <summary>
/// Native trial management: the trials board (four lanes and recently expired), a trial's detail and history, and the
/// sales actions. Everyone but Technical can look; Sales, Admin and Platform Owner can act. Every action is audited.
/// Nobody is ever charged from here: a subscribe link is a Stripe Checkout page the practice completes themselves.
/// </summary>
public static class TrialEndpoints
{
    public const int MaxExtensionDays = 30;
    public const int MaxReason = 500;
    public const int AuditReasonLength = 200;

    public static void MapTrialEndpoints(this IEndpointRouteBuilder app)
    {
        var view = app.MapGroup("/api/trials").WithTags("Trials").RequireAuthorization(Perms.Policy(Perms.TrialsView));
        view.MapGet("", Board);
        view.MapGet("/tasks", Tasks);
        view.MapGet("/reps", Reps);
        view.MapGet("/{accountId:guid}", Detail);

        var act = app.MapGroup("/api/trials").WithTags("Trials").RequireAuthorization(Policies.Trials);
        act.MapPost("/{accountId:guid}/extend", Extend);
        act.MapPost("/{accountId:guid}/rep", AssignRep);
        act.MapPost("/{accountId:guid}/progress", Progress);
        act.MapPost("/{accountId:guid}/sync-activity", SyncActivity);
        act.MapPost("/{accountId:guid}/subscribe-link", SubscribeLink);
        act.MapPost("/tasks/{id:guid}/done", TaskDone);
    }

    /// <summary>The audit target for an account: "ORG-000184 (account id)".</summary>
    public static string Target(BillingAccount a) =>
        a.OrgNumber is null ? $"({a.Id})" : $"{OrgNumbers.Format(a.OrgNumber)} ({a.Id})";

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static IResult AccountNotFound() => Problem(StatusCodes.Status404NotFound, "That trial wasn't found.");

    private static bool HasLiveSubscription(BillingAccount a) =>
        a.StripeSubscriptionId is not null && a.Status != BillingStatuses.Cancelled;

    private static Guid? StaffId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : null;

    private static string StaffName(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Name)?.Value ?? "Staff";

    private static string Date(DateTime? value) => value?.ToString("d MMM yyyy") ?? "none";

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    // ---------- Cards ----------

    private static TrialCardDto Card(BillingAccount a, DateTime now, int trialDays, IReadOnlyDictionary<Guid, string> names,
        ISet<Guid> withTask)
    {
        var ends = TrialRules.EndsUtc(a, trialDays);
        var length = TrialRules.LengthDays(a, trialDays);
        var lane = BillingStatuses.TrialStatuses.Contains(a.Status) ? TrialRules.LaneFor(a, now, trialDays)
            : a.Status == BillingStatuses.TrialExpired ? TrialLanes.Expired
            : "";
        var score = TrialRules.Score(a, now, trialDays);
        return new TrialCardDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName, a.Status, lane,
            Math.Min(TrialRules.DayNumber(a, now), length), length, TrialRules.DaysLeft(ends, now),
            TrialRules.StartedUtc(a), ends, a.SalesRepId,
            a.SalesRepId is { } rep && names.TryGetValue(rep, out var name) ? name : null,
            a.OnboardingPercent, a.LastActiveUtc, score.Score, score.Reasons,
            score.Score >= TrialRules.LikelyThreshold, withTask.Contains(a.Id), HasLiveSubscription(a));
    }

    private static async Task<Dictionary<Guid, string>> StaffNamesAsync(BackOfficeDbContext db, IEnumerable<Guid?> ids,
        CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        if (wanted.Count == 0) return [];
        return await db.StaffUsers.AsNoTracking().Where(s => wanted.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);
    }

    private static async Task<HashSet<Guid>> LikelyTaskAccountsAsync(BackOfficeDbContext db, List<Guid> ids,
        CancellationToken ct) =>
        (await db.Set<SalesTask>().AsNoTracking()
            .Where(t => ids.Contains(t.AccountId) && t.Kind == SalesTaskKinds.LikelyToConvert)
            .Select(t => t.AccountId).ToListAsync(ct)).ToHashSet();

    // ---------- Views ----------

    private static async Task<IResult> Board(BackOfficeDbContext db, IStripeGateway stripe, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var since = now.AddDays(-TrialRules.RecentlyExpiredDays);

        var trials = await db.BillingAccounts.AsNoTracking()
            .Where(a => BillingStatuses.TrialStatuses.Contains(a.Status)).ToListAsync(ct);
        var expired = (await db.BillingAccounts.AsNoTracking()
                .Where(a => a.Status == BillingStatuses.TrialExpired &&
                            (a.TrialEndsUtc >= since || (a.TrialEndsUtc == null && a.UpdatedUtc >= since)))
                .ToListAsync(ct))
            .OrderByDescending(a => a.TrialEndsUtc ?? a.UpdatedUtc).ToList();

        // Make any "likely to convert" tasks first, so the cards can say "task made".
        await TrialTasks.EnsureAsync(db,
            trials.Where(a => !HasLiveSubscription(a)).Select(a => (a, TrialRules.Score(a, now, trialDays).Score)).ToList(),
            now, ct);

        var all = trials.Concat(expired).ToList();
        var names = await StaffNamesAsync(db, all.Select(a => a.SalesRepId), ct);
        var withTask = await LikelyTaskAccountsAsync(db, all.Select(a => a.Id).ToList(), ct);
        var cards = trials.Select(a => Card(a, now, trialDays, names, withTask)).ToList();

        TrialLaneDto Lane(string id, string label, IEnumerable<TrialCardDto> items)
        {
            var list = items.ToList();
            return new TrialLaneDto(id, label, list.Count, list);
        }

        var lanes = new[]
        {
            Lane(TrialLanes.Starting, "Starting", cards.Where(c => c.Lane == TrialLanes.Starting).OrderBy(c => c.StartedUtc)),
            Lane(TrialLanes.Engaged, "Engaged", cards.Where(c => c.Lane == TrialLanes.Engaged).OrderByDescending(c => c.Likelihood)),
            Lane(TrialLanes.AtRisk, "At risk", cards.Where(c => c.Lane == TrialLanes.AtRisk).OrderBy(c => c.EndsUtc)),
            Lane(TrialLanes.Ending, "Ending in 7 days", cards.Where(c => c.Lane == TrialLanes.Ending).OrderBy(c => c.EndsUtc)),
        };
        var recent = Lane(TrialLanes.Expired, "Recently expired",
            expired.Select(a => Card(a, now, trialDays, names, withTask)));
        return Results.Ok(new TrialBoardDto(lanes, recent, trialDays, TrialRules.LikelyThreshold, stripe.IsConfigured));
    }

    private static async Task<IResult> Detail(Guid accountId, BackOfficeDbContext db, IStripeGateway stripe,
        TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();
        return Results.Ok(await DetailFor(a, db, stripe, clock, ct));
    }

    private static async Task<TrialDetailDto> DetailFor(BillingAccount a, BackOfficeDbContext db, IStripeGateway stripe,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);

        var extensions = await db.Set<TrialExtension>().AsNoTracking().Where(x => x.AccountId == a.Id)
            .OrderByDescending(x => x.CreatedUtc).ToListAsync(ct);
        var tasks = await db.Set<SalesTask>().AsNoTracking().Where(t => t.AccountId == a.Id)
            .OrderByDescending(t => t.CreatedUtc).ToListAsync(ct);
        var names = await StaffNamesAsync(db, tasks.Select(t => t.AssigneeId).Append(a.SalesRepId), ct);
        var withTask = tasks.Any(t => t.Kind == SalesTaskKinds.LikelyToConvert) ? new HashSet<Guid> { a.Id } : [];

        // Trial actions audit "ORG-... (account id)"; billing actions audit "name (practice id)".
        var accountKey = a.Id.ToString();
        var practiceKey = a.PracticeId.ToString();
        var history = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Target != null && (e.Target.Contains(accountKey) || e.Target.Contains(practiceKey)))
            .OrderByDescending(e => e.Id).Take(100)
            .Select(e => new TrialHistoryItemDto(e.Id, e.Action, e.ActorName, e.ActorType, e.Detail, e.Status, e.OccurredUtc))
            .ToListAsync(ct);

        return new TrialDetailDto(Card(a, now, trialDays, names, withTask), a.PracticeId, a.PlanCode, a.Interval,
            HasLiveSubscription(a), stripe.IsConfigured,
            extensions.Select(x => new TrialExtensionDto(x.Id, x.Days, x.Reason, x.OldEndUtc, x.NewEndUtc, x.StaffName,
                x.CreatedUtc)).ToList(),
            history,
            tasks.Select(t => ToDto(t, a, names)).ToList(),
            a.ActivitySyncedUtc is null ? null
                : TrialOnboarding.All.Select(x => new OnboardingStepDto(x.Key, x.Label,
                    (a.OnboardingSteps ?? "").Split(',').Contains(x.Key))).ToList(),
            a.ActivitySyncedUtc);
    }

    private static SalesTaskDto ToDto(SalesTask t, BillingAccount? a, IReadOnlyDictionary<Guid, string> names) =>
        new(t.Id, t.AccountId, OrgNumbers.Format(a?.OrgNumber), a?.PracticeName ?? "", t.AssigneeId,
            t.AssigneeId is { } id && names.TryGetValue(id, out var name) ? name : null, t.Kind, t.Title, t.DueUtc,
            t.DoneUtc, t.CreatedBy, t.CreatedUtc);

    private static async Task<IResult> Tasks(bool? mine, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var query = db.Set<SalesTask>().AsNoTracking().Where(t => t.DoneUtc == null);
        if (mine == true)
        {
            var me = StaffId(user);
            query = query.Where(t => t.AssigneeId == me);
        }
        var tasks = await query.OrderBy(t => t.DueUtc).ThenBy(t => t.CreatedUtc).Take(200).ToListAsync(ct);
        var accountIds = tasks.Select(t => t.AccountId).Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, ct);
        var names = await StaffNamesAsync(db, tasks.Select(t => t.AssigneeId), ct);
        return Results.Ok(new
        {
            items = tasks.Select(t => ToDto(t, accounts.GetValueOrDefault(t.AccountId), names)).ToList(),
        });
    }

    private static async Task<IResult> Reps(BackOfficeDbContext db, CancellationToken ct)
    {
        var staff = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive).Where(Perms.Any(Perms.TrialsEdit))
            .OrderBy(s => s.Name).ToListAsync(ct);
        return Results.Ok(new { items = staff.Select(s => new TrialRepDto(s.Id, s.Name, s.Role.ToString())).ToList() });
    }

    // ---------- Actions ----------

    private static async Task<IResult> Extend(Guid accountId, TrialExtendRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, BillingService billing, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();
        if (!BillingStatuses.IsTrial(a.Status) && a.Status != BillingStatuses.TrialExpired)
            return Problem(StatusCodes.Status409Conflict, "Only a practice on a trial, or whose trial has ended, can be extended.");
        if (HasLiveSubscription(a))
            return Problem(StatusCodes.Status409Conflict,
                "This practice already has a Stripe subscription, so its trial is set in Stripe, not here.");
        if (request?.Days is not { } days || days is < 1 or > MaxExtensionDays)
            return Bad($"Extend by 1 to {MaxExtensionDays} days.");
        var reason = (request.Reason ?? "").Trim();
        if (reason.Length == 0) return Bad("Give a reason for the extension.");
        if (reason.Length > MaxReason) return Bad($"Keep the reason to {MaxReason} characters.");

        var now = clock.GetUtcNow().UtcDateTime;
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var oldEnd = a.TrialEndsUtc;
        // An ended trial restarts from today, so the extra days are real days of access.
        var from = TrialRules.EndsUtc(a, trialDays);
        if (from < now) from = now;
        var newEnd = from.AddDays(days);
        var reactivated = a.Status == BillingStatuses.TrialExpired;

        a.TrialEndsUtc = newEnd;
        db.ChangeActor = SubscriptionChangeActor.Staff(user, $"Trial {(reactivated ? "reactivated" : "extended")} by {days} days. {Cut(reason, 200)}");
        billing.SetStatus(a, BillingStatuses.TrialExtended);
        a.UpdatedUtc = now;
        db.Set<TrialExtension>().Add(new TrialExtension
        {
            AccountId = a.Id,
            Days = days,
            Reason = reason,
            OldEndUtc = oldEnd,
            NewEndUtc = newEnd,
            StaffId = StaffId(user),
            StaffName = Cut(StaffName(user), 200),
            CreatedUtc = now,
        });
        // Tell Kavanii the new status and trial end through the billing outbox.
        await billing.EnqueuePushAsync(a, ct);
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, reactivated ? TrialAuditActions.Reactivate : TrialAuditActions.Extend, Target(a),
            AuditStatus.Success,
            $"{(reactivated ? "Trial reactivated" : "Trial extended")} by {days} {(days == 1 ? "day" : "days")}, " +
            $"from {Date(oldEnd)} to {Date(newEnd)}. Reason: {Cut(reason, AuditReasonLength)}");
        return Results.Ok(await DetailFor(a, db, billing.Stripe, clock, ct));
    }

    private static async Task<IResult> AssignRep(Guid accountId, TrialAssignRepRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();

        StaffUser? rep = null;
        if (request?.StaffId is { } staffId)
        {
            rep = await db.StaffUsers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == staffId, ct);
            if (rep is null || !rep.IsActive || !Perms.Can(rep, Perms.TrialsEdit))
                return Bad("Choose an active Sales, Admin or Platform Owner staff member.");
        }
        if (a.SalesRepId == rep?.Id) return Results.Ok(await DetailFor(a, db, stripe, clock, ct));

        var oldRep = a.SalesRepId;
        var oldName = oldRep is null ? null
            : await db.StaffUsers.AsNoTracking().Where(s => s.Id == oldRep).Select(s => s.Name).FirstOrDefaultAsync(ct);
        a.SalesRepId = rep?.Id;
        a.UpdatedUtc = clock.GetUtcNow().UtcDateTime;

        // The system's open tasks follow the rep.
        var open = await db.Set<SalesTask>()
            .Where(t => t.AccountId == a.Id && t.DoneUtc == null && t.CreatedBy == SalesTaskKinds.System &&
                        (t.AssigneeId == null || t.AssigneeId == oldRep))
            .ToListAsync(ct);
        foreach (var t in open) t.AssigneeId = rep?.Id;
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, TrialAuditActions.AssignRep, Target(a), AuditStatus.Success,
            $"Sales rep changed from {oldName ?? "none"} to {rep?.Name ?? "none"}.");
        return Results.Ok(await DetailFor(a, db, stripe, clock, ct));
    }

    /// <summary>Reads onboarding progress and last-active from Kavanii now, instead of waiting for the hourly sync.</summary>
    private static async Task<IResult> SyncActivity(Guid accountId, ClaimsPrincipal user, BackOfficeDbContext db,
        TrialActivitySync sync, Kavanii.KavaniiServiceClient kavanii, IStripeGateway stripe, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();
        if (!kavanii.IsConfigured) return Bad("The Kavanii connection isn't set up, so progress can't be read yet.");
        var result = await sync.SyncAsync(a, clock.GetUtcNow().UtcDateTime, ct);
        if (result is null)
            return Results.Problem(statusCode: 502, title: "Kavanii didn't answer. Try again shortly.");
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, Progress_Action, $"{OrgNumbers.Format(a.OrgNumber)} ({a.Id})", AuditStatus.Success,
            $"synced from Kavanii: onboarding {a.OnboardingPercent}%");
        return Results.Ok(await DetailFor(a, db, stripe, clock, ct));
    }

    private const string Progress_Action = "trials.progress";

    private static async Task<IResult> Progress(Guid accountId, TrialProgressRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IStripeGateway stripe, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();
        if (request is null || (request.OnboardingPercent is null && request.LastActiveUtc is null))
            return Bad("Enter the onboarding progress or when the practice was last active.");

        var now = clock.GetUtcNow().UtcDateTime;
        var changes = new List<string>();
        if (request.OnboardingPercent is { } pct)
        {
            if (pct is < 0 or > 100) return Bad("Onboarding progress must be 0 to 100%.");
            if (pct != a.OnboardingPercent) changes.Add($"onboarding {a.OnboardingPercent?.ToString() ?? "none"}% to {pct}%");
            a.OnboardingPercent = pct;
        }
        if (request.LastActiveUtc is { } seenAt)
        {
            var seen = seenAt.Kind == DateTimeKind.Local ? seenAt.ToUniversalTime() : DateTime.SpecifyKind(seenAt, DateTimeKind.Utc);
            if (seen > now.AddMinutes(5)) return Bad("Last active can't be in the future.");
            if (seen < now.AddYears(-2)) return Bad("Last active is too long ago. Check the date.");
            if (seen != a.LastActiveUtc) changes.Add($"last active {Date(a.LastActiveUtc)} to {Date(seen)}");
            a.LastActiveUtc = seen;
        }
        if (changes.Count == 0) return Results.Ok(await DetailFor(a, db, stripe, clock, ct));

        a.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, TrialAuditActions.Progress, Target(a), AuditStatus.Success,
            "Recorded by staff: " + string.Join("; ", changes) + ".");
        return Results.Ok(await DetailFor(a, db, stripe, clock, ct));
    }

    /// <summary>
    /// Makes the same Stripe Checkout link as Billing's "Copy a checkout link" (<see cref="BillingService.CheckoutAsync"/>).
    /// The practice authorises payment on that page; nothing is charged from here.
    /// </summary>
    private static async Task<IResult> SubscribeLink(Guid accountId, TrialSubscribeLinkRequest? request,
        ClaimsPrincipal user, BackOfficeDbContext db, BillingService billing, IStripeGateway stripe, AuditLog audit,
        CancellationToken ct)
    {
        var a = await db.BillingAccounts.FirstOrDefaultAsync(x => x.Id == accountId, ct);
        if (a is null) return AccountNotFound();

        var interval = (request?.Interval ?? "").Trim().ToLowerInvariant();
        if (!BillingIntervals.IsValid(interval)) return Bad("Choose monthly or annual.");
        var code = (request?.PlanCode ?? "").Trim().ToUpperInvariant();
        var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == code && p.Active, ct);
        if (plan is null) return Bad("Choose one of the active plans.");
        if (HasLiveSubscription(a))
            return Problem(StatusCodes.Status409Conflict,
                "This practice already has a Stripe subscription. They can change plan in Kavanii's Settings, Subscription.");
        var returnUrl = billing.ReturnUrls.FirstOrDefault();
        if (returnUrl is null)
            return Problem(StatusCodes.Status409Conflict,
                "Kavanii:ReturnUrls isn't set on this server, so there's nowhere to send the practice after subscribing.");
        if (!stripe.IsConfigured) return Problem(StatusCodes.Status503ServiceUnavailable, BillingMessages.NotConnected);

        try
        {
            var outcome = await billing.CheckoutAsync(a, plan, interval, returnUrl, ct);
            if (outcome is not CheckoutOutcome.Url link)
                return Problem(StatusCodes.Status409Conflict,
                    "That plan hasn't been set up in Stripe yet. Ask Billing to sync plans to Stripe first.");

            await audit.WriteStaffAsync(user, TrialAuditActions.SubscribeLink, Target(a), AuditStatus.Success,
                $"Subscribe link made for {plan.Name}, {(interval == BillingIntervals.Year ? "annual" : "monthly")}. " +
                "Nothing is charged until the practice subscribes.");
            return Results.Ok(new { url = link.CheckoutUrl });
        }
        catch (StripeGatewayException e)
        {
            await audit.WriteStaffAsync(user, TrialAuditActions.SubscribeLink, Target(a), AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }

    private static async Task<IResult> TaskDone(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var t = await db.Set<SalesTask>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return Problem(StatusCodes.Status404NotFound, "That task wasn't found.");
        if (t.DoneUtc is not null) return Problem(StatusCodes.Status409Conflict, "That task is already done.");
        t.DoneUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);

        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.AccountId, ct);
        await audit.WriteStaffAsync(user, TrialAuditActions.TaskDone, a is null ? $"({t.AccountId})" : Target(a),
            AuditStatus.Success, $"Task done: {Cut(t.Title, AuditReasonLength)}");
        var names = await StaffNamesAsync(db, [t.AssigneeId], ct);
        return Results.Ok(ToDto(t, a, names));
    }
}
