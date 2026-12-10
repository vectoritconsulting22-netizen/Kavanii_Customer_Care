using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

public sealed record VisitorJobResult(int DaysTotalled, int EventsDeleted, int SessionsDeleted, int VisitorsDeleted,
    int ChatsCleared);

/// <summary>
/// The nightly website-visit work: daily totals (<see cref="WebDailyStat"/>) for the last two Sydney days, then the
/// retention periods: page views after <c>Retention:Web:EventDays</c> (90), visits and remembered visitors 13 months
/// after they were last seen, and website chats that never became a lead after <c>Retention:Chat:UnlinkedMonths</c> (24).
/// </summary>
public sealed class VisitorJobs(BackOfficeDbContext db, IConfiguration configuration, TimeProvider clock)
{
    public static readonly TimeZoneInfo Sydney = Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    public static DateOnly SydneyDay(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Sydney));

    /// <summary>The UTC instant a Sydney day starts.</summary>
    public static DateTime SydneyStartUtc(DateOnly day) =>
        TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), Sydney);

    public async Task<VisitorJobResult> RunAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = SydneyDay(now);
        var totalled = 0;
        foreach (var day in new[] { today.AddDays(-1), today })
        {
            await TotalDayAsync(day, ct);
            totalled++;
        }

        var eventCutoff = now.AddDays(-VisitorSettings.EventDays(configuration));
        var events = await db.Set<WebEvent>().Where(e => e.AtUtc < eventCutoff).ExecuteDeleteAsync(ct);
        var sessionCutoff = now.AddMonths(-VisitorSettings.SessionMonths(configuration));
        var oldSessions = db.Set<WebSession>().Where(s => s.LastSeenUtc < sessionCutoff).Select(s => s.Id);
        await db.Set<WebEvent>().Where(e => oldSessions.Contains(e.SessionId)).ExecuteDeleteAsync(ct);
        var sessions = await db.Set<WebSession>().Where(s => s.LastSeenUtc < sessionCutoff).ExecuteDeleteAsync(ct);
        var oldVisitors = db.Set<WebVisitor>().Where(v => v.LastSeenUtc < sessionCutoff).Select(v => v.Id);
        await db.Set<WebSession>().Where(s => s.VisitorId != null && oldVisitors.Contains(s.VisitorId.Value))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.VisitorId, (Guid?)null), ct);
        var visitors = await db.Set<WebVisitor>().Where(v => v.LastSeenUtc < sessionCutoff).ExecuteDeleteAsync(ct);

        var chats = await ChatRetention.ClearUnlinkedAsync(db, now.AddMonths(-VisitorSettings.UnlinkedChatMonths(configuration)), now, ct);
        return new VisitorJobResult(totalled, events, sessions, visitors, chats);
    }

    /// <summary>Rebuilds one day's totals from its visits (bots left out).</summary>
    public async Task TotalDayAsync(DateOnly day, CancellationToken ct)
    {
        var from = SydneyStartUtc(day);
        var to = SydneyStartUtc(day.AddDays(1));
        var sessions = await db.Set<WebSession>().AsNoTracking()
            .Where(s => s.StartedUtc >= from && s.StartedUtc < to && !s.IsBot)
            .Select(s => new Visit(s.VisitorId, s.Channel, s.UtmSource ?? s.ReferrerHost, s.UtmCampaign,
                s.Country == null ? null : s.Region == null ? s.Country : s.Country + "-" + s.Region, s.Device,
                s.LandingPath, s.PracticeType, s.PageViews, s.EngagedSeconds, s.PricingViews > 0, s.ChatId != null,
                s.LeadId != null, s.BookingClicked))
            .ToListAsync(ct);

        await db.Set<WebDailyStat>().Where(d => d.Date == day).ExecuteDeleteAsync(ct);
        if (sessions.Count == 0) return;

        WebDailyStat Row(string dimension, string key, IReadOnlyCollection<Visit> list) => new()
        {
            Date = day, Dimension = dimension, Key = key.Length <= 200 ? key : key[..200], Sessions = list.Count,
            Visitors = list.Count(r => r.VisitorId is null) + list.Where(r => r.VisitorId is not null).Select(r => r.VisitorId).Distinct().Count(),
            PageViews = list.Sum(r => r.PageViews), EngagedSeconds = list.Sum(r => r.EngagedSeconds),
            PricingSessions = list.Count(r => r.Pricing), Chats = list.Count(r => r.Chat), Leads = list.Count(r => r.Lead),
            BookingClicks = list.Count(r => r.Booking),
        };

        var rows = new List<WebDailyStat> { Row(WebStatDimensions.All, "", sessions) };
        void By(string dimension, Func<Visit, string?> key)
        {
            foreach (var g in sessions.GroupBy(s => key(s) ?? ""))
                if (g.Key.Length > 0) rows.Add(Row(dimension, g.Key, g.ToList()));
        }
        By(WebStatDimensions.Channel, s => s.Channel);
        By(WebStatDimensions.Source, s => s.Source);
        By(WebStatDimensions.Campaign, s => s.Campaign);
        By(WebStatDimensions.Region, s => s.Region);
        By(WebStatDimensions.Device, s => s.Device);
        By(WebStatDimensions.Landing, s => s.Landing);
        By(WebStatDimensions.PracticeType, s => s.PracticeType);
        db.Set<WebDailyStat>().AddRange(rows);
        await db.SaveChangesAsync(ct);
    }

    private sealed record Visit(Guid? VisitorId, string Channel, string? Source, string? Campaign, string? Region,
        string Device, string? Landing, string? PracticeType, int PageViews, int EngagedSeconds, bool Pricing, bool Chat,
        bool Lead, bool Booking);
}
