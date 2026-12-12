using System.Security.Claims;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

public sealed record LiveVisitorRow(Guid Id, DateTime StartedUtc, DateTime LastSeenUtc, bool Online, string? Country,
    string? Region, string? City, string? Network, string Device, string? Os, string? Browser, string Channel,
    string? Source, string? Campaign, string? Landing, string? CurrentPath, string? CurrentTitle, int PageViews,
    int EngagedSeconds, int PricingViews, int FeatureViews, bool Returning, int? Visits, bool ChatOpened,
    bool BookingClicked, Guid? ChatId, string? ChatState, string? Name, string? Email, Guid? LeadId, string? LeadName,
    string? LeadBand, int? LeadScore);

public sealed record LiveVisitorsDto(int OnlineCount, int TodayCount, int OnlineMinutes, IReadOnlyList<LiveVisitorRow> Online,
    IReadOnlyList<LiveVisitorRow> Earlier, bool Tracking, bool NetworkNames);

public sealed record VisitEventDto(DateTime AtUtc, string Kind, string? Path, string? Title, string? Group);

public sealed record EarlierVisitDto(Guid Id, DateTime StartedUtc, int PageViews, int EngagedSeconds, string? Landing,
    string Channel);

public sealed record LiveVisitorDetailDto(LiveVisitorRow Visit, string? TimeZone, IReadOnlyList<VisitEventDto> Events,
    IReadOnlyList<EarlierVisitDto> EarlierVisits);

/// <summary>
/// Marketing → Results → Live visitors: who's on kavanii.com.au now (seen in the last few minutes), who visited today,
/// and each visit's pages in order. Everyone the website script tracks, whether or not they chat. Approximate location
/// and the network's name only: the IP address is never stored.
/// </summary>
public static class LiveVisitorsEndpoints
{
    /// <summary>A visit counts as "on the site now" when its page sent something this recently (a heartbeat is every 15 s).</summary>
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(3);

    public static void MapLiveVisitorsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/marketing/visitors").WithTags("Marketing: live visitors").RequireAuthorization(Policies.Staff);
        g.MapGet("/live", Live);
        g.MapGet("/{id:guid}", Detail);
    }

    private static IResult Forbidden() => Results.Problem(statusCode: 403, title: "You don't have access to this.");

    private static async Task<IResult> Live(int? hours, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        INetworkLookup networks, TimeProvider clock, CancellationToken ct)
    {
        if (!Perms.Can(user, WebInsightsEndpoints.ViewPerms)) return Forbidden();
        var now = clock.GetUtcNow().UtcDateTime;
        var since = now.AddHours(-(hours is >= 1 and <= 168 ? hours.Value : 24));
        var onlineSince = now - OnlineWindow;
        var sessions = await db.Set<WebSession>().AsNoTracking()
            .Where(s => !s.IsBot && s.LastSeenUtc >= since && s.PageViews > 0)
            .OrderByDescending(s => s.LastSeenUtc).Take(300).ToListAsync(ct);
        var rows = await RowsAsync(db, sessions, onlineSince, ct);
        var online = rows.Where(r => r.Online).ToList();
        return Results.Ok(new LiveVisitorsDto(online.Count, rows.Count, (int)OnlineWindow.TotalMinutes, online,
            rows.Where(r => !r.Online).Take(200).ToList(), VisitorSettings.TrackingOn(config),
            networks is MmdbNetworkLookup m && m.Loaded));
    }

    private static async Task<IResult> Detail(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        if (!Perms.Can(user, WebInsightsEndpoints.ViewPerms)) return Forbidden();
        var session = await db.Set<WebSession>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (session is null) return Results.Problem(statusCode: 404, title: "That visit isn't there any more.");
        var now = clock.GetUtcNow().UtcDateTime;
        var row = (await RowsAsync(db, [session], now - OnlineWindow, ct))[0];
        var events = await db.Set<WebEvent>().AsNoTracking().Where(e => e.SessionId == id)
            .OrderBy(e => e.Id).Take(300).Select(e => new VisitEventDto(e.AtUtc, e.Kind, e.Path, e.Title, e.Group)).ToListAsync(ct);
        // Earlier visits only when the browser chose "remember me".
        var earlier = session.VisitorId is { } visitor
            ? await db.Set<WebSession>().AsNoTracking()
                .Where(s => s.VisitorId == visitor && s.Id != id && !s.IsBot)
                .OrderByDescending(s => s.StartedUtc).Take(20)
                .Select(s => new EarlierVisitDto(s.Id, s.StartedUtc, s.PageViews, s.EngagedSeconds, s.LandingPath, s.Channel))
                .ToListAsync(ct)
            : [];
        return Results.Ok(new LiveVisitorDetailDto(row, session.TimeZone, events,
            earlier.Select(e => e with { Channel = Channels.Label(e.Channel) }).ToList()));
    }

    private static async Task<List<LiveVisitorRow>> RowsAsync(BackOfficeDbContext db, List<WebSession> sessions,
        DateTime onlineSince, CancellationToken ct)
    {
        var ids = sessions.Select(s => s.Id).ToList();
        // The page each visit is on: its latest page view.
        var lastIds = await db.Set<WebEvent>().AsNoTracking()
            .Where(e => ids.Contains(e.SessionId) && e.Kind == WebEventKinds.PageView)
            .GroupBy(e => e.SessionId).Select(g => g.Max(e => e.Id)).ToListAsync(ct);
        var pages = await db.Set<WebEvent>().AsNoTracking().Where(e => lastIds.Contains(e.Id))
            .Select(e => new { e.SessionId, e.Path, e.Title }).ToDictionaryAsync(e => e.SessionId, ct);

        var chatIds = sessions.Where(s => s.ChatId != null).Select(s => s.ChatId!.Value).ToList();
        var chats = await db.SupportChats.AsNoTracking().Where(c => chatIds.Contains(c.Id))
            .Join(db.SupportTickets.AsNoTracking(), c => c.TicketId, t => t.Id,
                (c, t) => new { c.Id, c.State, t.RequesterName, t.RequesterEmail })
            .ToDictionaryAsync(c => c.Id, ct);

        var visitorIds = sessions.Where(s => s.VisitorId != null).Select(s => s.VisitorId!.Value).Distinct().ToList();
        var visitors = await db.Set<WebVisitor>().AsNoTracking().Where(v => visitorIds.Contains(v.Id))
            .Select(v => new { v.Id, v.Visits, v.LeadId }).ToDictionaryAsync(v => v.Id, ct);

        var leadIds = sessions.Select(s => s.LeadId ?? (s.VisitorId is { } v && visitors.TryGetValue(v, out var w) ? w.LeadId : null))
            .Where(l => l != null).Select(l => l!.Value).Distinct().ToList();
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id))
            .Select(l => new { l.Id, l.PracticeName, l.ContactName, l.ContactEmail, l.Band, l.Score }).ToDictionaryAsync(l => l.Id, ct);

        return sessions.Select(s =>
        {
            pages.TryGetValue(s.Id, out var page);
            var chat = s.ChatId is { } c && chats.TryGetValue(c, out var found) ? found : null;
            var visitor = s.VisitorId is { } v && visitors.TryGetValue(v, out var vv) ? vv : null;
            var leadId = s.LeadId ?? visitor?.LeadId;
            var lead = leadId is { } l && leads.TryGetValue(l, out var ll) ? ll : null;
            return new LiveVisitorRow(s.Id, s.StartedUtc, s.LastSeenUtc, s.LastSeenUtc >= onlineSince, s.Country, s.Region,
                s.City, s.Network, s.Device, s.Os, s.Browser, Channels.Label(s.Channel), s.UtmSource ?? s.ReferrerHost,
                s.UtmCampaign, s.LandingPath, page?.Path, page?.Title, s.PageViews, s.EngagedSeconds, s.PricingViews,
                s.FeatureViews, s.Returning, visitor?.Visits, s.ChatOpened, s.BookingClicked, s.ChatId, chat?.State,
                chat?.RequesterName ?? lead?.ContactName, chat?.RequesterEmail ?? lead?.ContactEmail, leadId,
                lead is { PracticeName.Length: > 0 } ? lead.PracticeName : null, lead?.Band, lead?.Score);
        }).ToList();
    }
}

/// <summary>Attribution channels as people say them.</summary>
public static class Channels
{
    public static string Label(string? channel) => channel switch
    {
        null or "" => "Direct",
        AttributionChannels.Organic => "Search (organic)",
        AttributionChannels.Paid => "Paid ads",
        AttributionChannels.Email => "Email",
        AttributionChannels.Social => "Social",
        AttributionChannels.Referral => "Other websites",
        AttributionChannels.Direct => "Direct",
        _ => char.ToUpperInvariant(channel[0]) + channel[1..],
    };
}
