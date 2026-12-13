using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>A batch from the chat script: the tab's visit key, the visitor key only after "remember me", and events.</summary>
public sealed record VisitPost(string? Session, string? Visitor, string? TimeZone, List<VisitEventPost>? Events);

/// <summary>One event. <see cref="Value"/>: seconds in view for heartbeats.</summary>
public sealed record VisitEventPost(string? Kind, string? Url, string? Referrer, string? Title, int? Value);

/// <summary>The privacy panel's choice: remember this browser across visits, or not (which forgets it).</summary>
public sealed record VisitConsentPost(string? Session, string? Visitor, bool Remember);

public enum VisitOutcome { Recorded, Ignored, Refused }

/// <summary>
/// Records what the chat script sends. Nothing about the person: the visit's random key, the page path and UTM tags,
/// approximate location from the hosting edge, the device type, and what they did. A visit is linked to another only
/// when the browser chose "remember me", and never when it sends Global Privacy Control or Do Not Track.
/// </summary>
public sealed class VisitRecorder(BackOfficeDbContext db, IConfiguration configuration, TimeProvider clock,
    INetworkLookup? networks = null)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>The browser asked not to be tracked across visits (Global Privacy Control or Do Not Track).</summary>
    public static bool OptedOut(HttpRequest request) =>
        request.Headers["Sec-GPC"].ToString().Trim() == "1" || request.Headers["DNT"].ToString().Trim() == "1";

    public async Task<VisitOutcome> RecordAsync(HttpRequest request, VisitPost post, CancellationToken ct)
    {
        var origin = request.Headers.Origin.ToString();
        if (!VisitorRules.OriginAllowed(configuration, origin)) return VisitOutcome.Refused;
        var agent = request.Headers.UserAgent.ToString();
        if (VisitorRules.IsBot(agent) || !VisitorRules.ValidKey(post.Session)) return VisitOutcome.Ignored;
        var events = (post.Events ?? []).Take(VisitorRules.MaxEventsPerPost)
            .Where(e => e.Kind is not null && WebEventKinds.All.Contains(e.Kind)).ToList();
        if (events.Count == 0) return VisitOutcome.Ignored;

        var now = Now;
        var session = await db.Set<WebSession>().FirstOrDefaultAsync(s => s.Key == post.Session, ct);
        if (session is null)
        {
            var (device, os, browser) = VisitorRules.Describe(agent);
            var (country, region, city) = VisitorRules.Location(request, configuration);
            session = new WebSession
            {
                Key = post.Session!, StartedUtc = now, LastSeenUtc = now, Device = device, Os = os, Browser = browser,
                Country = country, Region = region, City = city, TimeZone = VisitorRules.TimeZone(post.TimeZone),
                // The network's name only: the IP address is read here and never stored.
                Network = networks?.Find(request.HttpContext.Connection.RemoteIpAddress),
            };
            db.Set<WebSession>().Add(session);
        }
        if (session.IsBot) return VisitOutcome.Ignored;

        // "Remember me" only, and never with Global Privacy Control or Do Not Track.
        if (session.VisitorId is null && !OptedOut(request) && VisitorRules.ValidKey(post.Visitor))
            await AttachVisitorAsync(session, post.Visitor!, now, ct);

        var groups = VisitorSettings.PageGroups(configuration);
        var booked = false;
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case WebEventKinds.Engaged:
                    session.EngagedSeconds = Math.Min(VisitorRules.MaxEngagedSeconds,
                        session.EngagedSeconds + Math.Clamp(e.Value ?? 0, 0, VisitorRules.HeartbeatCap));
                    continue;
                case WebEventKinds.PageView:
                {
                    var page = VisitorRules.Page(e.Url);
                    if (page.Path is null) continue;
                    var group = VisitorRules.GroupOf(page.Path, groups);
                    if (session.PageViews == 0)
                    {
                        session.LandingPath = page.Path;
                        session.ReferrerHost = VisitorRules.ReferrerHost(e.Referrer, origin);
                        session.UtmSource = page.UtmSource;
                        session.UtmMedium = page.UtmMedium;
                        session.UtmCampaign = page.UtmCampaign;
                        session.UtmTerm = page.UtmTerm;
                        session.UtmContent = page.UtmContent;
                        session.Gclid = page.Gclid;
                        session.Fbclid = page.Fbclid;
                        session.ClickAtUtc = page.Gclid is not null || page.Fbclid is not null ? now : null;
                        session.Channel = page.Channel(session.ReferrerHost);
                    }
                    session.PageViews++;
                    if (group == "pricing") session.PricingViews++;
                    if (group == "features") session.FeatureViews++;
                    Add(session, e.Kind, page.Path, VisitorRules.Title(e.Title), group, now);
                    break;
                }
                case WebEventKinds.ChatOpen:
                    session.ChatOpened = true;
                    Add(session, e.Kind, null, null, null, now);
                    break;
                case WebEventKinds.BookingClick:
                    // Only the sales booking link counts (the widget doesn't know it; it reports the link clicked).
                    if (!IsBookingLink(e.Url)) continue;
                    session.BookingClicked = true;
                    booked = true;
                    Add(session, e.Kind, null, null, null, now);
                    break;
                default:
                    Add(session, e.Kind!, null, null, null, now);
                    break;
            }
        }
        if (session.PageViews > VisitorRules.BotPageViews && now - session.StartedUtc < VisitorRules.BotWindow)
            session.IsBot = true;
        session.LastSeenUtc = now;
        await db.SaveChangesAsync(ct);
        if (booked)
            await ChatLeadLink.BookingClickedAsync(db, configuration, session, now, ct);
        return VisitOutcome.Recorded;
    }

    private bool IsBookingLink(string? url) =>
        url is { Length: > 0 and <= 2000 } && Support.WebsiteChat.BookingUrl(configuration) is { } booking &&
        url.StartsWith(booking, StringComparison.OrdinalIgnoreCase);

    private void Add(WebSession session, string kind, string? path, string? title, string? group, DateTime now) =>
        db.Set<WebEvent>().Add(new WebEvent { SessionId = session.Id, Kind = kind, Path = path, Title = title, Group = group, AtUtc = now });

    private async Task AttachVisitorAsync(WebSession session, string key, DateTime now, CancellationToken ct)
    {
        var visitor = await db.Set<WebVisitor>().FirstOrDefaultAsync(v => v.Key == key, ct);
        if (visitor is null)
        {
            // The browser only holds a key after choosing "remember me" (it may have been cleared here by retention).
            visitor = new WebVisitor { Key = key, FirstSeenUtc = now, LastSeenUtc = now, Visits = 1, ConsentUtc = now };
            db.Set<WebVisitor>().Add(visitor);
        }
        else
        {
            visitor.Visits++;
            visitor.LastSeenUtc = now;
            session.Returning = true;
            if (visitor.LeadId is { } lead) session.LeadId ??= lead;
        }
        session.VisitorId = visitor.Id;
    }

    /// <summary>
    /// "Remember me" on: keep (or make) the visitor and link this visit. Off: forget the visitor (its row goes, and its
    /// visits stay only as anonymous ones).
    /// </summary>
    public async Task<VisitOutcome> ConsentAsync(HttpRequest request, VisitConsentPost post, CancellationToken ct)
    {
        if (!VisitorRules.OriginAllowed(configuration, request.Headers.Origin.ToString())) return VisitOutcome.Refused;
        if (!VisitorRules.ValidKey(post.Visitor)) return VisitOutcome.Ignored;
        var now = Now;
        var visitor = await db.Set<WebVisitor>().FirstOrDefaultAsync(v => v.Key == post.Visitor, ct);
        if (!post.Remember || OptedOut(request))
        {
            if (visitor is null) return VisitOutcome.Recorded;
            await db.Set<WebSession>().Where(s => s.VisitorId == visitor.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.VisitorId, (Guid?)null), ct);
            db.Set<WebVisitor>().Remove(visitor);
            await db.SaveChangesAsync(ct);
            return VisitOutcome.Recorded;
        }
        if (visitor is null)
        {
            visitor = new WebVisitor { Key = post.Visitor!, FirstSeenUtc = now, LastSeenUtc = now, Visits = 1, ConsentUtc = now };
            db.Set<WebVisitor>().Add(visitor);
        }
        if (VisitorRules.ValidKey(post.Session) &&
            await db.Set<WebSession>().FirstOrDefaultAsync(s => s.Key == post.Session, ct) is { VisitorId: null } session)
            session.VisitorId = visitor.Id;
        await db.SaveChangesAsync(ct);
        return VisitOutcome.Recorded;
    }

    /// <summary>Links a website chat to the visit it started in (the key the widget sent). Null when there's no such visit.</summary>
    public async Task<WebSession?> LinkChatAsync(string? sessionKey, Guid chatId, CancellationToken ct)
    {
        if (!VisitorRules.ValidKey(sessionKey)) return null;
        var session = await db.Set<WebSession>().FirstOrDefaultAsync(s => s.Key == sessionKey, ct);
        if (session is null || session.IsBot) return null;
        session.ChatId = chatId;
        session.ChatOpened = true;
        session.LastSeenUtc = Now;
        return session;
    }
}

/// <summary>
/// /api/public/visits: anonymous, from Kavanii's website only (the chat's allowed websites, never the app). The script
/// sends with navigator.sendBeacon as text/plain, which can't carry custom headers or be pre-flighted, so the origin is
/// checked here and nothing from any other site is kept. Rate limited per IP. Always answers 204: a page learns nothing.
/// </summary>
public static class VisitorEndpoints
{
    public const string Path = "/api/public/visits";

    public static readonly PublicChatRateLimit Limit = new("visits", "RateLimiting:PublicVisitPermitsPerMinute", 240);

    public static void MapVisitorEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup(Path).WithTags("Website visits").AllowAnonymous().RequireCors("public-chat")
            .RequireRateLimiting(Limit);
        g.MapPost("/events", Events);
        g.MapPost("/consent", Consent);
    }

    private static async Task<T?> ReadAsync<T>(HttpRequest request, CancellationToken ct) where T : class
    {
        if (request.ContentLength is > VisitorRules.MaxBodyBytes) return null;
        var buffer = new byte[VisitorRules.MaxBodyBytes + 1];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await request.Body.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) break;
            read += n;
        }
        if (read == 0 || read > VisitorRules.MaxBodyBytes) return null;
        try { return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(buffer, 0, read), VisitRecorder.Json); }
        catch (JsonException) { return null; }
    }

    private static async Task<IResult> Events(HttpContext http, VisitRecorder recorder, CancellationToken ct)
    {
        var post = await ReadAsync<VisitPost>(http.Request, ct);
        if (post is not null && await recorder.RecordAsync(http.Request, post, ct) == VisitOutcome.Refused)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.NoContent();
    }

    private static async Task<IResult> Consent(HttpContext http, VisitRecorder recorder, CancellationToken ct)
    {
        var post = await ReadAsync<VisitConsentPost>(http.Request, ct);
        if (post is not null && await recorder.ConsentAsync(http.Request, post, ct) == VisitOutcome.Refused)
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        return Results.NoContent();
    }
}
