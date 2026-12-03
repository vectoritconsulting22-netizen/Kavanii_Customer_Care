using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// ---------- Settings ----------

/// <summary>
/// Google Business Profile. Off unless GoogleBusiness:Eligible is true: Google only allows a profile for a business with
/// a real address customers visit or a real service area, and a software company without one must not create one.
/// </summary>
public sealed class BusinessProfileSettings
{
    public const string Name = "Google Business Profile";
    public const string Scope = "https://www.googleapis.com/auth/business.manage";

    public const string EligibilityNote =
        "Google Business Profile is only for businesses with a real address customers can visit, or a real area they " +
        "serve in person. Turn it on only if Kavanii has one (an office that takes visitors, or staff who visit practices " +
        "in a set area). A profile at a virtual office or a home address that isn't shown can be suspended by Google.";

    public bool Eligible { get; init; }
    public string? ClientId { get; init; }
    public string? ClientSecret { get; init; }
    public string? RefreshToken { get; init; }

    /// <summary>accounts/{id}.</summary>
    public string? Account { get; init; }

    /// <summary>locations/{id} (empty: the account's first location).</summary>
    public string? Location { get; init; }

    public bool HasCredentials => ClientId is not null && ClientSecret is not null && RefreshToken is not null;
    public bool Configured => Eligible && HasCredentials && Account is not null;

    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (!Eligible) missing.Add("GoogleBusiness:Eligible");
        if (ClientId is null) missing.Add("GoogleBusiness:ClientId");
        if (ClientSecret is null) missing.Add("GoogleBusiness:ClientSecret");
        if (RefreshToken is null) missing.Add("GoogleBusiness:RefreshToken");
        if (Account is null) missing.Add("GoogleBusiness:AccountId");
        return missing;
    }

    public ConnectionStatus Status() => Configured
        ? ConnectionStatus.Ok(Name, $"Connected to {Account}{(Location is null ? "" : $", {Location}")}.")
        : new ConnectionStatus(Name, false, Missing(), Eligible
            ? "Not connected. Add " + string.Join(", ", Missing()) + "."
            : "Off. Kavanii must have a real address or service area before using Google Business Profile.");

    public static BusinessProfileSettings From(IConfiguration c) => new()
    {
        Eligible = bool.TryParse(c["GoogleBusiness:Eligible"], out var e) && e,
        // The Google OAuth client is reused when no separate one is set; its refresh token must include business.manage.
        ClientId = V(c, "GoogleBusiness:ClientId") ?? V(c, "Google:OAuthClientId"),
        ClientSecret = V(c, "GoogleBusiness:ClientSecret") ?? V(c, "Google:OAuthClientSecret"),
        RefreshToken = V(c, "GoogleBusiness:RefreshToken"),
        Account = Prefixed(V(c, "GoogleBusiness:AccountId"), "accounts/"),
        Location = Prefixed(V(c, "GoogleBusiness:LocationId"), "locations/"),
    };

    private static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    /// <summary>"123" or "accounts/123" → "accounts/123"; anything else is refused (it goes into addresses).</summary>
    internal static string? Prefixed(string? value, string prefix)
    {
        if (value is null) return null;
        var id = value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;
        return id.Length > 0 && id.All(char.IsAsciiDigit) ? prefix + id : null;
    }
}

// ---------- Local rank hook ----------

/// <summary>One measured local rank. Never estimated: when nothing measured it, there's no row.</summary>
public sealed record LocalRankResult(string Keyword, string Location, int? Position, string? MatchedName, DateTime CheckedUtc, string Source);

/// <summary>
/// Where local ("map pack") ranks come from. The default has none, so local rank shows as not measured. A SERP data
/// provider (for example the DataForSEO integration) registers its own implementation with
/// <c>services.AddSingleton&lt;ILocalRankSource, …&gt;()</c>, which replaces this one; nothing else changes.
/// </summary>
public interface ILocalRankSource
{
    /// <summary>The provider's name, shown beside any rank.</summary>
    string Name { get; }

    bool Available { get; }

    /// <summary>Measured ranks for each keyword in the location; keywords it couldn't measure are left out.</summary>
    Task<IReadOnlyList<LocalRankResult>> RanksAsync(IReadOnlyList<string> keywords, string location, CancellationToken ct);
}

public sealed class NoLocalRankSource : ILocalRankSource
{
    public string Name => "none";
    public bool Available => false;

    public Task<IReadOnlyList<LocalRankResult>> RanksAsync(IReadOnlyList<string> keywords, string location, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LocalRankResult>>([]);
}

// ---------- Entities ----------

public static class BusinessProfileStatuses
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Published = "published";
    public const string Sent = "sent";
    public const string Failed = "failed";
}

/// <summary>A Google Business Profile update (local post): drafted, approved by someone else, then published.</summary>
public sealed class BusinessProfilePost
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>locations/{id}.</summary>
    public string Location { get; set; } = "";

    public string Summary { get; set; } = "";

    /// <summary>LEARN_MORE, BOOK, SIGN_UP, CALL or empty.</summary>
    public string? ActionType { get; set; }

    public string? ActionUrl { get; set; }
    public string Status { get; set; } = BusinessProfileStatuses.Draft;
    public string CreatedBy { get; set; } = "";
    public Guid CreatedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? PublishedBy { get; set; }
    public DateTime? PublishedUtc { get; set; }

    /// <summary>Google's name for the post (accounts/…/locations/…/localPosts/…).</summary>
    public string? PlatformName { get; set; }

    public string? Url { get; set; }
    public string? Error { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A review on our profile (as Google last gave it) and our reply: drafted, approved by someone else, then sent.</summary>
public sealed class BusinessProfileReview
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Google's name for the review (accounts/…/locations/…/reviews/…).</summary>
    public string ReviewName { get; set; } = "";

    public string Location { get; set; } = "";
    public string? Reviewer { get; set; }
    public int? StarRating { get; set; }
    public string? Comment { get; set; }
    public DateTime? ReviewedUtc { get; set; }

    /// <summary>The reply Google shows now (ours, whether sent from here or not).</summary>
    public string? ExistingReply { get; set; }

    public string? ReplyDraft { get; set; }
    public string? ReplyStatus { get; set; }
    public string? DraftedBy { get; set; }
    public Guid? DraftedById { get; set; }
    public bool DraftFromAi { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? SentBy { get; set; }
    public DateTime? SentUtc { get; set; }
    public string? Error { get; set; }
    public DateTime FetchedUtc { get; set; }
}

public sealed class BusinessProfilePostConfiguration : IEntityTypeConfiguration<BusinessProfilePost>
{
    public void Configure(EntityTypeBuilder<BusinessProfilePost> e)
    {
        e.ToTable("MarketingBusinessProfilePost");
        e.HasKey(x => x.Id);
        e.Property(x => x.Location).HasMaxLength(100).IsRequired();
        e.Property(x => x.Summary).HasMaxLength(1500).IsRequired();
        e.Property(x => x.ActionType).HasMaxLength(20);
        e.Property(x => x.ActionUrl).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
        e.Property(x => x.PublishedBy).HasMaxLength(200);
        e.Property(x => x.PlatformName).HasMaxLength(300);
        e.Property(x => x.Url).HasMaxLength(500);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => new { x.Status, x.CreatedUtc });
    }
}

public sealed class BusinessProfileReviewConfiguration : IEntityTypeConfiguration<BusinessProfileReview>
{
    public void Configure(EntityTypeBuilder<BusinessProfileReview> e)
    {
        e.ToTable("MarketingBusinessProfileReview");
        e.HasKey(x => x.Id);
        e.HasIndex(x => x.ReviewName).IsUnique();
        e.Property(x => x.ReviewName).HasMaxLength(300).IsRequired();
        e.Property(x => x.Location).HasMaxLength(100).IsRequired();
        e.Property(x => x.Reviewer).HasMaxLength(200);
        e.Property(x => x.Comment).HasMaxLength(4000);
        e.Property(x => x.ExistingReply).HasMaxLength(4000);
        e.Property(x => x.ReplyDraft).HasMaxLength(4000);
        e.Property(x => x.ReplyStatus).HasMaxLength(20);
        e.Property(x => x.DraftedBy).HasMaxLength(200);
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
        e.Property(x => x.SentBy).HasMaxLength(200);
        e.Property(x => x.Error).HasMaxLength(500);
    }
}

// ---------- Client ----------

public sealed record BusinessLocation(string Name, string Title, string? Address, bool ServiceArea, string? Website);

public sealed record BusinessReviewData(string Name, string? Reviewer, int? Stars, string? Comment, DateTime? CreatedUtc, string? Reply);

public sealed record BusinessMetric(string Metric, string Label, long Total, IReadOnlyList<(DateOnly Date, long Value)> Daily);

/// <summary>
/// Google Business Profile APIs: Account Management (accounts), Business Information (locations), My Business v4 (local
/// posts and reviews) and Business Profile Performance (daily metrics). OAuth refresh token with business.manage.
/// </summary>
public sealed class BusinessProfileClient(IHttpClientFactory http, TimeProvider clock)
{
    public const string AccountsUrl = "https://mybusinessaccountmanagement.googleapis.com/v1/accounts";
    public const string InfoBase = "https://mybusinessbusinessinformation.googleapis.com/v1/";
    public const string V4Base = "https://mybusiness.googleapis.com/v4/";
    public const string PerformanceBase = "https://businessprofileperformance.googleapis.com/v1/";

    public static readonly (string Metric, string Label)[] Metrics =
    [
        ("BUSINESS_IMPRESSIONS_MOBILE_SEARCH", "Views on Search (mobile)"),
        ("BUSINESS_IMPRESSIONS_DESKTOP_SEARCH", "Views on Search (desktop)"),
        ("BUSINESS_IMPRESSIONS_MOBILE_MAPS", "Views on Maps (mobile)"),
        ("BUSINESS_IMPRESSIONS_DESKTOP_MAPS", "Views on Maps (desktop)"),
        ("WEBSITE_CLICKS", "Website clicks"),
        ("CALL_CLICKS", "Calls"),
        ("BUSINESS_DIRECTION_REQUESTS", "Direction requests"),
    ];

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new();

    private void Require(BusinessProfileSettings s)
    {
        if (!s.Configured) throw new NotConnectedException(s.Status());
    }

    public async Task<IReadOnlyList<string>> AccountsAsync(BusinessProfileSettings s, CancellationToken ct)
    {
        if (!s.Eligible || !s.HasCredentials) throw new NotConnectedException(s.Status());
        var body = await SendAsync(s, HttpMethod.Get, AccountsUrl, null, ct);
        return Array(body, "accounts").Select(a => Str(a, "name")).OfType<string>().ToList();
    }

    public async Task<IReadOnlyList<BusinessLocation>> LocationsAsync(BusinessProfileSettings s, CancellationToken ct)
    {
        Require(s);
        var body = await SendAsync(s, HttpMethod.Get,
            $"{InfoBase}{s.Account}/locations?readMask=name,title,storefrontAddress,serviceArea,websiteUri&pageSize=100", null, ct);
        return Array(body, "locations").Select(l =>
        {
            var address = l?["storefrontAddress"];
            var lines = address?["addressLines"] is JsonArray a ? string.Join(", ", a.Select(x => x?.GetValue<string>())) : null;
            var text = address is null ? null
                : string.Join(", ", new[] { lines, Str(address, "locality"), Str(address, "administrativeArea"), Str(address, "postalCode") }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
            return new BusinessLocation(Str(l, "name") ?? "", Str(l, "title") ?? "", text, l?["serviceArea"] is not null, Str(l, "websiteUri"));
        }).Where(l => l.Name.Length > 0).ToList();
    }

    /// <summary>The location to use: the configured one, else the account's first.</summary>
    public async Task<string> LocationAsync(BusinessProfileSettings s, CancellationToken ct) =>
        s.Location ?? (await LocationsAsync(s, ct)).FirstOrDefault()?.Name
        ?? throw new GoogleApiException("The Google Business Profile account has no locations.");

    public async Task<(string Name, string? Url)> CreatePostAsync(BusinessProfileSettings s, string location, string summary,
        string? actionType, string? actionUrl, CancellationToken ct)
    {
        Require(s);
        var post = new JsonObject { ["languageCode"] = "en-AU", ["summary"] = summary, ["topicType"] = "STANDARD" };
        if (actionType is not null)
        {
            var cta = new JsonObject { ["actionType"] = actionType };
            if (actionUrl is not null) cta["url"] = actionUrl;
            post["callToAction"] = cta;
        }
        var body = await SendAsync(s, HttpMethod.Post, $"{V4Base}{s.Account}/{location}/localPosts", post, ct);
        return (Str(body, "name") ?? throw new GoogleApiException("Google accepted the update but didn't say its name."), Str(body, "searchUrl"));
    }

    public async Task<IReadOnlyList<BusinessReviewData>> ReviewsAsync(BusinessProfileSettings s, string location, CancellationToken ct)
    {
        Require(s);
        var body = await SendAsync(s, HttpMethod.Get, $"{V4Base}{s.Account}/{location}/reviews?pageSize=50&orderBy=updateTime%20desc", null, ct);
        return Array(body, "reviews").Select(r => new BusinessReviewData(Str(r, "name") ?? "",
            r?["reviewer"]?["displayName"]?.GetValue<string>(), Stars(Str(r, "starRating")), Str(r, "comment"),
            DateTimeOffset.TryParse(Str(r, "createTime"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.UtcDateTime : null,
            r?["reviewReply"]?["comment"]?.GetValue<string>())).Where(r => r.Name.Length > 0).ToList();
    }

    public async Task ReplyAsync(BusinessProfileSettings s, string reviewName, string text, CancellationToken ct)
    {
        Require(s);
        await SendAsync(s, HttpMethod.Put, $"{V4Base}{reviewName}/reply", new JsonObject { ["comment"] = text }, ct);
    }

    public async Task<IReadOnlyList<BusinessMetric>> MetricsAsync(BusinessProfileSettings s, string location, DateOnly start,
        DateOnly end, CancellationToken ct)
    {
        Require(s);
        var q = new StringBuilder($"{PerformanceBase}{location}:fetchMultiDailyMetricsTimeSeries?");
        foreach (var (m, _) in Metrics) q.Append("dailyMetrics=").Append(m).Append('&');
        q.Append(CultureInfo.InvariantCulture, $"dailyRange.startDate.year={start.Year}&dailyRange.startDate.month={start.Month}&dailyRange.startDate.day={start.Day}");
        q.Append(CultureInfo.InvariantCulture, $"&dailyRange.endDate.year={end.Year}&dailyRange.endDate.month={end.Month}&dailyRange.endDate.day={end.Day}");
        var body = await SendAsync(s, HttpMethod.Get, q.ToString(), null, ct);
        var found = new Dictionary<string, List<(DateOnly, long)>>();
        foreach (var group in Array(body, "multiDailyMetricTimeSeries"))
            foreach (var series in Array(group, "dailyMetricTimeSeries"))
            {
                var metric = Str(series, "dailyMetric");
                if (metric is null) continue;
                var list = found.TryGetValue(metric, out var l) ? l : found[metric] = [];
                foreach (var v in Array(series?["timeSeries"], "datedValues"))
                {
                    var date = v?["date"];
                    if (date is null) continue;
                    try
                    {
                        var day = new DateOnly(Int(date, "year"), Int(date, "month"), Int(date, "day"));
                        list.Add((day, long.TryParse(Str(v, "value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0));
                    }
                    catch (ArgumentOutOfRangeException) { /* a malformed date is skipped */ }
                }
            }
        // Only metrics Google returned are shown; a missing one isn't reported as zero.
        return Metrics.Where(m => found.ContainsKey(m.Metric))
            .Select(m => new BusinessMetric(m.Metric, m.Label, found[m.Metric].Sum(x => x.Item2), found[m.Metric].OrderBy(x => x.Item1).ToList()))
            .ToList();
    }

    public static int? Stars(string? rating) => rating switch
    {
        "ONE" => 1, "TWO" => 2, "THREE" => 3, "FOUR" => 4, "FIVE" => 5, _ => null,
    };

    private async Task<string> TokenAsync(BusinessProfileSettings s, CancellationToken ct)
    {
        var key = s.ClientId + "|" + s.RefreshToken!.GetHashCode();
        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(key, out var hit) && hit.Expires > now) return hit.Token;
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await client.PostAsync(GoogleAuth.TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["client_id"] = s.ClientId!, ["client_secret"] = s.ClientSecret!,
            ["refresh_token"] = s.RefreshToken!,
        }), ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google refused the Business Profile sign-in ({(int)response.StatusCode}). Check GoogleBusiness:RefreshToken.");
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        var token = Str(json, "access_token") ?? throw new GoogleApiException("Google didn't give an access token.");
        var seconds = json?["expires_in"] is JsonValue v && v.TryGetValue<int>(out var sec) ? sec : 3600;
        _tokens[key] = (token, now.AddSeconds(Math.Max(0, seconds - 60)));
        return token;
    }

    private async Task<JsonNode?> SendAsync(BusinessProfileSettings s, HttpMethod method, string url, JsonObject? body, CancellationToken ct)
    {
        var token = await TokenAsync(s, ct);
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google Business Profile answered {(int)response.StatusCode}. {PlacesClient.GoogleError(text)}".Trim());
        if (text.Length == 0) return null;
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static IEnumerable<JsonNode?> Array(JsonNode? node, string name) => node?[name] is JsonArray a ? a : [];

    private static string? Str(JsonNode? node, string name) =>
        node?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int Int(JsonNode node, string name) =>
        node[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0;
}

// ---------- Rules and command centre ----------

public static class BusinessProfileRules
{
    public const string AuditAction = "marketing.business-profile";

    public static readonly string[] ActionTypes = ["LEARN_MORE", "BOOK", "SIGN_UP", "CALL"];

    /// <summary>Google allows up to 1500 characters in an update.</summary>
    public const int SummaryMax = 1500;

    /// <summary>
    /// Reviews without a reply, and approved or failed updates. Reviews are only stored while the profile is switched on,
    /// and only those read in the last 60 days count, so switching it off lets these fade out.
    /// </summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var fresh = now.AddDays(-60);
        var unanswered = await db.Set<BusinessProfileReview>().AsNoTracking()
            .Where(r => r.FetchedUtc >= fresh && r.ExistingReply == null && r.ReplyStatus != BusinessProfileStatuses.Sent)
            .OrderBy(r => r.ReviewedUtc).Take(CommandCentre.MaxPerSource).ToListAsync(ct);
        foreach (var r in unanswered)
        {
            var low = r.StarRating is <= 3;
            list.Add(new RecommendationCandidate("gbp-review", $"gbp-review:{r.Id}", "growth",
                r.ReplyStatus == BusinessProfileStatuses.Approved ? "Send the approved Google review reply"
                : r.ReplyStatus == BusinessProfileStatuses.Draft ? "Approve the drafted Google review reply"
                : $"Reply to {r.Reviewer ?? "a"}'s {(r.StarRating is { } s ? s + "-star " : "")}Google review",
                low ? "A critical review without a reply is what most people read first." : "Replying to reviews shows people we're listening.",
                r.Comment is null ? null : SocialPublishing.Cut(r.Comment, 300), low ? RecommendationImpacts.High : RecommendationImpacts.Low,
                "none", false, true, "#/marketing/local", Urgency: low ? 6 : 1));
        }
        var failed = await db.Set<BusinessProfilePost>().AsNoTracking()
            .Where(p => p.UpdatedUtc >= fresh && (p.Status == BusinessProfileStatuses.Failed || p.Status == BusinessProfileStatuses.Approved))
            .Take(CommandCentre.MaxPerSource).ToListAsync(ct);
        foreach (var p in failed)
            list.Add(new RecommendationCandidate("gbp-post", $"gbp-post:{p.Id}", "growth",
                p.Status == BusinessProfileStatuses.Failed ? "Retry the failed Google Business Profile update" : "Publish the approved Google Business Profile update",
                p.Status == BusinessProfileStatuses.Failed ? $"It didn't go out: {p.Error}" : "It's approved but hasn't been published yet.",
                SocialPublishing.Cut(p.Summary, 300), RecommendationImpacts.Low, "none", false, true, "#/marketing/local"));
        return list;
    }
}

// ---------- Endpoints ----------

public sealed record BusinessPostRequest(string? Summary, string? ActionType, string? ActionUrl, string? Location);

public sealed record BusinessReplyRequest(string? Text);

public static partial class MarketingEndpoints
{
    private static void MapBusinessProfileEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/local", LocalOverview);
        view.MapGet("/local/locations", LocalLocations);
        view.MapGet("/local/metrics", LocalMetrics);
        view.MapGet("/local/rank", LocalRank);
        manage.MapPost("/local/reviews/refresh", RefreshLocalReviews);
        manage.MapPut("/local/reviews/{id:guid}/draft", DraftLocalReply);
        manage.MapPost("/local/reviews/{id:guid}/suggest", SuggestLocalReply);
        manage.MapPost("/local/reviews/{id:guid}/approve", ApproveLocalReply);
        manage.MapPost("/local/reviews/{id:guid}/send", SendLocalReply);
        manage.MapPost("/local/posts", CreateLocalPost);
        manage.MapPut("/local/posts/{id:guid}", UpdateLocalPost);
        manage.MapPost("/local/posts/{id:guid}/approve", ApproveLocalPost);
        manage.MapPost("/local/posts/{id:guid}/publish", PublishLocalPost);
        manage.MapDelete("/local/posts/{id:guid}", DeleteLocalPost);
    }

    private static IResult? NotEligible(BusinessProfileSettings s) => s.Eligible ? null
        : Results.Problem(title: "Google Business Profile is off. " + BusinessProfileSettings.EligibilityNote,
            statusCode: StatusCodes.Status409Conflict, extensions: new Dictionary<string, object?> { ["code"] = "not_eligible" });

    /// <summary>The author can't approve their own (unless their role may self-approve), as in the studio.</summary>
    private static bool MayApprove(ClaimsPrincipal user, Guid? authorId) =>
        authorId is null || authorId != StaffId(user) || IsPlatformOwner(user);

    private static async Task<IResult> LocalOverview(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        ILocalRankSource rank, CancellationToken ct)
    {
        var s = BusinessProfileSettings.From(config);
        var posts = await db.Set<BusinessProfilePost>().AsNoTracking().OrderByDescending(p => p.CreatedUtc).Take(50).ToListAsync(ct);
        var reviews = await db.Set<BusinessProfileReview>().AsNoTracking().OrderByDescending(r => r.ReviewedUtc).Take(100).ToListAsync(ct);
        return Results.Ok(new
        {
            eligible = s.Eligible,
            eligibilityNote = BusinessProfileSettings.EligibilityNote,
            connection = s.Status(),
            location = s.Location,
            stopped = await Automation.StoppedAsync(db, AutomationStops.Publishing, ct),
            localRank = new
            {
                available = rank.Available,
                source = rank.Available ? rank.Name : null,
                note = rank.Available
                    ? $"Local ranks come from {rank.Name} and are shown only where it measured them."
                    : "Local rank isn't measured: no rank data source is connected. It's never estimated.",
            },
            posts,
            reviews = reviews.Select(r => new
            {
                r.Id, r.Reviewer, r.StarRating, r.Comment, r.ReviewedUtc, r.ExistingReply, r.ReplyDraft, r.ReplyStatus,
                r.DraftedBy, r.DraftFromAi, r.ApprovedBy, r.ApprovedUtc, r.SentBy, r.SentUtc, r.Error, r.FetchedUtc,
                mayApprove = MayApprove(user, r.DraftedById),
            }),
            actionTypes = BusinessProfileRules.ActionTypes,
            canManage = CanManage(user),
        });
    }

    private static Task<IResult> LocalLocations(IConfiguration config, BusinessProfileClient client, CancellationToken ct) =>
        Google(async () =>
        {
            var s = BusinessProfileSettings.From(config);
            if (NotEligible(s) is { } no) return no;
            if (s.Account is null) return Results.Ok(new { accounts = await client.AccountsAsync(s, ct), locations = Array.Empty<BusinessLocation>() });
            return Results.Ok(new { accounts = new[] { s.Account }, locations = await client.LocationsAsync(s, ct) });
        });

    private static Task<IResult> LocalMetrics(int? days, IConfiguration config, BusinessProfileClient client, TimeProvider clock,
        CancellationToken ct) =>
        Google(async () =>
        {
            var s = BusinessProfileSettings.From(config);
            if (NotEligible(s) is { } no) return no;
            var span = Math.Clamp(days ?? 28, 7, 180);
            // Performance data lags a few days; the range ends 3 days ago.
            var end = DateOnly.FromDateTime(Now(clock)).AddDays(-3);
            var start = end.AddDays(-(span - 1));
            var location = await client.LocationAsync(s, ct);
            var metrics = await client.MetricsAsync(s, location, start, end, ct);
            return Results.Ok(new
            {
                location, start, end,
                metrics = metrics.Select(m => new
                {
                    m.Metric, m.Label, m.Total, daily = m.Daily.Select(d => new { date = d.Date, value = d.Value }),
                }),
            });
        });

    private static async Task<IResult> LocalRank(string? keywords, string? location, ILocalRankSource rank, IConfiguration config,
        CancellationToken ct)
    {
        if (NotEligible(BusinessProfileSettings.From(config)) is { } no) return no;
        if (!rank.Available)
            return Results.Ok(new { available = false, ranks = Array.Empty<LocalRankResult>(), note = "Local rank isn't measured: no rank data source is connected. It's never estimated." });
        var list = (keywords ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => k.Length > 100 ? k[..100] : k).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList();
        if (list.Count == 0) return Bad("Enter up to 10 keywords, separated by commas.");
        var where = Clean(location, 100) ?? "Australia";
        var ranks = await rank.RanksAsync(list, where, ct);
        return Results.Ok(new { available = true, source = rank.Name, ranks, unmeasured = list.Where(k => ranks.All(r => !r.Keyword.Equals(k, StringComparison.OrdinalIgnoreCase))) });
    }

    private static Task<IResult> RefreshLocalReviews(ClaimsPrincipal user, IConfiguration config, BusinessProfileClient client,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        Google(async () =>
        {
            var s = BusinessProfileSettings.From(config);
            if (NotEligible(s) is { } no) return no;
            var location = await client.LocationAsync(s, ct);
            var reviews = await client.ReviewsAsync(s, location, ct);
            var names = reviews.Select(r => r.Name).ToList();
            var known = await db.Set<BusinessProfileReview>().Where(r => names.Contains(r.ReviewName)).ToDictionaryAsync(r => r.ReviewName, ct);
            var now = Now(clock);
            var added = 0;
            foreach (var r in reviews)
            {
                if (!known.TryGetValue(r.Name, out var row))
                {
                    db.Set<BusinessProfileReview>().Add(row = new BusinessProfileReview { ReviewName = r.Name, Location = location });
                    added++;
                }
                row.Reviewer = SocialPublishing.Cut(r.Reviewer, 200);
                row.StarRating = r.Stars;
                row.Comment = SocialPublishing.Cut(r.Comment, 4000);
                row.ReviewedUtc = r.CreatedUtc;
                row.ExistingReply = SocialPublishing.Cut(r.Reply, 4000);
                row.FetchedUtc = now;
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, "reviews", AuditStatus.Success, $"refresh: {reviews.Count} reviews, {added} new");
            return Results.Ok(new { total = reviews.Count, added, message = $"{reviews.Count} reviews read; {added} new." });
        });

    private static async Task<(BusinessProfileReview? Review, IResult? Problem)> EditableReviewAsync(BackOfficeDbContext db, Guid id,
        IConfiguration config, CancellationToken ct)
    {
        if (NotEligible(BusinessProfileSettings.From(config)) is { } no) return (null, no);
        var r = await db.Set<BusinessProfileReview>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return (null, NotFound("review"));
        if (r.ReplyStatus == BusinessProfileStatuses.Sent) return (null, Problem(StatusCodes.Status409Conflict, "The reply was already sent."));
        return (r, null);
    }

    private static async Task<IResult> DraftLocalReply(Guid id, BusinessReplyRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IConfiguration config, AuditLog audit, CancellationToken ct)
    {
        var (r, problem) = await EditableReviewAsync(db, id, config, ct);
        if (problem is not null) return problem;
        var text = Clean(request?.Text, 4000);
        if (text is null) return Bad("Write the reply.");
        r!.ReplyDraft = text;
        r.ReplyStatus = BusinessProfileStatuses.Draft;
        r.DraftedBy = StaffName(user);
        r.DraftedById = StaffId(user);
        r.DraftFromAi = false;
        r.ApprovedBy = null;
        r.ApprovedUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"review {r.Id}", AuditStatus.Success, "reply drafted");
        return Results.Ok(r);
    }

    private static async Task<IResult> SuggestLocalReply(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        IAiClient ai, AuditLog audit, CancellationToken ct)
    {
        var (r, problem) = await EditableReviewAsync(db, id, config, ct);
        if (problem is not null) return problem;
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("review-reply",
            "You draft a short public reply from the Kavanii team to a Google review of Kavanii, Australian practice " +
            "management software. Plain, warm Australian English, 2 to 4 sentences, no hype. Thank them by first name " +
            "if given. For criticism: acknowledge it, don't argue, and invite them to contact support@kavanii.com.au. " +
            "Never mention or guess at anyone's health, patients or account details, never offer anything in return, " +
            "and don't invent facts or promises. Answer with the reply text only.\n\n" + BrandRules.PromptFacts(brand),
            [new AiMessage("user", $"Reviewer: {r!.Reviewer ?? "unknown"}\nStars: {r.StarRating?.ToString() ?? "unknown"}\nReview:\n{r.Comment ?? "(no text)"}")],
            MaxTokens: 400, CustomerSensitive: true), ct);
        if (!result.Ok) return AiUnavailable(result);
        r.ReplyDraft = SocialPublishing.Cut(result.Text.Trim(), 4000);
        r.ReplyStatus = BusinessProfileStatuses.Draft;
        r.DraftedBy = StaffName(user);
        r.DraftedById = StaffId(user);
        r.DraftFromAi = true;
        r.ApprovedBy = null;
        r.ApprovedUtc = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"review {r.Id}", AuditStatus.Success, "ai reply draft");
        return Results.Ok(r);
    }

    private static async Task<IResult> ApproveLocalReply(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (r, problem) = await EditableReviewAsync(db, id, config, ct);
        if (problem is not null) return problem;
        if (r!.ReplyStatus != BusinessProfileStatuses.Draft || r.ReplyDraft is null) return Problem(StatusCodes.Status409Conflict, "Draft a reply first.");
        if (!MayApprove(user, r.DraftedById)) return Problem(StatusCodes.Status409Conflict, "Someone other than the person who drafted it must approve it.");
        r.ReplyStatus = BusinessProfileStatuses.Approved;
        r.ApprovedBy = StaffName(user);
        r.ApprovedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"review {r.Id}", AuditStatus.Success, "reply approved");
        return Results.Ok(r);
    }

    private static async Task<IResult> SendLocalReply(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        BusinessProfileClient client, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var (r, problem) = await EditableReviewAsync(db, id, config, ct);
        if (problem is not null) return problem;
        if (r!.ReplyStatus is not (BusinessProfileStatuses.Approved or BusinessProfileStatuses.Failed) || r.ApprovedBy is null)
            return Problem(StatusCodes.Status409Conflict, "Only an approved reply can be sent.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        return await Google(async () =>
        {
            try
            {
                await client.ReplyAsync(BusinessProfileSettings.From(config), r.ReviewName, r.ReplyDraft!, ct);
                r.ReplyStatus = BusinessProfileStatuses.Sent;
                r.SentBy = StaffName(user);
                r.SentUtc = Now(clock);
                r.ExistingReply = r.ReplyDraft;
                r.Error = null;
            }
            catch (GoogleApiException ex)
            {
                r.ReplyStatus = BusinessProfileStatuses.Failed;
                r.Error = SocialPublishing.Cut(ex.Message, 500);
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"review {r.Id}",
                r.Error is null ? AuditStatus.Success : AuditStatus.Failure, r.Error ?? "reply sent");
            return r.Error is null ? Results.Ok(r) : Problem(StatusCodes.Status502BadGateway, "The reply wasn't sent: " + r.Error);
        });
    }

    private static string? ValidPost(BusinessPostRequest? request, out string? summary, out string? actionType, out string? actionUrl)
    {
        summary = Clean(request?.Summary, BusinessProfileRules.SummaryMax + 1);
        actionType = Clean(request?.ActionType, 20)?.ToUpperInvariant();
        actionUrl = Clean(request?.ActionUrl, 500);
        if (summary is null) return "Write the update.";
        if (summary.Length > BusinessProfileRules.SummaryMax) return $"Google allows {BusinessProfileRules.SummaryMax} characters.";
        if (actionType is not null && !BusinessProfileRules.ActionTypes.Contains(actionType)) return "Choose Learn more, Book, Sign up or Call.";
        if (actionType is not null and not "CALL" && (actionUrl is null || !StudioRules.IsWebUrl(actionUrl) || !actionUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            return "The button needs an https link.";
        if (actionType is null or "CALL") actionUrl = null;
        return null;
    }

    private static async Task<IResult> CreateLocalPost(BusinessPostRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = BusinessProfileSettings.From(config);
        if (NotEligible(s) is { } no) return no;
        if (ValidPost(request, out var summary, out var actionType, out var actionUrl) is { } error) return Bad(error);
        var location = BusinessProfileSettings.Prefixed(Clean(request!.Location, 100), "locations/") ?? s.Location ?? "";
        var now = Now(clock);
        var post = new BusinessProfilePost
        {
            Location = location, Summary = summary!, ActionType = actionType, ActionUrl = actionUrl, CreatedBy = StaffName(user),
            CreatedById = StaffId(user), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<BusinessProfilePost>().Add(post);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"post {post.Id}", AuditStatus.Success, "drafted");
        return Results.Ok(post);
    }

    private static async Task<IResult> UpdateLocalPost(Guid id, BusinessPostRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (NotEligible(BusinessProfileSettings.From(config)) is { } no) return no;
        var post = await db.Set<BusinessProfilePost>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post is null) return NotFound("update");
        if (post.Status == BusinessProfileStatuses.Published) return Problem(StatusCodes.Status409Conflict, "It's already published.");
        if (ValidPost(request, out var summary, out var actionType, out var actionUrl) is { } error) return Bad(error);
        post.Summary = summary!;
        post.ActionType = actionType;
        post.ActionUrl = actionUrl;
        // A change needs approving again, by someone other than the editor.
        post.Status = BusinessProfileStatuses.Draft;
        post.ApprovedBy = null;
        post.ApprovedUtc = null;
        post.CreatedBy = StaffName(user);
        post.CreatedById = StaffId(user);
        post.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"post {post.Id}", AuditStatus.Success, "edited");
        return Results.Ok(post);
    }

    private static async Task<IResult> ApproveLocalPost(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (NotEligible(BusinessProfileSettings.From(config)) is { } no) return no;
        var post = await db.Set<BusinessProfilePost>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post is null) return NotFound("update");
        if (post.Status != BusinessProfileStatuses.Draft) return Problem(StatusCodes.Status409Conflict, "Only a draft can be approved.");
        if (!MayApprove(user, post.CreatedById)) return Problem(StatusCodes.Status409Conflict, "Someone other than the person who wrote it must approve it.");
        post.Status = BusinessProfileStatuses.Approved;
        post.ApprovedBy = StaffName(user);
        post.ApprovedUtc = post.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"post {post.Id}", AuditStatus.Success, "approved");
        return Results.Ok(post);
    }

    private static async Task<IResult> PublishLocalPost(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        BusinessProfileClient client, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var s = BusinessProfileSettings.From(config);
        if (NotEligible(s) is { } no) return no;
        var post = await db.Set<BusinessProfilePost>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post is null) return NotFound("update");
        if (post.Status is not (BusinessProfileStatuses.Approved or BusinessProfileStatuses.Failed) || post.ApprovedBy is null)
            return Problem(StatusCodes.Status409Conflict, "Only an approved update can be published.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        return await Google(async () =>
        {
            var now = Now(clock);
            try
            {
                if (post.Location.Length == 0) post.Location = await client.LocationAsync(s, ct);
                var (name, url) = await client.CreatePostAsync(s, post.Location, post.Summary, post.ActionType, post.ActionUrl, ct);
                post.PlatformName = SocialPublishing.Cut(name, 300);
                post.Url = SocialPublishing.Cut(url, 500);
                post.Status = BusinessProfileStatuses.Published;
                post.PublishedBy = StaffName(user);
                post.PublishedUtc = now;
                post.Error = null;
            }
            catch (GoogleApiException ex)
            {
                post.Status = BusinessProfileStatuses.Failed;
                post.Error = SocialPublishing.Cut(ex.Message, 500);
            }
            post.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"post {post.Id}",
                post.Error is null ? AuditStatus.Success : AuditStatus.Failure, post.Error ?? $"published {post.PlatformName}");
            return post.Error is null ? Results.Ok(post) : Problem(StatusCodes.Status502BadGateway, "The update wasn't published: " + post.Error);
        });
    }

    private static async Task<IResult> DeleteLocalPost(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var post = await db.Set<BusinessProfilePost>().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (post is null) return NotFound("update");
        if (post.Status == BusinessProfileStatuses.Published)
            return Problem(StatusCodes.Status409Conflict, "It's already on Google. Remove it in Google Business Profile.");
        db.Set<BusinessProfilePost>().Remove(post);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, BusinessProfileRules.AuditAction, $"post {post.Id}", AuditStatus.Success, "deleted");
        return Results.Ok();
    }
}

/// <summary>The Settings screen's "Test connection": signs in, lists accounts, then the configured account's locations.</summary>
public static class BusinessProfileConnectionTest
{
    public static async Task<(bool Ok, string Message)> RunAsync(BusinessProfileSettings s, IHttpClientFactory http,
        TimeProvider clock, CancellationToken ct)
    {
        if (!s.Eligible) return (false, "Switch on \"Kavanii has a real address or service area\" first (only if it's true).");
        if (!s.HasCredentials) return (false, "Add the OAuth client and a refresh token with the business.manage scope.");
        var client = new BusinessProfileClient(http, clock);
        try
        {
            var accounts = await client.AccountsAsync(s, ct);
            if (s.Account is null)
                return (accounts.Count > 0, accounts.Count > 0
                    ? "Signed in. Set the account ID to one of: " + string.Join(", ", accounts.Take(10)) + "."
                    : "Signed in, but this Google user doesn't manage any Business Profile accounts.");
            var locations = await client.LocationsAsync(s, ct);
            if (locations.Count == 0) return (false, $"Signed in to {s.Account}, but it has no locations.");
            if (s.Location is not null && locations.All(l => l.Name != s.Location))
                return (false, $"{s.Location} isn't in {s.Account}. Its locations: " + string.Join(", ", locations.Take(10).Select(l => $"{l.Name} ({l.Title})")) + ".");
            var chosen = locations.FirstOrDefault(l => l.Name == s.Location) ?? locations[0];
            return (true, $"Connected to {chosen.Title} ({chosen.Name}){(chosen.Address is null ? chosen.ServiceArea ? ", a service-area business" : "" : $", {chosen.Address}")}.");
        }
        catch (GoogleApiException e) { return (false, e.Message); }
        catch (HttpRequestException) { return (false, "Couldn't reach Google."); }
    }
}
