using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Settings;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Visitors;

public sealed record WebInsightsFilter(int Days, string? Channel, string? Region, string? Device, string? PracticeType);

public sealed record Kpi(string Key, string Label, double Value, double Previous, string Format);

public sealed record CountRow(string Key, string Label, int Count, int? Chats = null, int? Leads = null);

public sealed record WeekRow(DateOnly WeekStart, int Sessions, int Chats, int Leads);

public sealed record ChatRow(Guid ChatId, Guid TicketId, string Number, DateTime StartedUtc, string Outcome, string OutcomeLabel,
    string? PracticeType, string PracticeTypeLabel, string? Summary, string? MissedOpportunity, string? NextStep, Guid? LeadId,
    string? LeadBand, int? LeadScore, string? Region, string? Channel, bool AiSummary);

public sealed record SuggestionRow(string Action, string Reason, string? Link, string Impact);

public sealed record WebInsightsDto(DateTime FromUtc, DateTime ToUtc, int Days, bool Tracking, bool AiSummaries,
    IReadOnlyList<Kpi> Kpis, IReadOnlyList<CountRow> States, IReadOnlyList<CountRow> Cities, IReadOnlyList<CountRow> Funnel,
    IReadOnlyList<CountRow> Channels, IReadOnlyList<CountRow> Campaigns, IReadOnlyList<CountRow> Devices,
    IReadOnlyList<CountRow> Landing, IReadOnlyList<WeekRow> Weeks, IReadOnlyList<CountRow> Bands,
    IReadOnlyList<CountRow> PracticeTypes, IReadOnlyList<CountRow> Features, IReadOnlyList<CountRow> Competitors,
    IReadOnlyList<CountRow> Pains, IReadOnlyList<CountRow> Outcomes, IReadOnlyList<ChatRow> Missed,
    IReadOnlyList<SuggestionRow> Suggestions);

public sealed record ScoreWeightDto(string Key, string Label, string Group, int Default, int Value, string? Help);

public sealed record ScoringDto(IReadOnlyList<ScoreWeightDto> Weights, int HotAt, int WarmAt, int CooldownDays, bool Alerts,
    int Max, bool CanEdit, int Hot, int Warm, int Cold);

public sealed record ScoringSaveRequest(Dictionary<string, int>? Weights, int? HotAt, int? WarmAt, int? CooldownDays, bool? Alerts);

public sealed record ForgetRequest(string? Email);

public sealed record ChatContextDto(Guid ChatId, JourneyDto? Journey, ChatProfileDto? Profile);

public sealed record JourneyDto(DateTime StartedUtc, string? LandingPath, string? Channel, string? Source, string? Campaign,
    string? Region, string? City, string? Device, int PageViews, int EngagedSeconds, int PricingViews, bool Returning,
    bool BookingClicked, IReadOnlyList<JourneyPage> Pages);

public sealed record JourneyPage(DateTime AtUtc, string Path, string? Title, string? Group);

public sealed record ChatProfileDto(string? PracticeType, string PracticeTypeLabel, bool ComingSoon, string? PracticeName,
    int? Practitioners, int? Locations, string? Software, IReadOnlyList<string> Features, IReadOnlyList<string> Pains,
    string? Timeframe, bool SalesEnquiry, bool Customer, int QuestionsAsked, bool EmailConsent, bool SmsConsent,
    Guid? LeadId, string? LeadBand, int? LeadScore, string? Outcome, string? Summary, string? MissedOpportunity,
    string? NextStep, bool AiSummary, int ClinicalMessages);

/// <summary>
/// Marketing → Website and chat (the dashboard and its drill-downs), Marketing → Leads → Scoring, "forget this person",
/// and the journey card on a chat in Support.
/// </summary>
public static class WebInsightsEndpoints
{
    public static readonly string[] ViewPerms = [Perms.WebInsightsView, Perms.MarketingView];
    public static readonly string[] ScoringPerms = [Perms.ScoringEdit, Perms.MarketingOversight];

    public static void MapWebInsightsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/marketing").WithTags("Marketing: website and chat").RequireAuthorization(Policies.Staff);
        g.MapGet("/web-insights", Dashboard);
        g.MapGet("/web-insights/chats", Chats);
        g.MapPost("/web-insights/forget", Forget);
        g.MapGet("/scoring", GetScoring);
        g.MapPut("/scoring", SaveScoring);
        app.MapGet("/api/support/chats/{chatId:guid}/journey", Journey).WithTags("Support desk: website chat")
            .RequireAuthorization(Policies.SupportView);
    }

    private static IResult Forbidden() => Results.Problem(statusCode: 403, title: "You don't have access to this.");

    private static WebInsightsFilter Filter(int? days, string? channel, string? region, string? device, string? practiceType) =>
        new(days is 7 or 30 or 90 or 365 ? days.Value : 30, Blank(channel), Blank(region)?.ToUpperInvariant(), Blank(device),
            Blank(practiceType));

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) || s == "all" ? null : s.Trim();

    private sealed record SessionRow(Guid Id, DateTime StartedUtc, Guid? VisitorId, string? Channel, string? Source,
        string? Campaign, string? Country, string? Region, string? City, string? Device, string? Landing, int PageViews,
        int EngagedSeconds, int PricingViews, bool ChatOpened, Guid? ChatId, Guid? LeadId, bool Booking, string? PracticeType);

    private static IQueryable<WebSession> Sessions(BackOfficeDbContext db, WebInsightsFilter f, DateTime from, DateTime to)
    {
        var q = db.Set<WebSession>().AsNoTracking().Where(s => !s.IsBot && s.StartedUtc >= from && s.StartedUtc < to);
        if (f.Channel is { } c) q = q.Where(s => s.Channel == c);
        if (f.Region is { } r) q = q.Where(s => s.Region == r);
        if (f.Device is { } d) q = q.Where(s => s.Device == d);
        if (f.PracticeType is { } p) q = q.Where(s => s.PracticeType == p);
        return q;
    }

    private static async Task<List<SessionRow>> SessionRowsAsync(BackOfficeDbContext db, WebInsightsFilter f, DateTime from,
        DateTime to, CancellationToken ct) =>
        await Sessions(db, f, from, to).Select(s => new SessionRow(s.Id, s.StartedUtc, s.VisitorId, s.Channel,
            s.UtmSource ?? s.ReferrerHost, s.UtmCampaign, s.Country, s.Region, s.City, s.Device, s.LandingPath, s.PageViews,
            s.EngagedSeconds, s.PricingViews, s.ChatOpened, s.ChatId, s.LeadId, s.BookingClicked, s.PracticeType)).ToListAsync(ct);

    private sealed record ProfileRow(Guid ChatId, Guid TicketId, DateTime CreatedUtc, Guid? WebSessionId, string? PracticeType,
        string? CurrentSoftware, string? Features, string? Pains, string? Outcome, string? Summary, string? Missed,
        string? NextStep, Guid? LeadId, DateTime? LeadLinkedUtc, bool Customer, bool InterestRecorded, bool AiSummary);

    private static async Task<List<ProfileRow>> ProfilesAsync(BackOfficeDbContext db, WebInsightsFilter f, DateTime from,
        DateTime to, CancellationToken ct)
    {
        var q = db.Set<ChatProfile>().AsNoTracking().Where(p => p.CreatedUtc >= from && p.CreatedUtc < to && p.ClearedUtc == null);
        if (f.PracticeType is { } type) q = q.Where(p => p.PracticeType == type);
        if (f.Channel is not null || f.Region is not null || f.Device is not null)
        {
            var ids = Sessions(db, f with { PracticeType = null }, from.AddDays(-1), to).Select(s => s.Id);
            q = q.Where(p => p.WebSessionId != null && ids.Contains(p.WebSessionId.Value));
        }
        return await q.Select(p => new ProfileRow(p.ChatId, p.TicketId, p.CreatedUtc, p.WebSessionId, p.PracticeType,
            p.CurrentSoftware, p.Features, p.Pains, p.Outcome, p.Summary, p.MissedOpportunity, p.NextStep, p.LeadId,
            p.LeadLinkedUtc, p.Customer, p.InterestRecorded, p.AiSummary)).ToListAsync(ct);
    }

    private static async Task<IResult> Dashboard(int? days, string? channel, string? region, string? device,
        string? practiceType, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config, IAiFeatures features,
        TimeProvider clock, CancellationToken ct)
    {
        if (!Perms.Can(user, ViewPerms)) return Forbidden();
        var f = Filter(days, channel, region, device, practiceType);
        var now = clock.GetUtcNow().UtcDateTime;
        var from = now.AddDays(-f.Days);
        var prevFrom = from.AddDays(-f.Days);

        var sessions = await SessionRowsAsync(db, f, from, now, ct);
        var previous = await SessionRowsAsync(db, f, prevFrom, from, ct);
        var profiles = await ProfilesAsync(db, f, from, now, ct);
        var prevProfiles = await ProfilesAsync(db, f, prevFrom, from, ct);
        var webChats = await CountWebChatsAsync(db, from, now, ct);
        var prevWebChats = await CountWebChatsAsync(db, prevFrom, from, ct);
        var filtered = f.Channel is not null || f.Region is not null || f.Device is not null || f.PracticeType is not null;
        var chats = filtered ? profiles.Count : Math.Max(webChats, profiles.Count);
        var prevChats = filtered ? prevProfiles.Count : Math.Max(prevWebChats, prevProfiles.Count);
        int Leads(List<ProfileRow> list, DateTime a, DateTime b) =>
            list.Count(p => p.LeadLinkedUtc >= a && p.LeadLinkedUtc < b);

        var hot = await db.Set<Lead>().AsNoTracking().CountAsync(l => l.Band == LeadBands.Hot &&
            (l.Source == LeadSources.Chat || l.Source == LeadSources.Website) && LeadStatuses.Open.Contains(l.Status), ct);
        double Rate(int n, int d) => d == 0 ? 0 : Math.Round(100.0 * n / d, 1);
        var leadsNow = Leads(profiles, from, now);
        var leadsPrev = Leads(prevProfiles, prevFrom, from);
        List<Kpi> kpis =
        [
            new("sessions", "Visits", sessions.Count, previous.Count, "number"),
            new("visitors", "Returning visits", sessions.Count(s => s.VisitorId != null), previous.Count(s => s.VisitorId != null), "number"),
            new("engaged", "Average time on site", Avg(sessions.Select(s => s.EngagedSeconds)), Avg(previous.Select(s => s.EngagedSeconds)), "seconds"),
            new("pricing", "Visits that saw pricing", sessions.Count(s => s.PricingViews > 0), previous.Count(s => s.PricingViews > 0), "number"),
            new("chats", "Website chats", chats, prevChats, "number"),
            new("chat-rate", "Chat rate", Rate(sessions.Count(s => s.ChatId != null), sessions.Count),
                Rate(previous.Count(s => s.ChatId != null), previous.Count), "percent"),
            new("leads", "Leads from chat", leadsNow, leadsPrev, "number"),
            new("conversion", "Chats that became leads", Rate(leadsNow, chats), Rate(leadsPrev, prevChats), "percent"),
            new("booking", "Booking link clicks", sessions.Count(s => s.Booking), previous.Count(s => s.Booking), "number"),
            new("hot", "Hot website leads now", hot, hot, "number"),
        ];

        var aus = sessions.Where(s => s.Country == "AU").ToList();
        var states = VisitorRules.AustralianRegions.Select(r => new CountRow(r, r, aus.Count(s => s.Region == r),
            profiles.Count(p => SessionRegion(sessions, p.WebSessionId) == r),
            profiles.Count(p => p.LeadId != null && SessionRegion(sessions, p.WebSessionId) == r))).ToList();
        var overseas = sessions.Count(s => s.Country is not null && s.Country != "AU");
        if (overseas > 0) states.Add(new CountRow("overseas", "Outside Australia", overseas));
        var unknown = sessions.Count(s => s.Country is null);
        if (unknown > 0) states.Add(new CountRow("unknown", "Location not known", unknown));

        var cities = aus.Where(s => s.City is not null).GroupBy(s => (s.City!, s.Region))
            .Select(g => new CountRow($"{g.Key.Item1}|{g.Key.Region}", $"{g.Key.Item1}{(g.Key.Region is null ? "" : ", " + g.Key.Region)}", g.Count()))
            .OrderByDescending(c => c.Count).Take(10).ToList();

        List<CountRow> funnel =
        [
            new("visits", "Visited the website", sessions.Count),
            new("pricing", "Looked at pricing", sessions.Count(s => s.PricingViews > 0)),
            new("chat-open", "Opened the chat", sessions.Count(s => s.ChatOpened)),
            new("chat", "Started a chat", sessions.Count(s => s.ChatId != null)),
            new("lead", "Became a lead", sessions.Count(s => s.LeadId != null)),
            new("booking", "Clicked to book a call", sessions.Count(s => s.Booking)),
        ];

        var channels = sessions.GroupBy(s => s.Channel ?? AttributionChannels.Direct)
            .Select(g => new CountRow(g.Key, ChannelLabel(g.Key), g.Count(), g.Count(s => s.ChatId != null), g.Count(s => s.LeadId != null)))
            .OrderByDescending(c => c.Count).ToList();
        var campaigns = sessions.Where(s => s.Campaign is not null).GroupBy(s => s.Campaign!)
            .Select(g => new CountRow(g.Key, g.Key, g.Count(), g.Count(s => s.ChatId != null), g.Count(s => s.LeadId != null)))
            .OrderByDescending(c => c.Count).Take(10).ToList();
        var devices = sessions.GroupBy(s => s.Device ?? "unknown").Select(g => new CountRow(g.Key, Capital(g.Key), g.Count()))
            .OrderByDescending(c => c.Count).ToList();
        var landing = sessions.Where(s => s.Landing is not null).GroupBy(s => s.Landing!)
            .Select(g => new CountRow(g.Key, g.Key, g.Count(), g.Count(s => s.ChatId != null), g.Count(s => s.LeadId != null)))
            .OrderByDescending(c => c.Count).Take(10).ToList();

        var weeks = new List<WeekRow>();
        var firstWeek = WeekStart(VisitorJobs.SydneyDay(from));
        for (var w = firstWeek; w <= VisitorJobs.SydneyDay(now); w = w.AddDays(7))
        {
            var a = VisitorJobs.SydneyStartUtc(w);
            var b = VisitorJobs.SydneyStartUtc(w.AddDays(7));
            weeks.Add(new WeekRow(w, sessions.Count(s => s.StartedUtc >= a && s.StartedUtc < b),
                profiles.Count(p => p.CreatedUtc >= a && p.CreatedUtc < b), Leads(profiles, a, b)));
        }

        var leadIds = profiles.Where(p => p.LeadId != null).Select(p => p.LeadId!.Value).Distinct().ToList();
        var leadBands = await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Band, l.Score }).ToDictionaryAsync(l => l.Id, ct);
        var bands = LeadBands.All.Select(b => new CountRow(b, LeadBands.Label(b),
            leadBands.Values.Count(l => (l.Band ?? LeadBands.Cold) == b))).ToList();

        var comingSoon = ChatIntelligenceSettings.ComingSoon(config);
        var types = global::Kavanii.BackOffice.Api.Visitors.PracticeTypes.All
            .Select(t => new CountRow(t.Key, t.Label + (comingSoon.Contains(t.Key) ? " (coming soon)" : ""),
                profiles.Count(p => p.PracticeType == t.Key), null, profiles.Count(p => p.PracticeType == t.Key && p.LeadId != null)))
            .Where(r => r.Count > 0).OrderByDescending(r => r.Count).ToList();
        var notKnown = profiles.Count(p => p.PracticeType is null && !p.Customer);
        if (notKnown > 0) types.Add(new CountRow("unknown", "Not said", notKnown));

        var sales = profiles.Where(p => !p.Customer).ToList();
        var featureRows = sales.SelectMany(p => ChatProfile.Split(p.Features)).GroupBy(k => k)
            .Select(g => new CountRow(g.Key, ChatSignals.FeatureLabel(g.Key), g.Count())).OrderByDescending(r => r.Count).Take(12).ToList();
        var competitors = sales.Where(p => p.CurrentSoftware is not null).GroupBy(p => p.CurrentSoftware!)
            .Select(g => new CountRow(g.Key, g.Key, g.Count(), null, g.Count(p => p.LeadId != null)))
            .OrderByDescending(r => r.Count).Take(10).ToList();
        var pains = sales.SelectMany(p => ChatProfile.Split(p.Pains)).GroupBy(k => k)
            .Select(g => new CountRow(g.Key, ChatSignals.PainLabel(g.Key), g.Count())).OrderByDescending(r => r.Count).ToList();
        var outcomes = ChatOutcomes.All.Select(o => new CountRow(o, ChatOutcomes.Label(o), profiles.Count(p => (p.Outcome ?? "") == o)))
            .Where(r => r.Count > 0).ToList();
        var pending = profiles.Count(p => p.Outcome is null);
        if (pending > 0) outcomes.Add(new CountRow("pending", "Not summarised yet", pending));

        var missed = await RowsAsync(db, profiles.Where(p => p.Missed != null).OrderByDescending(p => p.CreatedUtc).Take(20).ToList(),
            sessions, ct);
        var suggestions = (await ChatIntelligenceCandidates.CandidatesAsync(db, now, ct))
            .Select(c => new SuggestionRow(c.Action, c.Reason, c.Link, c.Impact)).ToList();

        return Results.Ok(new WebInsightsDto(from, now, f.Days, VisitorSettings.TrackingOn(config),
            features.IsAvailable(ChatIntelligencePurposes.Insights, true) && ChatIntelligenceSettings.Insights(config),
            kpis, states, cities, funnel, channels, campaigns, devices, landing, weeks, bands, types, featureRows, competitors,
            pains, outcomes, missed, suggestions));
    }

    private static Task<int> CountWebChatsAsync(BackOfficeDbContext db, DateTime from, DateTime to, CancellationToken ct) =>
        db.Set<SupportChatSession>().AsNoTracking()
            .CountAsync(s => s.Channel == ChatChannels.Web && s.CreatedUtc >= from && s.CreatedUtc < to, ct);

    private static string? SessionRegion(List<SessionRow> sessions, Guid? id) =>
        id is null ? null : sessions.FirstOrDefault(s => s.Id == id)?.Region;

    private static double Avg(IEnumerable<int> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? 0 : Math.Round(list.Average(), 0);
    }

    private static DateOnly WeekStart(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static string ChannelLabel(string channel) => channel switch
    {
        AttributionChannels.Organic => "Search (organic)",
        AttributionChannels.Paid => "Paid ads",
        AttributionChannels.Email => "Email",
        AttributionChannels.Social => "Social",
        AttributionChannels.Referral => "Other websites",
        AttributionChannels.Direct => "Direct",
        _ => Capital(channel),
    };

    private static async Task<List<ChatRow>> RowsAsync(BackOfficeDbContext db, List<ProfileRow> profiles,
        List<SessionRow>? sessions, CancellationToken ct)
    {
        var ticketIds = profiles.Select(p => p.TicketId).ToList();
        var tickets = await db.SupportTickets.AsNoTracking().Where(t => ticketIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Number, t.Reference }).ToDictionaryAsync(t => t.Id, ct);
        var leadIds = profiles.Where(p => p.LeadId != null).Select(p => p.LeadId!.Value).ToList();
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => leadIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Band, l.Score }).ToDictionaryAsync(l => l.Id, ct);
        var sessionIds = profiles.Where(p => p.WebSessionId != null).Select(p => p.WebSessionId!.Value).ToList();
        var web = sessions?.Where(s => sessionIds.Contains(s.Id)).ToDictionary(s => s.Id, s => (s.Region, s.Channel)) ??
                  await db.Set<WebSession>().AsNoTracking().Where(s => sessionIds.Contains(s.Id))
                      .ToDictionaryAsync(s => s.Id, s => (s.Region, s.Channel), ct);
        return profiles.Select(p =>
        {
            var t = tickets.GetValueOrDefault(p.TicketId);
            var l = p.LeadId is { } id ? leads.GetValueOrDefault(id) : null;
            var w = p.WebSessionId is { } sid && web.TryGetValue(sid, out var v) ? v : (null, null);
            return new ChatRow(p.ChatId, p.TicketId, t is null ? "" : t.Reference ?? TicketNumbers.Format(t.Number), p.CreatedUtc,
                p.Outcome ?? "pending", p.Outcome is null ? "Not summarised yet" : ChatOutcomes.Label(p.Outcome), p.PracticeType,
                global::Kavanii.BackOffice.Api.Visitors.PracticeTypes.Label(p.PracticeType), p.Summary, p.Missed, p.NextStep,
                p.LeadId, l?.Band, l?.Score, w.Region, w.Channel, p.AiSummary);
        }).ToList();
    }

    /// <summary>The chats behind a number on the dashboard.</summary>
    private static async Task<IResult> Chats(int? days, string? channel, string? region, string? device, string? practiceType,
        string? outcome, string? feature, string? competitor, string? pain, bool? missed, ClaimsPrincipal user,
        BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Perms.Can(user, ViewPerms)) return Forbidden();
        var f = Filter(days, channel, region, device, practiceType == "unknown" ? null : practiceType);
        var now = clock.GetUtcNow().UtcDateTime;
        var list = await ProfilesAsync(db, f, now.AddDays(-f.Days), now, ct);
        if (practiceType == "unknown") list = list.Where(p => p.PracticeType is null && !p.Customer).ToList();
        if (Blank(outcome) is { } o) list = list.Where(p => o == "pending" ? p.Outcome is null : p.Outcome == o).ToList();
        if (Blank(feature) is { } fe) list = list.Where(p => ChatProfile.Split(p.Features).Contains(fe)).ToList();
        if (Blank(pain) is { } pa) list = list.Where(p => ChatProfile.Split(p.Pains).Contains(pa)).ToList();
        if (Blank(competitor) is { } co) list = list.Where(p => p.CurrentSoftware == co).ToList();
        if (missed == true) list = list.Where(p => p.Missed != null).ToList();
        var rows = await RowsAsync(db, list.OrderByDescending(p => p.CreatedUtc).Take(100).ToList(), null, ct);
        return Results.Ok(new { total = list.Count, chats = rows });
    }

    /// <summary>"Forget this person" (APP 12-13 requests): website chats and visits for an email address.</summary>
    private static async Task<IResult> Forget(ForgetRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!Perms.Can(user, Perms.MarketingOversight)) return Forbidden();
        var email = request?.Email?.Trim().ToLowerInvariant();
        if (email is null || !SupportText.LooksLikeEmail(email)) return Results.Problem(statusCode: 400, title: "Enter the person's email address.");
        var result = await ChatRetention.ForgetAsync(db, email, clock.GetUtcNow().UtcDateTime, ct);
        await audit.WriteStaffAsync(user, "marketing.web-insights.forget", "website chats and visits", AuditStatus.Success,
            $"{result.Chats} chats cleared, {result.Visits} visits and {result.Visitors} remembered visitors deleted; {result.LeadIds.Count} leads left for staff");
        return Results.Ok(result);
    }

    // ---------- Scoring ----------

    private static async Task<ScoringDto> ScoringAsync(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        CancellationToken ct)
    {
        var w = ScoreWeights.From(config);
        var open = await db.Set<Lead>().AsNoTracking().Where(l => LeadStatuses.Open.Contains(l.Status))
            .GroupBy(l => l.Band).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(string band) => open.Where(o => (o.Key ?? LeadBands.Cold) == band).Sum(o => o.Count);
        return new ScoringDto(ScoreWeights.Catalogue.Select(d => new ScoreWeightDto(d.Key, d.Label, d.Group, d.Default, w[d.Key], d.Help)).ToList(),
            LeadBands.HotAt(config), LeadBands.WarmAt(config), LeadBands.CooldownDays(config), LeadBands.AlertsOn(config),
            ScoreWeights.Max, Perms.Can(user, ScoringPerms), Count(LeadBands.Hot), Count(LeadBands.Warm), Count(LeadBands.Cold));
    }

    private static async Task<IResult> GetScoring(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        CancellationToken ct) =>
        Perms.Can(user, Perms.MarketingView, Perms.WebInsightsView) ? Results.Ok(await ScoringAsync(user, db, config, ct)) : Forbidden();

    /// <summary>Saves weights and bands, then re-scores every open lead so the change shows straight away.</summary>
    private static async Task<IResult> SaveScoring(ScoringSaveRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        StoredSettingsStore store, IDataProtectionProvider protection, IServiceProvider sp, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (!Perms.Can(user, ScoringPerms)) return Forbidden();
        if (request is null) return Results.Problem(statusCode: 400, title: "There's nothing to save.");
        var values = new Dictionary<string, string?>();
        foreach (var (key, points) in request.Weights ?? [])
        {
            var def = ScoreWeights.Catalogue.FirstOrDefault(d => d.Key == key);
            if (def is null) return Results.Problem(statusCode: 400, title: $"\"{key}\" isn't a scoring weight.");
            if (points is < 0 or > ScoreWeights.Max)
                return Results.Problem(statusCode: 400, title: $"{def.Label}: points are 0 to {ScoreWeights.Max}.");
            values[ScoreWeights.Prefix + key] = points == def.Default ? null : points.ToString();
        }
        if (request.HotAt is { } hotAt)
        {
            if (hotAt is < 2 or > 100) return Results.Problem(statusCode: 400, title: "Hot starts at a score from 2 to 100.");
            values[LeadBands.HotAtKey] = hotAt == LeadBands.DefaultHotAt ? null : hotAt.ToString();
        }
        if (request.WarmAt is { } warmAt)
        {
            var hot = request.HotAt ?? LeadBands.HotAt(sp.GetRequiredService<IConfiguration>());
            if (warmAt < 1 || warmAt >= hot) return Results.Problem(statusCode: 400, title: "Warm has to start below hot.");
            values[LeadBands.WarmAtKey] = warmAt == LeadBands.DefaultWarmAt ? null : warmAt.ToString();
        }
        if (request.CooldownDays is { } days)
        {
            if (days is < 1 or > 90) return Results.Problem(statusCode: 400, title: "Alert again after 1 to 90 days.");
            values[LeadBands.AlertCooldownKey] = days == LeadBands.DefaultCooldownDays ? null : days.ToString();
        }
        if (request.Alerts is { } alerts) values[LeadBands.AlertsKey] = alerts ? null : "false";

        var now = clock.GetUtcNow().UtcDateTime;
        await StoredSettingsWriter.SaveAsync(db, store, protection, sp, values, MarketingEndpoints.StaffName(user), now, ct);
        var config = sp.GetRequiredService<IConfiguration>();
        var changed = await MarketingJobs.RescoreAsync(db, now, ct, LeadQualification.Threshold(db));
        await audit.WriteStaffAsync(user, "marketing.scoring", "lead scoring", AuditStatus.Success,
            $"{values.Count} settings; hot {LeadBands.HotAt(config)}, warm {LeadBands.WarmAt(config)}; {changed} leads re-scored");
        return Results.Ok(await ScoringAsync(user, db, config, ct));
    }

    // ---------- The chat's journey (Support) ----------

    private static async Task<IResult> Journey(Guid chatId, BackOfficeDbContext db, IConfiguration config, CancellationToken ct)
    {
        var profile = await db.Set<ChatProfile>().AsNoTracking().FirstOrDefaultAsync(p => p.ChatId == chatId, ct);
        var web = await db.Set<WebSession>().AsNoTracking().FirstOrDefaultAsync(s => s.ChatId == chatId, ct);
        JourneyDto? journey = null;
        if (web is not null)
        {
            var pages = await db.Set<WebEvent>().AsNoTracking()
                .Where(e => e.SessionId == web.Id && e.Kind == WebEventKinds.PageView && e.Path != null)
                .OrderBy(e => e.AtUtc).Take(30).Select(e => new JourneyPage(e.AtUtc, e.Path!, e.Title, e.Group)).ToListAsync(ct);
            journey = new JourneyDto(web.StartedUtc, web.LandingPath, web.Channel is null ? null : ChannelLabel(web.Channel),
                web.UtmSource ?? web.ReferrerHost, web.UtmCampaign, web.Region, web.City, web.Device, web.PageViews,
                web.EngagedSeconds, web.PricingViews, web.Returning, web.BookingClicked, pages);
        }
        ChatProfileDto? dto = null;
        if (profile is not null)
        {
            var lead = profile.LeadId is { } id
                ? await db.Set<Lead>().AsNoTracking().Where(l => l.Id == id).Select(l => new { l.Band, l.Score }).FirstOrDefaultAsync(ct)
                : null;
            dto = new ChatProfileDto(profile.PracticeType, global::Kavanii.BackOffice.Api.Visitors.PracticeTypes.Label(profile.PracticeType),
                profile.PracticeType is { } t && ChatIntelligenceSettings.ComingSoon(config).Contains(t), profile.PracticeName,
                profile.PractitionerCount, profile.LocationCount, profile.CurrentSoftware,
                profile.FeatureList.Select(ChatSignals.FeatureLabel).ToList(), profile.PainList.Select(ChatSignals.PainLabel).ToList(),
                profile.Timeframe, profile.SalesEnquiry, profile.Customer, profile.QuestionsAsked, profile.EmailConsent,
                profile.SmsConsent, profile.LeadId, lead?.Band, lead?.Score, profile.Outcome, profile.Summary,
                profile.MissedOpportunity, profile.NextStep, profile.AiSummary, profile.ClinicalMessages);
        }
        return Results.Ok(new ChatContextDto(chatId, journey, dto));
    }
}

/// <summary>Saves app settings (encrypted) and reloads them, so a change applies straight away. A null value removes the setting.</summary>
public static class StoredSettingsWriter
{
    public static async Task SaveAsync(BackOfficeDbContext db, StoredSettingsStore store, IDataProtectionProvider protection,
        IServiceProvider sp, IReadOnlyDictionary<string, string?> values, string by, DateTime now, CancellationToken ct)
    {
        if (values.Count == 0) return;
        var protector = protection.CreateProtector(StoredSettingsStore.ProtectorPurpose);
        var keys = values.Keys.ToList();
        var existing = await db.Set<StoredSetting>().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in values)
        {
            existing.TryGetValue(key, out var row);
            if (value is null)
            {
                if (row is not null) db.Set<StoredSetting>().Remove(row);
                continue;
            }
            if (row is null) db.Set<StoredSetting>().Add(row = new StoredSetting { Key = key });
            row.Protected = protector.Protect(value);
            row.UpdatedBy = by;
            row.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(sp, ct);
    }
}
