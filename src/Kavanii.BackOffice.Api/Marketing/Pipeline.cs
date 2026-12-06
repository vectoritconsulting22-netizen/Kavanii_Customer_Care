using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>The sales opportunity on a lead: value, expected close, demo and (when lost) why.</summary>
public sealed partial class Lead
{
    /// <summary>Expected monthly value (MRR, ex GST) in cents, if won. A sales estimate.</summary>
    public long? OpportunityValueCents { get; set; }
    public DateOnly? ExpectedCloseDate { get; set; }

    /// <summary>When the demo is booked for.</summary>
    public DateTime? DemoAtUtc { get; set; }
    public DateTime? DemoCompletedUtc { get; set; }

    /// <summary>One of <see cref="LostReasons"/>, when lost or not interested.</summary>
    public string? LostReason { get; set; }
    public string? LostNote { get; set; }
}

public static class LostReasons
{
    public const string Price = "price";
    public const string Features = "features";
    public const string Timing = "timing";
    public const string Competitor = "competitor";
    public const string NoResponse = "no-response";
    public const string NotAFit = "not-a-fit";
    public const string Other = "other";
    public static readonly string[] All = [Price, Features, Timing, Competitor, NoResponse, NotAFit, Other];
}

public sealed record DemoRequest(DateTime? At, string? Note);

public sealed record DemoOutcomeRequest(string? Outcome, string? Note, DateTime? FollowUpAt);

public sealed record OpportunityRequest(decimal? MonthlyValue, DateOnly? ExpectedClose);

public sealed record PipelineDto(long? OpportunityValueCents, DateOnly? ExpectedCloseDate, DateTime? DemoAtUtc,
    DateTime? DemoCompletedUtc, string? LostReason, string? LostNote, string? NextAction, DateTime? NextActionDueUtc);

/// <param name="Kind">overdue, today, demo, trial-ending, trial-expired or close-date.</param>
public sealed record TodayItem(string Kind, Guid LeadId, string PracticeName, string Status, Guid? OwnerId,
    string? OwnerName, string What, DateTime? DueUtc, long? OpportunityValueCents);

public static class PipelineRules
{
    /// <summary>Statuses where the lead has reached at least a booked demo (for funnel counts).</summary>
    public static readonly string[] DemoOrLater =
    [
        LeadStatuses.DemoBooked, LeadStatuses.DemoCompleted, LeadStatuses.Proposal, LeadStatuses.Trial,
        LeadStatuses.TrialExpired, LeadStatuses.Won,
    ];

    /// <summary>Statuses where the lead has started a trial or signed up.</summary>
    public static readonly string[] TrialOrLater = [LeadStatuses.Trial, LeadStatuses.TrialExpired, LeadStatuses.Won];

    /// <summary>Closed: nothing more to do.</summary>
    public static readonly string[] Closed = [LeadStatuses.Won, LeadStatuses.Lost, LeadStatuses.NotInterested, LeadStatuses.DoNotContact];

    /// <summary>
    /// What the linked billing account says about the trial: "trial" while it runs, "trial-expired" once it ended
    /// without paying, "won" once paying. Null = no change.
    /// </summary>
    public static string? StageFromAccount(BillingAccount a, DateTime trialEndsUtc, DateTime now) => a.Status switch
    {
        var s when BillingStatuses.IsPaying(s) => LeadStatuses.Won,
        var s when BillingStatuses.IsTrial(s) && trialEndsUtc > now => LeadStatuses.Trial,
        var s when BillingStatuses.IsTrial(s) || s == BillingStatuses.Cancelled => LeadStatuses.TrialExpired,
        _ => null,
    };

    /// <summary>
    /// Keeps leads in step with the practice's Kavanii account: an open lead whose practice has signed up becomes
    /// "Trial" (and is linked), "Trial expired" when the trial ends unpaid, and "Won" once paying. Won, lost,
    /// not-interested and do-not-contact leads aren't moved. Returns how many changed.
    /// </summary>
    public static async Task<int> SyncTrialStagesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var leads = await db.Set<Lead>().Where(l => !Closed.Contains(l.Status)).ToListAsync(ct);
        if (leads.Count == 0) return 0;
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var accounts = new Dictionary<Guid, BillingAccount?>();
        var changed = 0;
        foreach (var lead in leads)
        {
            var accountId = lead.LinkedAccountId ?? index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail)?.AccountId;
            if (accountId is not { } id) continue;
            if (!accounts.TryGetValue(id, out var account))
                accounts[id] = account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
            if (account is null) continue;
            var stage = StageFromAccount(account, TrialRules.EndsUtc(account, trialDays), now);
            if (stage is null || (stage == lead.Status && lead.LinkedAccountId == id)) continue;
            var old = lead.Status;
            lead.LinkedAccountId = id;
            lead.Status = stage;
            if (stage == LeadStatuses.Won) lead.WonUtc ??= now;
            lead.UpdatedUtc = now;
            if (old != stage)
                db.Set<LeadEvent>().Add(new LeadEvent
                {
                    LeadId = lead.Id, Kind = LeadEventKinds.Status, Code = stage,
                    Detail = $"{old} -> {stage} (from the Kavanii account)", CreatedBy = "System", OccurredUtc = now,
                });
            changed++;
        }
        if (changed > 0) await db.SaveChangesAsync(ct);
        return changed;
    }
}

public static partial class MarketingEndpoints
{
    private static void MapPipelineEndpoints(RouteGroupBuilder view)
    {
        view.MapPost("/leads/{id:guid}/demo", ScheduleDemo);
        view.MapPost("/leads/{id:guid}/demo/outcome", DemoOutcome);
        view.MapPut("/leads/{id:guid}/opportunity", SetOpportunity);
        view.MapGet("/today", Today);
        view.MapPost("/leads/sync-trials", SyncTrials);
    }

    internal static PipelineDto PipelineOf(Lead l) => new(l.OpportunityValueCents, l.ExpectedCloseDate, l.DemoAtUtc,
        l.DemoCompletedUtc, l.LostReason, l.LostNote, l.NextAction, l.NextActionDueUtc);

    internal static void AddStatusEvent(BackOfficeDbContext db, Lead lead, string old, string status, string by, DateTime now,
        string? detail = null)
    {
        if (old == status) return;
        db.Set<LeadEvent>().Add(new LeadEvent
        {
            LeadId = lead.Id, Kind = LeadEventKinds.Status, Code = status, Detail = detail ?? $"{old} -> {status}",
            CreatedBy = by, OccurredUtc = now,
        });
    }

    private static async Task<IResult> ScheduleDemo(Guid id, DemoRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (PipelineRules.Closed.Contains(lead.Status))
            return Problem(StatusCodes.Status409Conflict, $"This lead is {lead.Status.Replace('-', ' ')}; reopen it first.");
        var now = Now(clock);
        if (request?.At is not { } at) return Bad("Choose the demo date and time.");
        var atUtc = at.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : at.ToUniversalTime();
        if (atUtc < now.AddMinutes(-5)) return Bad("Choose a time in the future.");
        if (atUtc > now.AddYears(1)) return Bad("Choose a time within the next year.");
        var old = lead.Status;
        var rebook = lead.DemoAtUtc is not null && lead.DemoCompletedUtc is null;
        lead.DemoAtUtc = atUtc;
        lead.DemoCompletedUtc = null;
        lead.Status = LeadStatuses.DemoBooked;
        lead.NextAction = Clean($"Run the demo{(Clean(request.Note, 200) is { } n ? ": " + n : "")}", 300);
        lead.NextActionDueUtc = atUtc;
        lead.LastContactedUtc = now;
        lead.OwnerId ??= StaffId(user) is var me && me != Guid.Empty ? me : null;
        lead.UpdatedUtc = now;
        AddStatusEvent(db, lead, old, LeadStatuses.DemoBooked, StaffName(user), now);
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadStatus, $"lead {lead.Id}", AuditStatus.Success,
            $"demo {(rebook ? "moved" : "booked")} for {atUtc:yyyy-MM-dd HH:mm} UTC");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> DemoOutcome(Guid id, DemoOutcomeRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (lead.DemoAtUtc is null) return Problem(StatusCodes.Status409Conflict, "No demo is booked for this lead.");
        var outcome = Clean(request?.Outcome, 20);
        if (outcome is not ("completed" or "no-show")) return Bad("Choose whether the demo happened or was a no-show.");
        var now = Now(clock);
        var old = lead.Status;
        var note = Clean(request!.Note, 300);
        if (outcome == "completed")
        {
            lead.DemoCompletedUtc = now;
            lead.Status = LeadStatuses.DemoCompleted;
            lead.NextAction = note ?? "Follow up after the demo";
        }
        else
        {
            // The booked time is gone; rebooking sets a new one.
            lead.DemoAtUtc = null;
            lead.Status = LeadStatuses.FollowUp;
            lead.NextAction = note ?? "Missed the demo: rebook it";
        }
        lead.NextActionDueUtc = request.FollowUpAt is { } f ? f.ToUniversalTime() : now.AddDays(outcome == "completed" ? 2 : 1);
        lead.UpdatedUtc = now;
        AddStatusEvent(db, lead, old, lead.Status, StaffName(user), now);
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadStatus, $"lead {lead.Id}", AuditStatus.Success, $"demo {outcome}");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SetOpportunity(Guid id, OpportunityRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (request is null) return Bad("Enter the value or close date.");
        if (request.MonthlyValue is < 0 or > 100_000) return Bad("The monthly value must be between $0 and $100,000.");
        var now = Now(clock);
        if (request.ExpectedClose is { } d && (d < DateOnly.FromDateTime(now).AddYears(-1) || d > DateOnly.FromDateTime(now).AddYears(3)))
            return Bad("Choose an expected close date within the next three years.");
        lead.OpportunityValueCents = request.MonthlyValue is { } v ? (long)Math.Round(v * 100, MidpointRounding.AwayFromZero) : null;
        lead.ExpectedCloseDate = request.ExpectedClose;
        lead.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadStatus, $"lead {lead.Id}", AuditStatus.Success,
            $"opportunity {(lead.OpportunityValueCents is { } c ? $"${c / 100m:0.##}/month" : "no value")}, close {lead.ExpectedCloseDate?.ToString("yyyy-MM-dd") ?? "not set"}");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SyncTrials(ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var changed = await PipelineRules.SyncTrialStagesAsync(db, Now(clock), ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadLink, null, AuditStatus.Success, $"{changed} trial stages updated");
        return Results.Ok(new { changed });
    }

    /// <summary>
    /// The daily follow-up list: overdue and due-today next actions, demos today, trials ending in the next three days
    /// or just expired, and opportunities past their expected close date. For one owner (default: me), or everyone.
    /// </summary>
    private static async Task<IResult> Today(string? owner, ClaimsPrincipal user, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        // "Today" is the Sydney day, as staff see it, not the UTC one.
        var zone = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;
        var localToday = TimeZoneInfo.ConvertTimeFromUtc(now, zone).Date;
        var dayStart = TimeZoneInfo.ConvertTimeToUtc(localToday, zone);
        var dayEnd = TimeZoneInfo.ConvertTimeToUtc(localToday.AddDays(1), zone);
        Guid? ownerId = owner switch
        {
            null or "" or "me" => StaffId(user),
            "all" => null,
            _ => Guid.TryParse(owner, out var g) ? g : StaffId(user),
        };
        var q = db.Set<Lead>().AsNoTracking().Where(l => !PipelineRules.Closed.Contains(l.Status));
        if (ownerId is { } o) q = q.Where(l => l.OwnerId == o);
        var today = DateOnly.FromDateTime(localToday);
        var leads = await q.Where(l =>
                (l.NextActionDueUtc != null && l.NextActionDueUtc < dayEnd) ||
                (l.DemoAtUtc != null && l.DemoAtUtc >= dayStart && l.DemoAtUtc < dayEnd) ||
                (l.ExpectedCloseDate != null && l.ExpectedCloseDate < today) ||
                l.Status == LeadStatuses.Trial || l.Status == LeadStatuses.TrialExpired)
            .ToListAsync(ct);
        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var accountIds = leads.Where(l => l.LinkedAccountId != null).Select(l => l.LinkedAccountId!.Value).ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var names = await NamesAsync(db, leads.Select(l => l.OwnerId).ToList(), ct);

        var items = new List<TodayItem>();
        foreach (var l in leads)
        {
            TodayItem Item(string kind, string what, DateTime? due) => new(kind, l.Id, l.PracticeName, l.Status, l.OwnerId,
                l.OwnerId is { } id ? names.GetValueOrDefault(id) : null, what, due, l.OpportunityValueCents);
            if (l.Status == LeadStatuses.DemoBooked && l.DemoAtUtc is { } demo && demo >= dayStart && demo < dayEnd && l.DemoCompletedUtc is null)
                items.Add(Item("demo", "Demo today", demo));
            else if (l.NextActionDueUtc is { } due && due < dayStart)
                items.Add(Item("overdue", l.NextAction ?? "Follow up", due));
            else if (l.NextActionDueUtc is { } dueToday && dueToday < dayEnd)
                items.Add(Item("today", l.NextAction ?? "Follow up", dueToday));
            if (l.Status == LeadStatuses.Trial && l.LinkedAccountId is { } a && accounts.TryGetValue(a, out var acc))
            {
                var ends = TrialRules.EndsUtc(acc, trialDays);
                var left = TrialRules.DaysLeft(ends, now);
                if (left <= 3) items.Add(Item("trial-ending", left <= 0 ? "Trial ends today" : $"Trial ends in {left} day{(left == 1 ? "" : "s")}", ends));
            }
            if (l.Status == LeadStatuses.TrialExpired && (l.NextActionDueUtc is null || l.NextActionDueUtc < l.UpdatedUtc))
                items.Add(Item("trial-expired", "Trial ended without paying: call to win them back", l.UpdatedUtc));
            if (l.ExpectedCloseDate is { } close && close < today)
                items.Add(Item("close-date", $"Expected to close {close:d MMM}: update the date or the status", null));
        }
        var order = new[] { "demo", "overdue", "today", "trial-ending", "trial-expired", "close-date" };
        items = items.OrderBy(i => Array.IndexOf(order, i.Kind)).ThenBy(i => i.DueUtc ?? DateTime.MaxValue).ToList();
        var byOwner = items.GroupBy(i => i.OwnerName ?? "Unassigned")
            .Select(g => new { owner = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToList();
        return Results.Ok(new { date = today, owner = ownerId is null ? "all" : ownerId.ToString(), items, byOwner });
    }
}
