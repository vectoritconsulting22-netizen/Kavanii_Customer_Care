using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// SLA clocks in minutes: around the clock, or in business hours only (<see cref="SupportHours"/>, by default Monday to
/// Friday, 8 am to 6 pm Sydney time).
/// </summary>
public static class SlaClock
{
    /// <summary>The business hours SLA targets count in: <c>Support:BusinessHours</c>, else <c>Support:Hours</c>.</summary>
    public const string ConfigKey = "Support:BusinessHours";

    public static SupportHours BusinessHours(IConfiguration configuration) =>
        SupportHours.TryParse(configuration[ConfigKey], out var hours) ? hours! : SupportHours.From(configuration);

    /// <summary><paramref name="minutes"/> of clock time after <paramref name="startUtc"/>. Null hours = 24x7.</summary>
    public static DateTime Add(DateTime startUtc, int minutes, SupportHours? hours)
    {
        startUtc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        if (minutes <= 0) return startUtc;
        if (hours is null || hours.Days.Count == 0) return startUtc.AddMinutes(minutes);

        var local = TimeZoneInfo.ConvertTimeFromUtc(startUtc, hours.Zone);
        double remaining = minutes;
        for (var guard = 0; guard < 4000; guard++)
        {
            var (open, close) = Window(local.Date, hours);
            if (hours.Days.Contains(local.DayOfWeek) && local < close)
            {
                if (local < open) local = open;
                var available = (close - local).TotalMinutes;
                if (remaining <= available) return ToUtc(local.AddMinutes(remaining), hours);
                remaining -= available;
            }
            local = local.Date.AddDays(1);
        }
        return startUtc.AddMinutes(minutes); // hours with no time in them: fall back to 24x7
    }

    /// <summary>Clock minutes between two times (business minutes when hours are given).</summary>
    public static int Between(DateTime fromUtc, DateTime toUtc, SupportHours? hours)
    {
        if (toUtc <= fromUtc) return 0;
        if (hours is null || hours.Days.Count == 0) return (int)Math.Round((toUtc - fromUtc).TotalMinutes);
        var from = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc), hours.Zone);
        var to = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(toUtc, DateTimeKind.Utc), hours.Zone);
        double total = 0;
        for (var day = from.Date; day <= to.Date && total < int.MaxValue; day = day.AddDays(1))
        {
            if (!hours.Days.Contains(day.DayOfWeek)) continue;
            var (open, close) = Window(day, hours);
            var start = from > open ? from : open;
            var end = to < close ? to : close;
            if (end > start) total += (end - start).TotalMinutes;
        }
        return (int)Math.Round(total);
    }

    private static (DateTime Open, DateTime Close) Window(DateTime day, SupportHours hours) =>
        (day + hours.Opens.ToTimeSpan(),
         hours.Closes == TimeOnly.MaxValue ? day.AddDays(1) : day + hours.Closes.ToTimeSpan());

    private static DateTime ToUtc(DateTime local, SupportHours hours)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (hours.Zone.IsInvalidTime(local)) local = local.AddHours(1); // the hour skipped when daylight saving starts
        return TimeZoneInfo.ConvertTimeToUtc(local, hours.Zone);
    }
}

/// <summary>The SLA state of one ticket, for the queue and the ticket screen.</summary>
public sealed record SlaDto(
    string? Policy,
    DateTime? ResponseDueUtc,
    DateTime? ResolveDueUtc,
    DateTime? FirstResponseUtc,
    DateTime? PausedUtc,
    int PausedMinutes,
    int? ResponseMinutesLeft,
    int? ResolveMinutesLeft,
    string ResponseState,
    string ResolveState,
    string State,
    DateTime? NextDueUtc,
    int? MinutesLeft);

public static class SlaStates
{
    public const string None = "none";
    public const string Running = "running";
    public const string DueSoon = "due-soon";
    public const string Overdue = "overdue";
    public const string Paused = "paused";
    public const string Met = "met";
    public const string Breached = "breached";
}

/// <summary>
/// Works out a ticket's SLA due times from its severity's policy (and the practice's plan, when a plan has its own),
/// pauses the clock while the ticket waits on the customer or a third party, and says how long is left.
/// </summary>
public sealed class SlaEngine(BackOfficeDbContext db, SupportHours businessHours)
{
    public static readonly TimeSpan DueSoon = TimeSpan.FromMinutes(30);

    public SupportHours BusinessHours => businessHours;

    /// <summary>The policy for a severity: the plan's own when there is one, else the one for everyone.</summary>
    public async Task<SlaPolicy?> PolicyAsync(string severity, string? planCode, CancellationToken ct)
    {
        var rows = await db.Set<SlaPolicy>().AsNoTracking().Where(p => p.Severity == severity).ToListAsync(ct);
        return rows.FirstOrDefault(p => planCode is not null && p.PlanCode == planCode) ??
               rows.FirstOrDefault(p => p.PlanCode == null);
    }

    public async Task<string?> PlanOfAsync(SupportTicket t, CancellationToken ct) =>
        t.PracticeId is { } practiceId
            ? await db.BillingAccounts.AsNoTracking().Where(a => a.PracticeId == practiceId).Select(a => a.PlanCode)
                .FirstOrDefaultAsync(ct)
            : null;

    private SupportHours? ClockOf(SlaPolicy policy) => policy.BusinessHoursOnly ? businessHours : null;

    /// <summary>Sets the due times from when the ticket was raised (on create, and when the severity changes).</summary>
    public async Task ComputeAsync(SupportTicket t, CancellationToken ct)
    {
        var policy = await PolicyAsync(t.Severity, await PlanOfAsync(t, ct), ct);
        if (policy is null)
        {
            t.SlaResponseDueUtc = null;
            t.SlaResolveDueUtc = null;
            return;
        }
        var clock = ClockOf(policy);
        t.SlaResponseDueUtc = SlaClock.Add(t.CreatedUtc, policy.RespondMinutes + t.SlaPausedMinutes, clock);
        t.SlaResolveDueUtc = SlaClock.Add(t.CreatedUtc, policy.ResolveMinutes + t.SlaPausedMinutes, clock);
    }

    /// <summary>Stops the clock (the ticket now waits on the customer or a third party).</summary>
    public static void Pause(SupportTicket t, DateTime now) => t.SlaPausedUtc ??= now;

    /// <summary>Starts the clock again and moves the due times on by the time it was stopped.</summary>
    public async Task ResumeAsync(SupportTicket t, DateTime now, CancellationToken ct)
    {
        if (t.SlaPausedUtc is not { } since) return;
        t.SlaPausedUtc = null;
        var policy = await PolicyAsync(t.Severity, await PlanOfAsync(t, ct), ct);
        if (policy is null) return;
        t.SlaPausedMinutes += SlaClock.Between(since, now, ClockOf(policy));
        await ComputeAsync(t, ct);
    }

    /// <summary>A short description of a policy: "S2 · respond 1 h · resolve 10 h (business hours)".</summary>
    public static string Describe(SlaPolicy p) =>
        $"{TicketSeverities.Label(p.Severity)} · respond {Minutes(p.RespondMinutes)} · resolve {Minutes(p.ResolveMinutes)}" +
        (p.BusinessHoursOnly ? " (business hours)" : " (24x7)");

    public static string Minutes(int minutes)
    {
        var h = minutes / 60;
        var m = minutes % 60;
        return h == 0 ? $"{m} min" : m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// <summary>Where the ticket's clocks stand at <paramref name="now"/>.</summary>
    public static SlaDto View(SupportTicket t, DateTime now, string? policy = null)
    {
        var active = TicketStatuses.IsActive(t.Status);
        var paused = t.SlaPausedUtc is not null;
        var finishedAt = t.ResolvedUtc ?? t.ClosedUtc ?? t.SolvedUtc;

        string State(DateTime? due, DateTime? doneAt, out int? left)
        {
            left = null;
            if (due is null) return SlaStates.None;
            if (doneAt is { } done) return done <= due ? SlaStates.Met : SlaStates.Breached;
            if (!active) return SlaStates.None;
            if (paused) return SlaStates.Paused;
            left = (int)Math.Floor((due.Value - now).TotalMinutes);
            return due < now ? SlaStates.Overdue : due - now <= DueSoon ? SlaStates.DueSoon : SlaStates.Running;
        }

        var response = State(t.SlaResponseDueUtc, t.FirstResponseUtc ?? (active ? null : finishedAt), out var responseLeft);
        var resolve = State(t.SlaResolveDueUtc, active ? null : finishedAt, out var resolveLeft);

        // The clock that matters next: the response until someone has replied, then the resolution.
        var responseOpen = t.FirstResponseUtc is null && response is SlaStates.Running or SlaStates.DueSoon or
            SlaStates.Overdue or SlaStates.Paused;
        // The resolution clock only takes over early when it's the one that's overdue.
        var useResponse = responseOpen && !(response != SlaStates.Overdue && resolve == SlaStates.Overdue);
        var state = useResponse ? response : active ? resolve : resolve is SlaStates.Met or SlaStates.Breached ? resolve : SlaStates.None;
        DateTime? next = !active ? null : useResponse ? t.SlaResponseDueUtc : t.SlaResolveDueUtc;
        var minutesLeft = useResponse ? responseLeft : resolveLeft;
        return new SlaDto(policy, t.SlaResponseDueUtc, t.SlaResolveDueUtc, t.FirstResponseUtc, t.SlaPausedUtc,
            t.SlaPausedMinutes, responseLeft, resolveLeft, response, resolve, state, next, minutesLeft);
    }

    /// <summary>Active tickets past a due time (clock running).</summary>
    public static IQueryable<SupportTicket> Overdue(IQueryable<SupportTicket> q, DateTime now) =>
        q.Where(t => TicketStatuses.SlaRunning.Contains(t.Status) && t.SlaPausedUtc == null &&
                     ((t.FirstResponseUtc == null && t.SlaResponseDueUtc < now) || t.SlaResolveDueUtc < now));

    /// <summary>Active tickets due within 30 minutes and not yet overdue.</summary>
    public static IQueryable<SupportTicket> DueSoonQuery(IQueryable<SupportTicket> q, DateTime now)
    {
        var soon = now + DueSoon;
        return q.Where(t => TicketStatuses.SlaRunning.Contains(t.Status) && t.SlaPausedUtc == null &&
                            !((t.FirstResponseUtc == null && t.SlaResponseDueUtc < now) || t.SlaResolveDueUtc < now) &&
                            ((t.FirstResponseUtc == null && t.SlaResponseDueUtc <= soon) || t.SlaResolveDueUtc <= soon));
    }
}
