using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Trials;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- DTOs ----------

public sealed record MarketPlaceDto(Guid Id, string PlaceId, string Name, string? Address, string? Suburb, string? State,
    string? Postcode, string? Phone, string? Website, double? Rating, int? ReviewCount, string? SpecialtyGuess,
    bool AlreadyCustomer, Guid? CustomerAccountId, string? CustomerName, string? MatchedBy, Guid? LeadId,
    DateTime FirstSeenUtc, DateTime? LastRefreshedUtc, bool DetailsExpired);

public sealed record PlaceSearchRequest(string? Specialty, string? Area, double? Latitude, double? Longitude,
    double? RadiusKm, string? PageToken);

public sealed record LeadSummaryDto(Guid Id, string PracticeName, string? ContactName, string? Specialty, string? Suburb,
    string? State, string Status, string Source, int Score, Guid? OwnerId, string? OwnerName, bool EmailConsent,
    bool CallConsent, bool DoNotCall, Guid? LinkedAccountId, DateTime UpdatedUtc, string Stage, string? Band = null);

public sealed record LeadDetailDto(Guid Id, string Source, string? PlaceId, string PracticeName, string? ContactName,
    string? ContactEmail, string? ContactPhone, string? Website, string? Specialty, string? Suburb, string? State,
    string? Postcode, double? Rating, int? ReviewCount, string? SizeEstimate, string Status, Guid? OwnerId,
    string? OwnerName, int Score, IReadOnlyList<ScoreReason> Reasons, string? ScoreExplanation,
    ConsentDto Email, ConsentDto Sms, ConsentDto Call, bool DoNotCall, string? Notes, DateTime? WonUtc,
    Guid? LinkedAccountId, string? LinkedAccountName, DateTime? LastContactedUtc, CallCheckDto CallCheck,
    DateTime CreatedUtc, DateTime UpdatedUtc, string Stage, string? CurrentSoftware, string? Result = null,
    PipelineDto? Pipeline = null, string? Band = null, string? PracticeType = null, int? PractitionerCount = null,
    int? LocationCount = null);

public sealed record ConsentDto(bool Given, DateTime? GivenUtc, string? Source);

public sealed record CallCheckDto(bool Allowed, string Reason, string? Link);

public sealed record LeadRequest(string? Source, string? PracticeName, string? ContactName, string? ContactEmail,
    string? ContactPhone, string? Website, string? Specialty, string? Suburb, string? State, string? Postcode,
    string? SizeEstimate, string? Notes, string? CurrentSoftware = null);

public sealed record LeadStatusRequest(string? Status, string? LostReason = null, string? LostNote = null);

public sealed record LeadOwnerRequest(Guid? OwnerId);

public sealed record LeadConsentRequest(string? Channel, bool Given, string? Source, DateTime? GivenUtc);

public sealed record DoNotCallRequest(bool DoNotCall);

public sealed record OwnerDto(Guid Id, string Name, string Role);

public static class MarketingAuditActions
{
    public const string Search = "marketing.research.search";
    public const string LeadCreate = "marketing.lead.create";
    public const string LeadUpdate = "marketing.lead.update";
    public const string LeadStatus = "marketing.lead.status";
    public const string LeadOwner = "marketing.lead.owner";
    public const string LeadConsent = "marketing.lead.consent";
    public const string LeadDoNotCall = "marketing.lead.do-not-call";
    public const string LeadConvert = "marketing.lead.convert";
    public const string LeadLink = "marketing.lead.link";
    public const string LeadExplain = "marketing.lead.explain";
    public const string Daily = "marketing.daily";
    public const string Competitor = "marketing.competitor";
    public const string CompetitorBrief = "marketing.competitor.brief";
    public const string Keyword = "marketing.keyword";
    public const string Visibility = "marketing.visibility";
    public const string Content = "marketing.content";
    public const string Campaign = "marketing.campaign";
    public const string Suppression = "marketing.suppression";
    public const string Unsubscribe = "marketing.unsubscribe";
}

/// <summary>
/// Phase 4 market intelligence and digital marketing, under /api/marketing. Marketing, Sales, Admin and Platform Owner
/// can look and work leads; only Marketing, Admin and Platform Owner change competitors, content, campaigns, keywords
/// and AI visibility. Every write is audited (never message or content text). Google integrations answer 503 with the
/// settings they need until they're configured; the manual parts work regardless.
/// </summary>
public static partial class MarketingEndpoints
{
    // Permissions (see Perms), checked by RoleFilter: viewing and working leads, and managing marketing.
    private static readonly string[] ViewRoles = [Perms.MarketingView];

    private static readonly string[] ManageRoles = [Perms.MarketingEdit];

    public const int MaxText = 4000;
    public const int MaxPaste = 30000;

    public static void MapMarketingEndpoints(this IEndpointRouteBuilder app)
    {
        // A working unsubscribe link for every commercial message (Spam Act 2003). Anonymous: the token is signed.
        app.MapGet("/api/marketing/unsubscribe", Unsubscribe).AllowAnonymous().WithTags("Marketing");

        var view = app.MapGroup("/api/marketing").WithTags("Marketing").RequireAuthorization(Policies.Staff)
            .AddEndpointFilter(RoleFilter(ViewRoles));
        var manage = app.MapGroup("/api/marketing").WithTags("Marketing").RequireAuthorization(Policies.Staff)
            .AddEndpointFilter(ManageFilter);

        view.MapGet("/connections", Connections);

        // Market research and leads (Sales can work these).
        view.MapPost("/research/search", SearchPlaces);
        view.MapGet("/research/places", StoredPlaces);
        view.MapPost("/research/places/{id:guid}/lead", PlaceToLead);
        view.MapGet("/leads", Leads);
        view.MapGet("/leads/shortlist", Shortlist);
        view.MapGet("/owners", Owners);
        view.MapGet("/leads/{id:guid}", LeadDetail);
        view.MapPost("/leads", CreateLead);
        view.MapPut("/leads/{id:guid}", UpdateLead);
        view.MapPost("/leads/{id:guid}/status", SetLeadStatus);
        view.MapPost("/leads/{id:guid}/owner", SetLeadOwner);
        view.MapPost("/leads/{id:guid}/consent", SetLeadConsent);
        view.MapPost("/leads/{id:guid}/do-not-call", SetDoNotCall);
        view.MapPost("/leads/{id:guid}/convert", ConvertLead);
        view.MapPost("/leads/{id:guid}/explain", ExplainLead);
        view.MapGet("/leads/{id:guid}/call", CallCheck);
        view.MapPost("/leads/link-accounts", LinkAccounts);
        view.MapGet("/suppressions", Suppressions);
        view.MapPost("/suppressions", AddSuppression);

        manage.MapPost("/jobs/daily", RunDaily);

        MapInsightEndpoints(view, manage);
        MapContentEndpoints(view, manage);
        MapStudioEndpoints(view, manage);
        MapGrowthSettingsEndpoints(view);
        MapBrandEndpoints(view, manage);
        MapTargetEndpoints(view, manage);
        MapPipelineEndpoints(view);
        MapZohoLeadImport(manage);
        MapDashboardEndpoints(view);
        MapAutomationEndpoints(view, manage);
        MapFormEndpoints(app, view, manage);
        MapCommandEndpoints(view, manage);
        MapSearchOpportunityEndpoints(view, manage);
        MapContentRefreshEndpoints(view, manage);
        MapUsageEndpoints(view, manage);
        MapMediaEndpoints(view, manage);
        MapSeoEndpoints(view, manage);
        MapSeoDataEndpoints(view, manage);
        MapProspectEndpoints(view, manage);
        MapQualificationEndpoints(view);
        MapEngageEndpoints(view, manage);
        MapReviewsEndpoints(view, manage);
        MapReviewHistoryEndpoints(view, manage);
        MapMailchimpEndpoints(app, view, manage);
        MapBacklinkOutreachEndpoints(view, manage);
        MapResultsEndpoints(view, manage);
        MapEngagePublicEndpoints(app);
        MapAttributionEndpoints(app, view);
        MapSocialEndpoints(app, view, manage);
        MapBusinessProfileEndpoints(view, manage);
        MapAiVisibilitySignalEndpoints(view, manage);
        MapAdsManagerEndpoints(view, manage);
        MapAbTestEndpoints(app, view, manage);
        MapStrategyEndpoints(view);
        MapScorecardEndpoints(view, manage);
        MapSatisfactionEndpoints(app, view);
        MapPartnerEndpoints(view, manage);
        MapMigrationEndpoints(view, manage);
        MapConversionEndpoints(view, manage);
        MapBlogEndpoints(view, manage);
        MapManualPostEndpoints(view, manage);
        MapContentCalendarEndpoints(view, manage);
    }

    private static Func<EndpointFilterInvocationContext, EndpointFilterDelegate, ValueTask<object?>> RoleFilter(string[] roles) =>
        async (ctx, next) => Perms.Can(ctx.HttpContext.User, roles)
            ? await next(ctx)
            : Results.Problem(title: "Your role doesn't allow this.", statusCode: StatusCodes.Status403Forbidden);

    /// <summary>
    /// Manage routes: Marketing edit allows all of them; SEO and Content roles may change only their own area.
    /// </summary>
    private static async ValueTask<object?> ManageFilter(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var path = ctx.HttpContext.Request.Path.Value ?? "";
        var area = path.StartsWith("/api/marketing/", StringComparison.OrdinalIgnoreCase) ? path["/api/marketing/".Length..] : path;
        return Perms.Can(ctx.HttpContext.User, ManagePermsFor(area))
            ? await next(ctx)
            : Results.Problem(title: "Your role doesn't allow this.", statusCode: StatusCodes.Status403Forbidden);
    }

    /// <summary>Who may change a marketing area (the path after /api/marketing/).</summary>
    internal static string[] ManagePermsFor(string area)
    {
        var first = area.Split('/', 2)[0].ToLowerInvariant();
        return first switch
        {
            "seo" or "competitors" or "visibility" => [Perms.MarketingEdit, Perms.MarketingSeoEdit],
            "content" or "content-refresh" or "studio" or "media" or "programs" or "social" or "blog" => [Perms.MarketingEdit, Perms.MarketingContentEdit],
            _ => ManageRoles,
        };
    }

    /// <summary>May change this command-centre area (seo, content, or anything for Marketing edit).</summary>
    internal static bool CanManageArea(ClaimsPrincipal user, string area) => area switch
    {
        "seo" => Perms.Can(user, Perms.MarketingEdit, Perms.MarketingSeoEdit),
        "content" => Perms.Can(user, Perms.MarketingEdit, Perms.MarketingContentEdit),
        _ => CanManage(user),
    };

    // ---------- Helpers ----------

    internal static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    internal static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    internal static IResult NotFound(string what) => Problem(StatusCodes.Status404NotFound, $"That {what} wasn't found.");

    internal static IResult NotConnected(ConnectionStatus status) => Results.Problem(title: status.Message,
        statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["code"] = "not_connected", ["missingSettings"] = status.MissingSettings });

    internal static IResult AiUnavailable(AiResult result) => Results.Problem(
        title: result.Error ?? "The AI service didn't answer. Try again later.",
        statusCode: StatusCodes.Status503ServiceUnavailable,
        extensions: new Dictionary<string, object?> { ["code"] = "ai_unavailable" });

    /// <summary>Runs a Google call, turning "not connected" into 503 and Google errors into 502 (safe messages only).</summary>
    internal static async Task<IResult> Google(Func<Task<IResult>> call)
    {
        try { return await call(); }
        catch (NotConnectedException e) { return NotConnected(e.Status); }
        catch (GoogleApiException e) { return Problem(StatusCodes.Status502BadGateway, e.Message); }
        catch (HttpRequestException) { return Problem(StatusCodes.Status502BadGateway, "Couldn't reach Google. Try again later."); }
        catch (TaskCanceledException) { return Problem(StatusCodes.Status504GatewayTimeout, "Google took too long to answer."); }
    }

    internal static Guid StaffId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty;

    internal static string StaffName(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Name)?.Value ?? "Staff";

    internal static bool CanManage(ClaimsPrincipal user) => Perms.Can(user, ManageRoles);

    /// <summary>May approve marketing content they wrote themselves.</summary>
    internal static bool IsPlatformOwner(ClaimsPrincipal user) => Perms.Can(user, Perms.SelfApprove);

    internal static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= max ? t : t[..max];
    }

    internal static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    // ---------- Connections ----------

    private static IResult Connections(MarketingSettings s, IAiClient ai, ClaimsPrincipal user) => Results.Ok(new
    {
        places = s.Places,
        searchConsole = s.SearchConsole,
        analytics = s.Analytics,
        ads = s.Ads,
        sender = s.Sender,
        ai = ai.IsConfigured
            ? ConnectionStatus.Ok("AI")
            : new ConnectionStatus("AI", false, [], "AI isn't connected on this server. AI drafts and briefs are off; everything else works."),
        canManage = CanManage(user),
    });

    // ---------- Market research ----------

    private static async Task<IResult> SearchPlaces(PlaceSearchRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, MarketingSettings s, PlacesClient places, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        var specialty = Clean(request?.Specialty, 100);
        var area = Clean(request?.Area, 200);
        if (specialty is null) return Bad("Choose a specialty, for example physiotherapy.");
        if (area is null && (request?.Latitude is null || request.Longitude is null))
            return Bad("Enter a suburb or postcode, or a location and radius.");
        if (request?.RadiusKm is { } r && r is <= 0 or > 50) return Bad("The radius is 1 to 50 km.");

        return await Google(async () =>
        {
            var query = area is null ? $"{specialty} practice" : $"{specialty} practice in {area}, Australia";
            var result = await places.SearchAsync(s, query, request!.Latitude, request.Longitude, request.RadiusKm,
                request.PageToken, ct);
            var now = Now(clock);
            var ids = result.Places.Select(p => p.PlaceId).ToList();
            var existing = await db.Set<MarketPlace>().Where(p => ids.Contains(p.PlaceId)).ToDictionaryAsync(p => p.PlaceId, ct);
            var index = await MarketingRules.CustomerIndexAsync(db, ct);
            var rows = new List<MarketPlace>();
            foreach (var found in result.Places)
            {
                if (!existing.TryGetValue(found.PlaceId, out var row))
                {
                    row = new MarketPlace { PlaceId = found.PlaceId, FirstSeenUtc = now };
                    db.Set<MarketPlace>().Add(row);
                    existing[found.PlaceId] = row;
                }
                MarketingJobs.Apply(row, found, now);
                if (index.Match(found.Name, found.Phone, found.Website) is { } m)
                {
                    row.MatchedAccountId = m.AccountId;
                    row.MatchedBy = m.By;
                }
                rows.Add(row);
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, MarketingAuditActions.Search, Clean($"{specialty} | {area}", 300),
                AuditStatus.Success, $"{rows.Count} places");
            return Results.Ok(new { items = await PlaceDtosAsync(db, rows, now, ct), nextPageToken = result.NextPageToken });
        });
    }

    /// <summary>
    /// Stored places. Rows whose cached Google content is older than 30 days are re-fetched first (up to 20 per view)
    /// when Places is connected; otherwise they show only as "details expired" (Google's caching terms).
    /// </summary>
    private static async Task<IResult> StoredPlaces(string? state, string? suburb, string? specialty, bool? hideCustomers,
        BackOfficeDbContext db, MarketingSettings s, PlacesClient places, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var query = db.Set<MarketPlace>().AsQueryable();
        if (Clean(state, 10) is { } st) query = query.Where(p => p.State == st.ToUpperInvariant());
        if (Clean(suburb, 100)?.ToLowerInvariant() is { } sub) query = query.Where(p => p.Suburb != null && p.Suburb.ToLower() == sub);
        if (Clean(specialty, 60)?.ToLowerInvariant() is { } sp) query = query.Where(p => p.SpecialtyGuess == sp);
        if (hideCustomers == true) query = query.Where(p => p.MatchedAccountId == null);
        var rows = await query.OrderBy(p => p.State).ThenBy(p => p.Suburb).ThenBy(p => p.Name).Take(500).ToListAsync(ct);

        var cutoff = now.AddDays(-MarketingRules.PlaceCacheDays);
        var stale = rows.Where(p => p.LastRefreshedUtc is { } t && t < cutoff).Take(20).ToList();
        if (stale.Count > 0 && s.PlacesApiKey is not null)
        {
            foreach (var p in stale)
            {
                try
                {
                    if (await places.DetailsAsync(s, p.PlaceId, ct) is { } fresh) MarketingJobs.Apply(p, fresh, now);
                }
                catch (HttpRequestException) { }
            }
            await db.SaveChangesAsync(ct);
        }
        return Results.Ok(new { items = await PlaceDtosAsync(db, rows, now, ct), placesConnected = s.PlacesApiKey is not null });
    }

    private static async Task<List<MarketPlaceDto>> PlaceDtosAsync(BackOfficeDbContext db, List<MarketPlace> rows,
        DateTime now, CancellationToken ct)
    {
        var accountIds = rows.Select(r => r.MatchedAccountId).OfType<Guid>().Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        var placeIds = rows.Select(r => r.PlaceId).ToList();
        var leads = await db.Set<Lead>().AsNoTracking().Where(l => l.PlaceId != null && placeIds.Contains(l.PlaceId))
            .Select(l => new { l.Id, l.PlaceId }).ToListAsync(ct);
        var leadByPlace = leads.GroupBy(l => l.PlaceId!).ToDictionary(g => g.Key, g => g.First().Id);
        var cutoff = now.AddDays(-MarketingRules.PlaceCacheDays);
        return rows.Select(p =>
        {
            var expired = p.LastRefreshedUtc is null || p.LastRefreshedUtc < cutoff;
            return new MarketPlaceDto(p.Id, p.PlaceId, expired ? "" : p.Name, expired ? null : p.Address,
                expired ? null : p.Suburb, expired ? null : p.State, expired ? null : p.Postcode,
                expired ? null : p.Phone, expired ? null : p.Website, expired ? null : p.Rating,
                expired ? null : p.ReviewCount, p.SpecialtyGuess, p.MatchedAccountId is not null, p.MatchedAccountId,
                p.MatchedAccountId is { } a ? names.GetValueOrDefault(a) : null, p.MatchedBy,
                leadByPlace.TryGetValue(p.PlaceId, out var lid) ? lid : p.LeadId, p.FirstSeenUtc, p.LastRefreshedUtc,
                expired);
        }).ToList();
    }

    private static async Task<IResult> PlaceToLead(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var place = await db.Set<MarketPlace>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (place is null) return NotFound("place");
        if (place.MatchedAccountId is not null)
            return Problem(StatusCodes.Status409Conflict, "This practice is already a customer, so it can't be a lead.");
        if (await db.Set<Lead>().AnyAsync(l => l.PlaceId == place.PlaceId, ct))
            return Problem(StatusCodes.Status409Conflict, "This practice is already a lead.");
        var now = Now(clock);
        if (place.LastRefreshedUtc is null || place.LastRefreshedUtc < now.AddDays(-MarketingRules.PlaceCacheDays))
            return Problem(StatusCodes.Status409Conflict, "This place's details have expired. Search again to refresh them.");
        // Recheck against customers that may have arrived since the search.
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(place.Name, place.Phone, place.Website) is { } m)
        {
            place.MatchedAccountId = m.AccountId;
            place.MatchedBy = m.By;
            await db.SaveChangesAsync(ct);
            return Problem(StatusCodes.Status409Conflict, "This practice is already a customer, so it can't be a lead.");
        }

        var lead = new Lead
        {
            Source = LeadSources.Places, PlaceId = place.PlaceId, PracticeName = place.Name,
            ContactPhone = place.Phone, PhoneDigits = PhoneNumbers.Normalise(place.Phone), Website = place.Website,
            Specialty = place.SpecialtyGuess, Suburb = place.Suburb, State = place.State, Postcode = place.Postcode,
            Latitude = place.Latitude, Longitude = place.Longitude, Rating = place.Rating, ReviewCount = place.ReviewCount,
            OwnerId = user.IsInRole(nameof(StaffRole.Sales)) ? StaffId(user) : null,
            CreatedUtc = now, UpdatedUtc = now,
        };
        await RescoreAsync(db, lead, ct);
        db.Set<Lead>().Add(lead);
        place.LeadId = lead.Id;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadCreate, $"lead {lead.Id}", AuditStatus.Success, "from places");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    // ---------- Leads ----------

    /// <summary>ICP fit plus intent (<see cref="LeadQualification"/>); moves the lead to MQL at the threshold.</summary>
    internal static Task RescoreAsync(BackOfficeDbContext db, Lead lead, CancellationToken ct) =>
        LeadQualification.RescoreAsync(db, lead, LeadQualification.Threshold(db), lead.UpdatedUtc, ct);

    private static IReadOnlyList<ScoreReason> Reasons(Lead lead)
    {
        if (string.IsNullOrEmpty(lead.ScoreReasons)) return [];
        try { return JsonSerializer.Deserialize<List<ScoreReason>>(lead.ScoreReasons, MarketingJobs.JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }

    private static async Task<Dictionary<Guid, string>> NamesAsync(BackOfficeDbContext db, IEnumerable<Guid?> ids,
        CancellationToken ct)
    {
        var wanted = ids.OfType<Guid>().Distinct().ToList();
        return wanted.Count == 0
            ? []
            : await db.StaffUsers.AsNoTracking().Where(s => wanted.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);
    }

    private static LeadSummaryDto Summary(Lead l, IReadOnlyDictionary<Guid, string> names) =>
        new(l.Id, l.PracticeName, l.ContactName, l.Specialty, l.Suburb, l.State, l.Status, l.Source, l.Score, l.OwnerId,
            l.OwnerId is { } o ? names.GetValueOrDefault(o) : null, l.EmailConsent, l.CallConsent, l.DoNotCall,
            l.LinkedAccountId, l.UpdatedUtc, l.Stage, l.Band);

    private static async Task<LeadDetailDto> LeadDetailAsync(BackOfficeDbContext db, Lead l, CancellationToken ct)
    {
        var names = await NamesAsync(db, [l.OwnerId], ct);
        var linkedName = l.LinkedAccountId is { } a
            ? await db.BillingAccounts.AsNoTracking().Where(x => x.Id == a).Select(x => x.PracticeName).FirstOrDefaultAsync(ct)
            : null;
        var suppressed = l.PhoneDigits is { } pd &&
                         await db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == "phone" && s.Value == pd, ct);
        var (allowed, reason) = MarketingRules.CanCall(l, suppressed);
        return new LeadDetailDto(l.Id, l.Source, l.PlaceId, l.PracticeName, l.ContactName, l.ContactEmail, l.ContactPhone,
            l.Website, l.Specialty, l.Suburb, l.State, l.Postcode, l.Rating, l.ReviewCount, l.SizeEstimate, l.Status,
            l.OwnerId, l.OwnerId is { } o ? names.GetValueOrDefault(o) : null, l.Score, Reasons(l), l.ScoreExplanation,
            new ConsentDto(l.EmailConsent, l.EmailConsentUtc, l.EmailConsentSource),
            new ConsentDto(l.SmsConsent, l.SmsConsentUtc, l.SmsConsentSource),
            new ConsentDto(l.CallConsent, l.CallConsentUtc, l.CallConsentSource), l.DoNotCall, l.Notes, l.WonUtc,
            l.LinkedAccountId, linkedName, l.LastContactedUtc,
            new CallCheckDto(allowed, reason, allowed ? MarketingRules.CallLink(l) : null), l.CreatedUtc, l.UpdatedUtc,
            l.Stage, l.CurrentSoftware, null, PipelineOf(l), l.Band, l.PracticeType, l.PractitionerCount, l.LocationCount);
    }

    private static async Task<IResult> Leads(string? status, Guid? ownerId, string? q, string? specialty, string? state,
        bool? mine, ClaimsPrincipal user, BackOfficeDbContext db, CancellationToken ct)
    {
        var query = db.Set<Lead>().AsNoTracking();
        if (Clean(status, 20) is { } st) query = query.Where(l => l.Status == st);
        if (ownerId is { } o) query = query.Where(l => l.OwnerId == o);
        if (mine == true) { var me = StaffId(user); query = query.Where(l => l.OwnerId == me); }
        if (Clean(specialty, 60)?.ToLowerInvariant() is { } sp) query = query.Where(l => l.Specialty != null && l.Specialty.ToLower() == sp);
        if (Clean(state, 10)?.ToUpperInvariant() is { } s) query = query.Where(l => l.State == s);
        if (Clean(q, 100)?.ToLowerInvariant() is { } text)
            query = query.Where(l => l.PracticeName.ToLower().Contains(text) ||
                                     (l.ContactName != null && l.ContactName.ToLower().Contains(text)) ||
                                     (l.Suburb != null && l.Suburb.ToLower().Contains(text)));
        var leads = await query.OrderByDescending(l => l.Score).ThenBy(l => l.PracticeName).Take(500).ToListAsync(ct);
        var names = await NamesAsync(db, leads.Select(l => l.OwnerId), ct);
        var counts = await db.Set<Lead>().AsNoTracking().GroupBy(l => l.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        return Results.Ok(new
        {
            items = leads.Select(l => Summary(l, names)).ToList(),
            counts = LeadStatuses.All.ToDictionary(x => x, x => counts.FirstOrDefault(c => c.Status == x)?.Count ?? 0),
        });
    }

    private static async Task<IResult> Shortlist(int? perArea, string? state, BackOfficeDbContext db, CancellationToken ct)
    {
        var n = Math.Clamp(perArea ?? 5, 1, 50);
        var query = db.Set<Lead>().AsNoTracking().Where(l => LeadStatuses.Open.Contains(l.Status));
        if (Clean(state, 10)?.ToUpperInvariant() is { } s) query = query.Where(l => l.State == s);
        var list = MarketingRules.Shortlist(await query.ToListAsync(ct), n);
        var names = await NamesAsync(db, list.Select(l => l.OwnerId), ct);
        return Results.Ok(new { perArea = n, items = list.Select(l => Summary(l, names)).ToList() });
    }

    private static async Task<IResult> Owners(BackOfficeDbContext db, CancellationToken ct)
    {
        var staff = await db.StaffUsers.AsNoTracking().Where(s => s.IsActive).Where(Perms.Any(Perms.MarketingView))
            .OrderBy(s => s.Name).ToListAsync(ct);
        return Results.Ok(new { items = staff.Select(s => new OwnerDto(s.Id, s.Name, s.Role.ToString())).ToList() });
    }

    private static async Task<IResult> LeadDetail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        return lead is null ? NotFound("lead") : Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static string? ApplyLead(Lead lead, LeadRequest r)
    {
        var name = Clean(r.PracticeName, 300);
        if (name is null) return "Enter the practice name.";
        var source = Clean(r.Source, 20) ?? lead.Source;
        if (!LeadSources.All.Contains(source)) return "Choose a source: places, website, referral, event, manual or chat.";
        var size = Clean(r.SizeEstimate, 20);
        if (size is not null && !LeadSizes.All.Contains(size)) return "Size is solo, small, medium or large.";
        var email = Clean(r.ContactEmail, 254)?.ToLowerInvariant();
        if (email is not null && (!email.Contains('@') || email.Contains(' '))) return "That email address doesn't look right.";
        lead.Source = source;
        lead.PracticeName = name;
        lead.ContactName = Clean(r.ContactName, 200);
        lead.ContactEmail = email;
        lead.ContactPhone = Clean(r.ContactPhone, 40);
        lead.PhoneDigits = PhoneNumbers.Normalise(lead.ContactPhone);
        lead.Website = Clean(r.Website, 500);
        lead.Specialty = Clean(r.Specialty, 60)?.ToLowerInvariant();
        lead.Suburb = Clean(r.Suburb, 100);
        lead.State = Clean(r.State, 10)?.ToUpperInvariant();
        lead.Postcode = Clean(r.Postcode, 10);
        lead.SizeEstimate = size;
        lead.Notes = Clean(r.Notes, MaxText);
        lead.CurrentSoftware = Clean(r.CurrentSoftware, 100);
        return null;
    }

    private static async Task<IResult> CreateLead(LeadRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request is null) return Bad("Enter the lead's details.");
        var now = Now(clock);
        var lead = new Lead { CreatedUtc = now, UpdatedUtc = now };
        if (ApplyLead(lead, request) is { } error) return Bad(error);
        var index = await MarketingRules.CustomerIndexAsync(db, ct);
        if (index.Match(lead.PracticeName, lead.ContactPhone, lead.Website, lead.ContactEmail) is { } m)
            return Results.Problem(title: "This practice is already a customer, so it can't be a lead.",
                statusCode: StatusCodes.Status409Conflict,
                extensions: new Dictionary<string, object?> { ["code"] = "already_customer", ["accountId"] = m.AccountId });
        if (user.IsInRole(nameof(StaffRole.Sales))) lead.OwnerId = StaffId(user);
        // A lead with the same email or phone is merged into the existing one (result "merged").
        var (saved, merged) = await SaveOrMergeLeadAsync(db, lead, user, "a lead added by hand", audit, now, ct);
        return Results.Ok(await LeadDetailAsync(db, saved, ct) with { Result = merged ? "merged" : "created" });
    }

    private static async Task<IResult> UpdateLead(Guid id, LeadRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (request is null) return Bad("Enter the lead's details.");
        if (ApplyLead(lead, request) is { } error) return Bad(error);
        lead.UpdatedUtc = Now(clock);
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadUpdate, $"lead {lead.Id}", AuditStatus.Success);
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SetLeadStatus(Guid id, LeadStatusRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        var status = Clean(request?.Status, 20);
        if (status is null || !LeadStatuses.All.Contains(status)) return Bad("Choose a valid status.");
        if (status == LeadStatuses.Won) return Bad("Use Convert to mark a lead won.");
        var lostReason = Clean(request!.LostReason, 20);
        if (status is LeadStatuses.Lost or LeadStatuses.NotInterested)
        {
            if (lostReason is not null && !LostReasons.All.Contains(lostReason)) return Bad("Choose a valid reason.");
            if (status == LeadStatuses.Lost && lostReason is null) return Bad("Choose why the lead was lost.");
        }
        var old = lead.Status;
        var now = Now(clock);
        lead.Status = status;
        if (status is LeadStatuses.Lost or LeadStatuses.NotInterested)
        {
            lead.LostReason = lostReason;
            lead.LostNote = Clean(request.LostNote, 500);
            lead.NextAction = null;
            lead.NextActionDueUtc = null;
        }
        else
        {
            lead.LostReason = null;
            lead.LostNote = null;
        }
        if (status == LeadStatuses.DemoCompleted) lead.DemoCompletedUtc ??= now;
        if (status is LeadStatuses.Contacted or LeadStatuses.Interested or LeadStatuses.FollowUp or LeadStatuses.DemoBooked
            or LeadStatuses.DemoCompleted or LeadStatuses.Proposal) lead.LastContactedUtc = now;
        if (status == LeadStatuses.DoNotContact)
        {
            // Do not contact means every channel: withdraw consent and suppress the address and number.
            lead.EmailConsent = lead.SmsConsent = lead.CallConsent = false;
            lead.DoNotCall = true;
            await SuppressAsync(db, "email", lead.ContactEmail, "staff", now, ct);
            await SuppressAsync(db, "phone", lead.PhoneDigits, "staff", now, ct);
        }
        lead.UpdatedUtc = now;
        // Kept for the growth target: demos booked and trials started by month.
        AddStatusEvent(db, lead, old, status, StaffName(user), now,
            lead.LostReason is { } why ? $"{old} -> {status} ({why})" : null);
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadStatus, $"lead {lead.Id}", AuditStatus.Success,
            $"{old} -> {status}");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SetLeadOwner(Guid id, LeadOwnerRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (request?.OwnerId is { } ownerId &&
            !await db.StaffUsers.Where(Perms.Any(Perms.MarketingView)).AnyAsync(s => s.Id == ownerId && s.IsActive, ct))
            return Bad("Choose an active Sales, Marketing, Admin or Platform Owner staff member.");
        lead.OwnerId = request?.OwnerId;
        lead.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadOwner, $"lead {lead.Id}", AuditStatus.Success,
            lead.OwnerId?.ToString() ?? "unassigned");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SetLeadConsent(Guid id, LeadConsentRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (request is null || request.Channel is not ("email" or "sms" or "call")) return Bad("Choose email, SMS or calls.");
        var now = Now(clock);
        var source = Clean(request.Source, 200);
        var when = request.GivenUtc is { } g ? DateTime.SpecifyKind(g, DateTimeKind.Utc) : now;
        if (request.Given)
        {
            if (lead.Status == LeadStatuses.DoNotContact)
                return Problem(StatusCodes.Status409Conflict, "This lead is marked do not contact. Change its status first.");
            if (source is null) return Bad("Say how they agreed (for example \"web form 3 Mar\" or \"asked at the expo\").");
            if (when > now.AddMinutes(5)) return Bad("Consent can't be in the future.");
        }
        (bool Given, DateTime? When, string? Source) value = request.Given ? (true, when, source) : (false, null, null);
        switch (request.Channel)
        {
            case "email": (lead.EmailConsent, lead.EmailConsentUtc, lead.EmailConsentSource) = value; break;
            case "sms": (lead.SmsConsent, lead.SmsConsentUtc, lead.SmsConsentSource) = value; break;
            default: (lead.CallConsent, lead.CallConsentUtc, lead.CallConsentSource) = value; break;
        }
        lead.UpdatedUtc = now;
        await RescoreAsync(db, lead, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadConsent, $"lead {lead.Id}", AuditStatus.Success,
            $"{request.Channel} {(request.Given ? "given" : "withdrawn")}");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> SetDoNotCall(Guid id, DoNotCallRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        lead.DoNotCall = request?.DoNotCall ?? true;
        if (lead.DoNotCall) lead.CallConsent = false;
        lead.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadDoNotCall, $"lead {lead.Id}", AuditStatus.Success,
            lead.DoNotCall ? "on" : "off");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    /// <summary>
    /// We can't create Kavanii practices from here. Convert marks the lead won (waiting for the practice to sign up to
    /// Kavanii), makes a sales task to follow the sign-up, and links the lead straight away if a matching customer
    /// already exists. Later sign-ups are linked by <see cref="MarketingRules.LinkWonLeadsAsync"/>.
    /// </summary>
    private static async Task<IResult> ConvertLead(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (lead.Status == LeadStatuses.Won) return Problem(StatusCodes.Status409Conflict, "This lead is already won.");
        if (lead.Status == LeadStatuses.DoNotContact)
            return Problem(StatusCodes.Status409Conflict, "This lead is marked do not contact.");
        var now = Now(clock);
        AddStatusEvent(db, lead, lead.Status, LeadStatuses.Won, StaffName(user), now);
        lead.Status = LeadStatuses.Won;
        lead.WonUtc = now;
        lead.UpdatedUtc = now;
        // SalesTask.AccountId is required; until the practice signs up, the task carries the lead's id there.
        db.Set<SalesTask>().Add(new SalesTask
        {
            AccountId = lead.Id,
            AssigneeId = lead.OwnerId ?? StaffId(user),
            Kind = "lead-signup",
            Title = Clean($"Lead won: help {lead.PracticeName} sign up to Kavanii and start their trial", 300)!,
            DueUtc = now.AddDays(3),
            CreatedBy = StaffName(user),
            CreatedUtc = now,
        });
        await db.SaveChangesAsync(ct);
        await MarketingRules.LinkWonLeadsAsync(db, now, ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadConvert, $"lead {lead.Id}", AuditStatus.Success,
            lead.LinkedAccountId is { } a ? $"linked to account {a}" : "won, waiting for Kavanii sign-up");
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> LinkAccounts(ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var linked = await MarketingRules.LinkWonLeadsAsync(db, Now(clock), ct);
        var trials = await PipelineRules.SyncTrialStagesAsync(db, Now(clock), ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadLink, null, AuditStatus.Success,
            $"{linked} linked, {trials} trial stages updated");
        return Results.Ok(new { linked, trials });
    }

    private static async Task<IResult> ExplainLead(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IAiClient ai,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        // Business facts only (no contact person's details are sent).
        var facts = $"Specialty: {lead.Specialty ?? "unknown"}\nArea: {lead.Suburb} {lead.State}\n" +
                    $"Size: {lead.SizeEstimate ?? "unknown"}\nGoogle rating: {lead.Rating?.ToString("0.0") ?? "none"} " +
                    $"from {lead.ReviewCount ?? 0} reviews\nWebsite: {(lead.Website is null ? "no" : "yes")}\n" +
                    $"Status: {lead.Status}\nScore: {lead.Score}/100\nReasons:\n" +
                    string.Join('\n', Reasons(lead).Select(r => $"- {r.Label}: {r.Points:+0;-0;0}"));
        var result = await ai.CompleteAsync(new AiRequest("lead-score",
            "You help an Australian sales team prioritise practices for Kavanii, practice management software for " +
            "allied health and medical practices. In plain Australian English, explain this rule-based lead score in " +
            "3 to 5 short bullet points and suggest the best next step. Don't invent facts.",
            [new AiMessage("user", facts)], MaxTokens: 600), ct);
        if (!result.Ok) return AiUnavailable(result);
        lead.ScoreExplanation = Clean(result.Text, MaxText);
        lead.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.LeadExplain, $"lead {lead.Id}", AuditStatus.Success);
        return Results.Ok(await LeadDetailAsync(db, lead, ct));
    }

    private static async Task<IResult> CallCheck(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        return Results.Ok((await LeadDetailAsync(db, lead, ct)).CallCheck);
    }

    // ---------- Suppressions and unsubscribes ----------

    internal static async Task SuppressAsync(BackOfficeDbContext db, string kind, string? value, string source,
        DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        var v = kind == "email" ? value.Trim().ToLowerInvariant() : PhoneNumbers.Normalise(value) ?? "";
        if (v.Length == 0) return;
        if (await db.Set<MarketingSuppression>().AnyAsync(s => s.Kind == kind && s.Value == v, ct)) return;
        if (db.Set<MarketingSuppression>().Local.Any(s => s.Kind == kind && s.Value == v)) return;
        db.Set<MarketingSuppression>().Add(new MarketingSuppression { Kind = kind, Value = v, Source = source, CreatedUtc = now });
    }

    private static async Task<IResult> Suppressions(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.Set<MarketingSuppression>().AsNoTracking().OrderByDescending(s => s.CreatedUtc).Take(500)
            .ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(s => new { s.Id, s.Kind, s.Value, s.Source, s.CreatedUtc }) });
    }

    public sealed record SuppressionRequest(string? Kind, string? Value);

    /// <summary>Records an unsubscribe or "don't contact me" request received another way (reply, call). Sales can too.</summary>
    private static async Task<IResult> AddSuppression(SuppressionRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request?.Kind is not ("email" or "phone") || Clean(request.Value, 254) is not { } value)
            return Bad("Enter an email address or phone number.");
        var now = Now(clock);
        await SuppressAsync(db, request.Kind, value, "staff", now, ct);
        await ApplySuppressionToLeadsAsync(db, request.Kind, value, now, ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Suppression, request.Kind, AuditStatus.Success);
        return Results.NoContent();
    }

    internal static async Task ApplySuppressionToLeadsAsync(BackOfficeDbContext db, string kind, string value, DateTime now,
        CancellationToken ct)
    {
        if (kind == "email")
        {
            var email = value.Trim().ToLowerInvariant();
            foreach (var l in await db.Set<Lead>().Where(l => l.ContactEmail == email).ToListAsync(ct))
            {
                l.EmailConsent = false;
                l.UpdatedUtc = now;
            }
        }
        else if (PhoneNumbers.Normalise(value) is { } digits)
        {
            foreach (var l in await db.Set<Lead>().Where(l => l.PhoneDigits == digits).ToListAsync(ct))
            {
                l.SmsConsent = l.CallConsent = false;
                l.DoNotCall = true;
                l.UpdatedUtc = now;
            }
        }
    }

    /// <summary>
    /// The first unsubscribe address. Opening it changes nothing (mail scanners open every link): it shows the page
    /// with the Unsubscribe button, which posts to <see cref="EngagePaths.Unsubscribe"/>.
    /// </summary>
    private static IResult Unsubscribe(string? t, UnsubscribeTokens tokens) => UnsubscribePage(t, tokens);

    private static string Page(string message) =>
        "<!doctype html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><title>Kavanii</title>" +
        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>" +
        $"<body style=\"font-family:system-ui,sans-serif;max-width:36rem;margin:3rem auto;padding:0 1rem\"><h1>Kavanii</h1><p>{WebUtility.HtmlEncode(message)}</p></body></html>";

    // ---------- Daily job ----------

    private static async Task<IResult> RunDaily(HttpContext http, ClaimsPrincipal user, AuditLog audit, CancellationToken ct)
    {
        var result = await MarketingJobs.RunDailyAsync(http.RequestServices, ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Daily, null, AuditStatus.Success,
            $"places {result.PlacesRefreshed}/{result.PlacesCleared}, keywords {result.KeywordsSnapshotted}, linked {result.LeadsLinked}");
        return Results.Ok(result);
    }
}
