using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Support;

// The Support Command Centre (decisions D1–D8, 2026-12-13): each agent's own read and unread state, counts for every
// ticket and channel in one call, a log of ticket events that consoles catch up from, and each agent's notification
// settings. Nothing here changes a ticket's status, owner or SLA.

// ---------- Tables ----------

/// <summary>An agent has opened a ticket (ReadUtc), or marked it unread again (ReadUtc null).</summary>
public sealed class SupportTicketRead
{
    public Guid StaffId { get; set; }
    public Guid TicketId { get; set; }
    public DateTime? ReadUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// One agent's desk settings: everything created before <see cref="ReadAllBeforeUtc"/> counts as read (Mark all as read,
/// and the launch, D1), and their notification choices.
/// </summary>
public sealed class SupportAgentSettings
{
    public Guid StaffId { get; set; }
    public DateTime ReadAllBeforeUtc { get; set; }
    public string? PreferencesJson { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Something that happened to a ticket, in order. Kept 14 days, for consoles catching up after a dropped connection.</summary>
public sealed class SupportTicketEvent
{
    public long Id { get; set; }
    public Guid TicketId { get; set; }
    public string Kind { get; set; } = TicketLiveEvents.Updated;
    public string Source { get; set; } = TicketSources.Kavanii;
    public DateTime Utc { get; set; }
    public Guid? ActorId { get; set; }

    /// <summary>For SLA events, which deadline ("response:2026-12-13T01:00:00Z"), so each is sent once.</summary>
    public string? Detail { get; set; }
}

public sealed class SupportTicketReadConfig : IEntityTypeConfiguration<SupportTicketRead>
{
    public void Configure(EntityTypeBuilder<SupportTicketRead> e)
    {
        e.ToTable("SupportTicketRead");
        e.HasKey(x => new { x.StaffId, x.TicketId });
        e.HasIndex(x => x.TicketId);
    }
}

public sealed class SupportAgentSettingsConfig : IEntityTypeConfiguration<SupportAgentSettings>
{
    public void Configure(EntityTypeBuilder<SupportAgentSettings> e)
    {
        e.ToTable("SupportAgentSettings");
        e.HasKey(x => x.StaffId);
        e.Property(x => x.PreferencesJson).HasMaxLength(4000);
    }
}

public sealed class SupportTicketEventConfig : IEntityTypeConfiguration<SupportTicketEvent>
{
    public void Configure(EntityTypeBuilder<SupportTicketEvent> e)
    {
        e.ToTable("SupportTicketEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.Detail).HasMaxLength(80);
        e.HasIndex(x => x.Utc);
        e.HasIndex(x => new { x.TicketId, x.Kind });
    }
}

// ---------- Event kinds ----------

public static class TicketLiveEvents
{
    public const string Created = "created";
    public const string CustomerReply = "customer-reply";
    public const string Assigned = "assigned";
    public const string Status = "status";
    public const string Escalated = "escalated";
    public const string Resolved = "resolved";
    public const string Reopened = "reopened";
    public const string SlaApproaching = "sla-approaching";
    public const string SlaBreached = "sla-breached";
    public const string Updated = "updated";

    public static readonly string[] All =
        [Created, CustomerReply, Assigned, Status, Escalated, Resolved, Reopened, SlaApproaching, SlaBreached, Updated];

    public static string Normalise(string? kind) => kind is not null && All.Contains(kind) ? kind : Updated;

    /// <summary>The event for a status change: resolved, reopened or plain status.</summary>
    public static string ForStatus(string status) =>
        TicketStatuses.IsSolved(status) || TicketStatuses.IsClosed(status) ? Resolved
        : status == TicketStatuses.Reopened ? Reopened
        : status == TicketStatuses.Escalated ? Escalated
        : Status;
}

// ---------- Read and unread ----------

/// <summary>
/// Read state for one agent. NEW: created after their "read all before" mark and never opened. NEW REPLY: the customer
/// wrote after they last read it (or after the mark, for a ticket they never opened). Marked unread: they asked for it.
/// </summary>
public static class TicketReads
{
    public const string New = "new";
    public const string Reply = "reply";
    public const string Marked = "unread";

    /// <summary>Their "read all before" mark; for someone who has never set one, when their account was made.</summary>
    public static async Task<DateTime> SinceAsync(BackOfficeDbContext db, Guid staffId, CancellationToken ct)
    {
        var mark = await db.SupportAgentSettings.AsNoTracking().Where(s => s.StaffId == staffId)
            .Select(s => (DateTime?)s.ReadAllBeforeUtc).FirstOrDefaultAsync(ct);
        if (mark is { } m) return m;
        return await db.StaffUsers.AsNoTracking().Where(s => s.Id == staffId).Select(s => (DateTime?)s.CreatedUtc)
            .FirstOrDefaultAsync(ct) ?? DateTime.MinValue;
    }

    public static IQueryable<SupportTicketRead> Of(BackOfficeDbContext db, Guid staffId) =>
        db.SupportTicketReads.Where(r => r.StaffId == staffId);

    public static Expression<Func<SupportTicket, bool>> IsNew(IQueryable<SupportTicketRead> reads, DateTime since) =>
        t => !reads.Any(r => r.TicketId == t.Id) && t.CreatedUtc > since;

    public static Expression<Func<SupportTicket, bool>> IsReply(IQueryable<SupportTicketRead> reads, DateTime since) =>
        t => reads.Any(r => r.TicketId == t.Id && r.ReadUtc != null && t.LastCustomerActivityUtc > r.ReadUtc) ||
             (!reads.Any(r => r.TicketId == t.Id) && t.CreatedUtc <= since && t.LastCustomerActivityUtc > since);

    public static Expression<Func<SupportTicket, bool>> IsUnread(IQueryable<SupportTicketRead> reads, DateTime since) =>
        t => reads.Any(r => r.TicketId == t.Id && (r.ReadUtc == null || t.LastCustomerActivityUtc > r.ReadUtc)) ||
             (!reads.Any(r => r.TicketId == t.Id) && (t.CreatedUtc > since || t.LastCustomerActivityUtc > since));

    /// <summary>new, reply, unread (marked) or null, for tickets already loaded.</summary>
    public static string? Mark(SupportTicket t, SupportTicketRead? read, DateTime since)
    {
        if (read is null)
            return t.CreatedUtc > since ? New : t.LastCustomerActivityUtc > since ? Reply : null;
        if (read.ReadUtc is null) return Marked;
        return t.LastCustomerActivityUtc > read.ReadUtc ? Reply : null;
    }

    public static async Task<Dictionary<Guid, SupportTicketRead>> ForAsync(BackOfficeDbContext db, Guid staffId,
        IReadOnlyCollection<Guid> ticketIds, CancellationToken ct) =>
        await db.SupportTicketReads.AsNoTracking().Where(r => r.StaffId == staffId && ticketIds.Contains(r.TicketId))
            .ToDictionaryAsync(r => r.TicketId, ct);

    /// <summary>Records that the agent has read (or wants unread) a ticket. Never touches the ticket itself.</summary>
    public static async Task SetAsync(BackOfficeDbContext db, Guid staffId, Guid ticketId, DateTime? readUtc, DateTime now,
        CancellationToken ct)
    {
        var row = await db.SupportTicketReads.FirstOrDefaultAsync(r => r.StaffId == staffId && r.TicketId == ticketId, ct);
        if (row is null) db.SupportTicketReads.Add(row = new SupportTicketRead { StaffId = staffId, TicketId = ticketId });
        row.ReadUtc = readUtc;
        row.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
    }
}

// ---------- The queue's filters (shared by the list and the summary) ----------

/// <summary>Every filter of the ticket list. Bound from the query string.</summary>
public sealed class TicketFilter
{
    public string? Status { get; set; }
    public string? Assignee { get; set; }
    public Guid? PracticeId { get; set; }
    public string? Search { get; set; }
    public string? Source { get; set; }
    public string? Priority { get; set; }
    public string? Tag { get; set; }
    public string? View { get; set; }
    public string? Severity { get; set; }
    public string? Category { get; set; }

    /// <summary>any (every unread kind), new, reply or unread (marked).</summary>
    public string? Unread { get; set; }

    /// <summary>overdue, due-soon, on-track or none.</summary>
    public string? Sla { get; set; }

    /// <summary>Created on or after this day (Sydney), and on or before <see cref="To"/>.</summary>
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
}

public static class TicketQueries
{
    public static readonly string[] Sorts = ["activity", "sla", "priority", "created"];

    /// <summary>The filtered tickets, or the problem with a filter.</summary>
    public static (IQueryable<SupportTicket>? Query, string? Problem) Apply(BackOfficeDbContext db, TicketFilter f, Guid me,
        DateTime since, DateTime now)
    {
        var query = db.SupportTickets.AsNoTracking();

        var wanted = (f.Status ?? "active").Trim().ToLowerInvariant();
        if (wanted == "active") query = query.Where(t => TicketStatuses.Active.Contains(t.Status));
        else if (wanted == "all") { }
        else if (TicketStatuses.IsValid(wanted)) query = query.Where(t => t.Status == wanted);
        else if (TicketStatuses.KavaniiStatuses.Contains(wanted))
        {
            var group = TicketStatuses.FromKavanii(wanted);
            query = query.Where(t => group.Contains(t.Status));
        }
        else return (null, "Choose a status from the list, active or all.");

        switch ((f.View ?? "").Trim().ToLowerInvariant())
        {
            case "":
            case "all":
                break;
            case "mine":
                query = query.Where(t => t.AssigneeId == me && TicketStatuses.Active.Contains(t.Status));
                break;
            case "unassigned":
                query = query.Where(t => t.AssigneeId == null && TicketStatuses.Active.Contains(t.Status));
                break;
            case "overdue":
                query = SlaEngine.Overdue(query, now);
                break;
            case "due-soon":
                query = SlaEngine.DueSoonQuery(query, now);
                break;
            case "pending-customer":
                query = query.Where(t => t.Status == TicketStatuses.PendingCustomer || t.Status == TicketStatuses.Pending);
                break;
            case "escalated":
                query = query.Where(t => t.Status == TicketStatuses.Escalated);
                break;
            case "priority-check":
                // The AI wasn't sure of the priority: an agent is to set it.
                query = query.Where(t => t.PriorityCheckNeeded && TicketStatuses.Active.Contains(t.Status));
                break;
            case "new":
                // Unread for this agent, of any kind, and still being worked.
                query = query.Where(TicketReads.IsUnread(TicketReads.Of(db, me), since))
                    .Where(t => TicketStatuses.Active.Contains(t.Status));
                break;
            default:
                return (null,
                    "View must be mine, unassigned, overdue, due-soon, pending-customer, escalated, priority-check or new.");
        }
        if (!string.IsNullOrWhiteSpace(f.Severity))
        {
            var sev = TicketSeverities.Read(f.Severity);
            if (sev is null) return (null, "Severity must be S1, S2, S3 or S4.");
            query = query.Where(t => t.Severity == sev);
        }
        if (!string.IsNullOrWhiteSpace(f.Category))
        {
            var cat = f.Category.Trim().ToLowerInvariant();
            query = query.Where(t => t.DeskCategory == cat);
        }

        switch ((f.Assignee ?? "").Trim().ToLowerInvariant())
        {
            case "":
            case "anyone":
                break;
            case "me":
                query = query.Where(t => t.AssigneeId == me);
                break;
            case "none":
                query = query.Where(t => t.AssigneeId == null);
                break;
            default:
                if (!Guid.TryParse(f.Assignee, out var assigneeId)) return (null, "Choose an assignee from the list.");
                query = query.Where(t => t.AssigneeId == assigneeId);
                break;
        }

        if (f.PracticeId is { } p) query = query.Where(t => t.PracticeId == p);
        if (!string.IsNullOrWhiteSpace(f.Source))
        {
            var s = f.Source.Trim().ToLowerInvariant();
            if (!TicketSources.All.Contains(s))
                return (null, "Source must be kavanii, chat, email, import, web-chat or phone.");
            query = query.Where(t => t.Source == s);
        }
        if (!string.IsNullOrWhiteSpace(f.Priority))
        {
            var pr = f.Priority.Trim().ToLowerInvariant();
            if (!TicketPriorities.IsValid(pr)) return (null, "Priority must be none, low, medium, high or urgent.");
            query = query.Where(t => t.Priority == pr);
        }
        if (!string.IsNullOrWhiteSpace(f.Tag))
        {
            // Tags are stored as "a,b,c", so match a whole tag only.
            var tg = f.Tag.Trim().ToLowerInvariant();
            query = query.Where(t => t.Tags != null && ("," + t.Tags + ",").Contains("," + tg + ","));
        }
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var term = f.Search.Trim();
            var lower = term.ToLowerInvariant();
            var number = TicketNumbers.Parse(term) ?? -1;
            var upper = term.ToUpperInvariant();
            query = query.Where(t => (t.Reference == null && t.Number == number) ||
                                     (t.Reference != null && t.Reference.Contains(upper)) || t.Subject.ToLower().Contains(lower) ||
                                     (t.RequesterEmail != null && t.RequesterEmail.Contains(lower)) ||
                                     (t.RequesterName != null && t.RequesterName.ToLower().Contains(lower)) ||
                                     (t.PracticeName != null && t.PracticeName.ToLower().Contains(lower)) ||
                                     t.ExternalRef == "import:" + term);
        }

        switch ((f.Unread ?? "").Trim().ToLowerInvariant())
        {
            case "":
                break;
            case "any":
                query = query.Where(TicketReads.IsUnread(TicketReads.Of(db, me), since));
                break;
            case TicketReads.New:
                query = query.Where(TicketReads.IsNew(TicketReads.Of(db, me), since));
                break;
            case TicketReads.Reply:
                query = query.Where(TicketReads.IsReply(TicketReads.Of(db, me), since));
                break;
            case TicketReads.Marked:
                var reads = TicketReads.Of(db, me);
                query = query.Where(t => reads.Any(r => r.TicketId == t.Id && r.ReadUtc == null));
                break;
            default:
                return (null, "Unread must be any, new, reply or unread.");
        }

        switch ((f.Sla ?? "").Trim().ToLowerInvariant())
        {
            case "":
                break;
            case "overdue":
                query = SlaEngine.Overdue(query, now);
                break;
            case "due-soon":
                query = SlaEngine.DueSoonQuery(query, now);
                break;
            case "on-track":
                var soon = now + SlaEngine.DueSoon;
                query = query.Where(t => TicketStatuses.SlaRunning.Contains(t.Status) && t.SlaPausedUtc == null &&
                                         !((t.FirstResponseUtc == null && t.SlaResponseDueUtc <= soon) ||
                                           t.SlaResolveDueUtc <= soon) &&
                                         ((t.FirstResponseUtc == null && t.SlaResponseDueUtc != null) ||
                                          t.SlaResolveDueUtc != null));
                break;
            case "none":
                query = query.Where(t => !TicketStatuses.SlaRunning.Contains(t.Status) || t.SlaPausedUtc != null ||
                                         ((t.FirstResponseUtc != null || t.SlaResponseDueUtc == null) &&
                                          t.SlaResolveDueUtc == null));
                break;
            default:
                return (null, "SLA must be overdue, due-soon, on-track or none.");
        }

        if (f.From is { } from)
        {
            var start = SydneyDay(from);
            query = query.Where(t => t.CreatedUtc >= start);
        }
        if (f.To is { } to)
        {
            var end = SydneyDay(to.AddDays(1));
            query = query.Where(t => t.CreatedUtc < end);
        }
        return (query, null);
    }

    /// <summary>Unread first (when asked), then the chosen order: latest activity (default), SLA due, priority or created.</summary>
    public static IQueryable<SupportTicket> Order(IQueryable<SupportTicket> query, string? sort, bool unreadFirst,
        IQueryable<SupportTicketRead> reads, DateTime since)
    {
        IOrderedQueryable<SupportTicket>? ordered = null;
        if (unreadFirst) ordered = query.OrderByDescending(TicketReads.IsUnread(reads, since));

        IOrderedQueryable<SupportTicket> Then<TKey>(Expression<Func<SupportTicket, TKey>> key, bool descending) =>
            ordered is null
                ? descending ? query.OrderByDescending(key) : query.OrderBy(key)
                : descending ? ordered.ThenByDescending(key) : ordered.ThenBy(key);

        ordered = (sort ?? "activity").Trim().ToLowerInvariant() switch
        {
            // The deadline that matters next: the reply while it's still owed, then the resolution. None last.
            "sla" => Then(t => (t.FirstResponseUtc == null ? t.SlaResponseDueUtc : t.SlaResolveDueUtc) == null ? 1 : 0, false)
                .ThenBy(t => t.FirstResponseUtc == null ? t.SlaResponseDueUtc : t.SlaResolveDueUtc),
            "priority" => Then(t => t.Priority == TicketPriorities.Urgent ? 0
                    : t.Priority == TicketPriorities.High ? 1
                    : t.Priority == TicketPriorities.Medium ? 2
                    : t.Priority == TicketPriorities.Low ? 3 : 4, false)
                .ThenByDescending(t => t.UpdatedUtc),
            "created" => Then(t => t.CreatedUtc, true),
            _ => Then(t => t.UpdatedUtc, true),
        };
        return ordered.ThenByDescending(t => t.Number);
    }

    private static DateTime SydneyDay(DateOnly day)
    {
        var zone = SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;
        return TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), zone);
    }
}

// ---------- Settings ----------

/// <summary>An agent's notification choices (D4: kept on the server). Nothing here can turn off a required control.</summary>
public sealed record NotificationPrefs(
    bool Sound = true,
    bool Desktop = false,
    IReadOnlyList<string>? Channels = null,
    bool Assigned = true,
    bool Unassigned = true,
    bool SlaWarnings = true,
    bool Escalations = true,
    bool Replies = true,
    string Sort = "activity")
{
    public static readonly NotificationPrefs Default = new();

    public static NotificationPrefs Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;
        try { return JsonSerializer.Deserialize<NotificationPrefs>(json, SupportDesk.PayloadJson) ?? Default; }
        catch (JsonException) { return Default; }
    }
}

// ---------- DTOs ----------

public sealed record CardCountsDto(int All, int New, int Mine, int Unassigned, int PriorityCheck, int Overdue, int DueSoon,
    int PendingCustomer, int Escalated);

public sealed record ChannelSummaryDto(string Source, int Total, int New, int Replies, int Unread, int Unassigned,
    int Overdue, int DueSoon, DateTime? LatestUtc);

public sealed record TicketSummaryDto(CardCountsDto Cards, int Total, IReadOnlyList<ChannelSummaryDto> Channels,
    long LastEventId);

public sealed record TicketEventDto(long Id, Guid TicketId, string Kind, string Source, DateTime Utc, string Number,
    string Subject, string Status, Guid? AssigneeId, string? Detail, Guid? ActorId);

public sealed record TicketEventPageDto(IReadOnlyList<TicketEventDto> Items, long LastEventId, bool Reset);

public sealed record ReadStateDto(Guid TicketId, string? Unread);

public sealed record DeskSettingsDto(NotificationPrefs Notifications, DateTime ReadAllBeforeUtc, bool CanAct);

// ---------- Endpoints ----------

public static class CommandCentreEndpoints
{
    public static readonly TimeSpan EventsKept = TimeSpan.FromDays(14);

    public static void MapCommandCentreEndpoints(this IEndpointRouteBuilder app)
    {
        // Read state and settings are each agent's own, so anyone who can see tickets has them (Billing too).
        var view = app.MapGroup("/api/support").WithTags("Support desk").RequireAuthorization(Policies.SupportView);
        view.MapGet("/tickets/summary", Summary);
        view.MapGet("/events", Events);
        view.MapPost("/tickets/{id:guid}/read", (Guid id, ClaimsPrincipal user, SupportDesk desk, SupportLive live,
            CancellationToken ct) => SetRead(id, true, user, desk, live, ct));
        view.MapPost("/tickets/{id:guid}/unread", (Guid id, ClaimsPrincipal user, SupportDesk desk, SupportLive live,
            CancellationToken ct) => SetRead(id, false, user, desk, live, ct));
        view.MapPost("/tickets/read-all", ReadAll);
        view.MapGet("/me/settings", GetSettings);
        view.MapPut("/me/settings", PutSettings);
    }

    /// <summary>
    /// The cards (fixed views, as the pills were) and, for the list's current filters, a row per channel: total, NEW, new
    /// replies, unread, unassigned, overdue, due soon and the latest activity.
    /// </summary>
    private static async Task<IResult> Summary([AsParameters] TicketFilter filter, ClaimsPrincipal user, SupportDesk desk,
        CancellationToken ct)
    {
        var db = desk.Db;
        var now = desk.Now;
        var me = SupportStaffEndpoints.Me(user).Id;
        var since = await TicketReads.SinceAsync(db, me, ct);
        var (query, problem) = TicketQueries.Apply(db, filter, me, since, now);
        if (query is null) return SupportStaffEndpoints.Problem(StatusCodes.Status400BadRequest, problem!);

        var reads = TicketReads.Of(db, me);
        var tickets = db.SupportTickets.AsNoTracking();
        var active = tickets.Where(t => TicketStatuses.Active.Contains(t.Status));
        var cards = new CardCountsDto(
            All: await active.CountAsync(ct),
            New: await active.Where(TicketReads.IsUnread(reads, since)).CountAsync(ct),
            Mine: await active.CountAsync(t => t.AssigneeId == me, ct),
            Unassigned: await active.CountAsync(t => t.AssigneeId == null, ct),
            PriorityCheck: await active.CountAsync(t => t.PriorityCheckNeeded, ct),
            Overdue: await SlaEngine.Overdue(active, now).CountAsync(ct),
            DueSoon: await SlaEngine.DueSoonQuery(active, now).CountAsync(ct),
            PendingCustomer: await tickets.CountAsync(t =>
                t.Status == TicketStatuses.PendingCustomer || t.Status == TicketStatuses.Pending, ct),
            Escalated: await tickets.CountAsync(t => t.Status == TicketStatuses.Escalated, ct));

        static async Task<Dictionary<string, int>> BySource(IQueryable<SupportTicket> q, CancellationToken ct) =>
            await q.GroupBy(t => t.Source).Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

        var total = await BySource(query, ct);
        var fresh = await BySource(query.Where(TicketReads.IsNew(reads, since)), ct);
        var replies = await BySource(query.Where(TicketReads.IsReply(reads, since)), ct);
        var unread = await BySource(query.Where(TicketReads.IsUnread(reads, since)), ct);
        var unassigned = await BySource(query.Where(t => t.AssigneeId == null), ct);
        var overdue = await BySource(SlaEngine.Overdue(query, now), ct);
        var dueSoon = await BySource(SlaEngine.DueSoonQuery(query, now), ct);
        // Latest activity per channel: one small query per channel that has tickets (at most six).
        var latest = new Dictionary<string, DateTime>();
        foreach (var source in total.Keys)
            latest[source] = await query.Where(t => t.Source == source).MaxAsync(t => t.UpdatedUtc, ct);

        int Of(Dictionary<string, int> d, string s) => d.TryGetValue(s, out var n) ? n : 0;
        var channels = TicketSources.All.Where(total.ContainsKey)
            .Select(s => new ChannelSummaryDto(s, Of(total, s), Of(fresh, s), Of(replies, s), Of(unread, s),
                Of(unassigned, s), Of(overdue, s), Of(dueSoon, s), latest.TryGetValue(s, out var l) ? l : null))
            .ToList();
        var lastEvent = await db.SupportTicketEvents.MaxAsync(e => (long?)e.Id, ct) ?? 0;
        return Results.Ok(new TicketSummaryDto(cards, total.Values.Sum(), channels, lastEvent));
    }

    /// <summary>
    /// Ticket events after <paramref name="after"/>, oldest first (at most 200). Reset is true when some were already
    /// cleared away (older than 14 days): the console then reloads everything instead.
    /// </summary>
    private static async Task<IResult> Events(long? after, int? limit, SupportDesk desk, CancellationToken ct)
    {
        var db = desk.Db;
        var start = after ?? 0;
        var take = Math.Clamp(limit ?? 200, 1, 500);
        var last = await db.SupportTicketEvents.MaxAsync(e => (long?)e.Id, ct) ?? 0;
        var first = await db.SupportTicketEvents.MinAsync(e => (long?)e.Id, ct);
        var reset = start > 0 && first is { } f && start < f - 1;
        var rows = await (from e in db.SupportTicketEvents.AsNoTracking()
                join t in db.SupportTickets.AsNoTracking() on e.TicketId equals t.Id
                where e.Id > start
                orderby e.Id
                select new { e, t.Number, t.Reference, t.Subject, t.Status, t.AssigneeId })
            .Take(take).ToListAsync(ct);
        var items = rows.Select(x => new TicketEventDto(x.e.Id, x.e.TicketId, x.e.Kind, x.e.Source, x.e.Utc,
            x.Reference ?? TicketNumbers.Format(x.Number), SafeSubject(x.Subject), x.Status, x.AssigneeId, x.e.Detail,
            x.e.ActorId)).ToList();
        return Results.Ok(new TicketEventPageDto(items, last, reset));
    }

    /// <summary>The subject as a notification may show it (D5): patient identifiers masked, kept short.</summary>
    public static string SafeSubject(string subject)
    {
        var masked = PatientDataMask.Mask(subject, out _);
        return masked.Length <= 120 ? masked : masked[..119] + "…";
    }

    private static async Task<IResult> SetRead(Guid id, bool read, ClaimsPrincipal user, SupportDesk desk, SupportLive live,
        CancellationToken ct)
    {
        var db = desk.Db;
        var ticket = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
        if (ticket is null) return SupportStaffEndpoints.TicketNotFound();
        var me = SupportStaffEndpoints.Me(user).Id;
        var now = desk.Now;
        await TicketReads.SetAsync(db, me, id, read ? now : null, now, ct);
        var since = await TicketReads.SinceAsync(db, me, ct);
        var row = await db.SupportTicketReads.AsNoTracking().FirstAsync(r => r.StaffId == me && r.TicketId == id, ct);
        await live.PersonalAsync(me, LiveKinds.Read, id);
        return Results.Ok(new ReadStateDto(id, TicketReads.Mark(ticket, row, since)));
    }

    /// <summary>Everything up to now counts as read for this agent (asked to confirm in the page). Audited (D7).</summary>
    private static async Task<IResult> ReadAll(ClaimsPrincipal user, SupportDesk desk, SupportLive live, AuditLog audit,
        CancellationToken ct)
    {
        var db = desk.Db;
        var agent = SupportStaffEndpoints.Me(user);
        var now = desk.Now;
        var unread = await TicketQueries.Apply(db, new TicketFilter { Unread = "any" }, agent.Id,
            await TicketReads.SinceAsync(db, agent.Id, ct), now).Query!.CountAsync(ct);
        var settings = await db.SupportAgentSettings.FirstOrDefaultAsync(s => s.StaffId == agent.Id, ct);
        if (settings is null) db.SupportAgentSettings.Add(settings = new SupportAgentSettings { StaffId = agent.Id });
        settings.ReadAllBeforeUtc = now;
        settings.UpdatedUtc = now;
        // Rows from before the mark mean nothing now (and a "marked unread" one would outlive it).
        db.SupportTicketReads.RemoveRange(db.SupportTicketReads.Where(r => r.StaffId == agent.Id));
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditActorTypes.Staff, agent.Id.ToString(), agent.Name, SupportAuditActions.ReadAll,
            "Support desk", AuditStatus.Success, $"Marked {unread} unread tickets as read.");
        await live.PersonalAsync(agent.Id, LiveKinds.Read);
        return Results.Ok(new { marked = unread, readAllBeforeUtc = now });
    }

    private static async Task<IResult> GetSettings(ClaimsPrincipal user, SupportDesk desk, CancellationToken ct)
    {
        var me = SupportStaffEndpoints.Me(user).Id;
        var row = await desk.Db.SupportAgentSettings.AsNoTracking().FirstOrDefaultAsync(s => s.StaffId == me, ct);
        return Results.Ok(new DeskSettingsDto(NotificationPrefs.Read(row?.PreferencesJson),
            row?.ReadAllBeforeUtc ?? await TicketReads.SinceAsync(desk.Db, me, ct), CanAct(user)));
    }

    /// <summary>Can act on tickets (Support and Admin): only they get pop-up notifications by default (D2).</summary>
    private static bool CanAct(ClaimsPrincipal user) => user.HasClaim(Perms.ClaimType, Perms.TicketsEdit);

    private static async Task<IResult> PutSettings(NotificationPrefs? request, ClaimsPrincipal user, SupportDesk desk,
        CancellationToken ct)
    {
        if (request is null) return SupportStaffEndpoints.Problem(StatusCodes.Status400BadRequest, "Send the settings.");
        if (!TicketQueries.Sorts.Contains(request.Sort))
            return SupportStaffEndpoints.Problem(StatusCodes.Status400BadRequest, "Sort must be activity, sla, priority or created.");
        var channels = request.Channels?.Select(c => c.Trim().ToLowerInvariant()).Distinct().ToList();
        if (channels is not null && channels.Any(c => !TicketSources.All.Contains(c)))
            return SupportStaffEndpoints.Problem(StatusCodes.Status400BadRequest, "Choose channels from the list.");
        var clean = request with { Channels = channels is { Count: > 0 } ? channels : null };

        var db = desk.Db;
        var me = SupportStaffEndpoints.Me(user).Id;
        var now = desk.Now;
        var row = await db.SupportAgentSettings.FirstOrDefaultAsync(s => s.StaffId == me, ct);
        if (row is null)
            db.SupportAgentSettings.Add(row = new SupportAgentSettings
            {
                StaffId = me, ReadAllBeforeUtc = await TicketReads.SinceAsync(db, me, ct),
            });
        row.PreferencesJson = JsonSerializer.Serialize(clean, SupportDesk.PayloadJson);
        row.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new DeskSettingsDto(clean, row.ReadAllBeforeUtc, CanAct(user)));
    }
}

// ---------- SLA warnings ----------

/// <summary>
/// Run with the support housekeeping (every minute while the Back Office is in use): sends "SLA approaching" and "SLA
/// breached" once per ticket and deadline, using the SLA engine's own rules, and clears events older than 14 days.
/// </summary>
public static class TicketSlaWatch
{
    /// <summary>A deadline passed longer ago than this isn't announced (after a long quiet spell, or the first run).</summary>
    public static readonly TimeSpan Recent = TimeSpan.FromHours(24);

    public static async Task<int> RunAsync(IServiceProvider services, CancellationToken ct)
    {
        var desk = services.GetRequiredService<SupportDesk>();
        var live = services.GetRequiredService<SupportLive>();
        var db = desk.Db;
        var now = desk.Now;
        var sent = 0;

        var all = db.SupportTickets.AsNoTracking();
        var recent = now - Recent;
        var breached = await SlaEngine.Overdue(all, now)
            .Where(t => (t.FirstResponseUtc == null && t.SlaResponseDueUtc >= recent) || t.SlaResolveDueUtc >= recent)
            .Select(t => new { t.Id, t.FirstResponseUtc, t.SlaResponseDueUtc, t.SlaResolveDueUtc }).Take(200).ToListAsync(ct);
        foreach (var t in breached)
        {
            var (which, due) = t.FirstResponseUtc is null && t.SlaResponseDueUtc < now
                ? ("response", t.SlaResponseDueUtc!.Value) : ("resolve", t.SlaResolveDueUtc!.Value);
            if (await SendOnceAsync(db, live, t.Id, TicketLiveEvents.SlaBreached, $"{which}:{due:O}", ct)) sent++;
        }

        var approaching = await SlaEngine.DueSoonQuery(all, now)
            .Select(t => new { t.Id, t.FirstResponseUtc, t.SlaResponseDueUtc, t.SlaResolveDueUtc }).Take(200).ToListAsync(ct);
        var soon = now + SlaEngine.DueSoon;
        foreach (var t in approaching)
        {
            var (which, due) = t.FirstResponseUtc is null && t.SlaResponseDueUtc <= soon
                ? ("response", t.SlaResponseDueUtc!.Value) : ("resolve", t.SlaResolveDueUtc!.Value);
            if (await SendOnceAsync(db, live, t.Id, TicketLiveEvents.SlaApproaching, $"{which}:{due:O}", ct)) sent++;
        }

        var cutoff = now - CommandCentreEndpoints.EventsKept;
        await db.SupportTicketEvents.Where(e => e.Utc < cutoff).ExecuteDeleteAsync(ct);
        return sent;
    }

    private static async Task<bool> SendOnceAsync(BackOfficeDbContext db, SupportLive live, Guid ticketId, string kind,
        string detail, CancellationToken ct)
    {
        if (await db.SupportTicketEvents.AnyAsync(e => e.TicketId == ticketId && e.Kind == kind && e.Detail == detail, ct))
            return false;
        await live.ChangedAsync(LiveKinds.Ticket, ticketId, kind, null, detail);
        return true;
    }
}
