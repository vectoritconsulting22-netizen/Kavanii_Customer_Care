using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Google OAuth access tokens, from a service account (JWT bearer grant) or a refresh token. Tokens are cached in
/// memory until a minute before they expire. Nothing here is ever logged.
/// </summary>
public sealed class GoogleAuth(IHttpClientFactory http, TimeProvider clock)
{
    public const string TokenUrl = "https://oauth2.googleapis.com/token";
    public const string SearchConsoleScope = "https://www.googleapis.com/auth/webmasters.readonly";
    public const string AnalyticsScope = "https://www.googleapis.com/auth/analytics.readonly";

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _cache = new();

    /// <summary>A token for Search Console or GA4 (service account preferred, else the Google OAuth refresh token).</summary>
    public Task<string> GoogleTokenAsync(MarketingSettings s, string scope, CancellationToken ct)
    {
        if (s.ServiceAccountJson is { } json) return CachedAsync("sa|" + scope, () => ServiceAccountAsync(json, scope, ct));
        if (s is { OAuthClientId: { } id, OAuthClientSecret: { } secret, OAuthRefreshToken: { } refresh })
            return CachedAsync("rt|" + id, () => RefreshAsync(id, secret, refresh, ct));
        throw new InvalidOperationException("No Google credentials.");
    }

    /// <summary>A token for Google Ads (refresh token of a user with access to the Ads account).</summary>
    public Task<string> AdsTokenAsync(MarketingSettings s, CancellationToken ct) =>
        CachedAsync("ads|" + s.AdsClientId, () => RefreshAsync(s.AdsClientId!, s.AdsClientSecret!, s.AdsRefreshToken!, ct));

    private async Task<string> CachedAsync(string key, Func<Task<(string, int)>> fetch)
    {
        var now = clock.GetUtcNow();
        if (_cache.TryGetValue(key, out var hit) && hit.Expires > now) return hit.Token;
        var (token, seconds) = await fetch();
        _cache[key] = (token, now.AddSeconds(Math.Max(0, seconds - 60)));
        return token;
    }

    private Task<(string, int)> RefreshAsync(string clientId, string clientSecret, string refreshToken, CancellationToken ct) =>
        PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["refresh_token"] = refreshToken,
        }, ct);

    private Task<(string, int)> ServiceAccountAsync(string json, string scope, CancellationToken ct)
    {
        string email, key, tokenUri;
        try
        {
            using var doc = JsonDocument.Parse(json);
            email = doc.RootElement.GetProperty("client_email").GetString()!;
            key = doc.RootElement.GetProperty("private_key").GetString()!;
            tokenUri = doc.RootElement.TryGetProperty("token_uri", out var t) ? t.GetString() ?? TokenUrl : TokenUrl;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new GoogleApiException("Google:ServiceAccountJson isn't a valid service account key file.");
        }

        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var header = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = B64(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = email, scope, aud = tokenUri, iat = now, exp = now + 3600,
        }));
        using var rsa = RSA.Create();
        try { rsa.ImportFromPem(key); }
        catch (ArgumentException) { throw new GoogleApiException("The service account's private key couldn't be read."); }
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        return PostTokenAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["assertion"] = $"{header}.{claims}.{B64(signature)}",
        }, ct);
    }

    private async Task<(string, int)> PostTokenAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await client.PostAsync(TokenUrl, new FormUrlEncodedContent(form), ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google refused the sign-in ({(int)response.StatusCode}). Check the Google credentials.");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var token = doc.RootElement.GetProperty("access_token").GetString()!;
        var expires = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
        return (token, expires);
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>One place from a Places API (New) search, parsed.</summary>
public sealed record PlaceResult(string PlaceId, string Name, string? Address, string? Suburb, string? State,
    string? Postcode, double? Latitude, double? Longitude, string? Phone, string? Website, double? Rating,
    int? ReviewCount, IReadOnlyList<string> Types);

public sealed record PlaceSearch(IReadOnlyList<PlaceResult> Places, string? NextPageToken);

/// <summary>
/// Places API (New): Text Search (POST places:searchText) and Place Details (GET places/{id}), with field masks so
/// only the fields we use are requested (and billed). The key goes in the X-Goog-Api-Key header, never the URL.
/// </summary>
public sealed class PlacesClient(IHttpClientFactory http)
{
    public const string SearchUrl = "https://places.googleapis.com/v1/places:searchText";
    public const string DetailsUrl = "https://places.googleapis.com/v1/places/";

    private const string Fields = "id,displayName,formattedAddress,addressComponents,location,nationalPhoneNumber," +
                                  "websiteUri,rating,userRatingCount,types";

    public static string SearchFieldMask => string.Join(',', Fields.Split(',').Select(f => "places." + f)) + ",nextPageToken";

    public async Task<PlaceSearch> SearchAsync(MarketingSettings s, string textQuery, double? lat, double? lng,
        double? radiusKm, string? pageToken, CancellationToken ct)
    {
        if (s.PlacesApiKey is null) throw new NotConnectedException(s.Places);
        var body = new JsonObject { ["textQuery"] = textQuery, ["regionCode"] = "AU", ["pageSize"] = 20 };
        if (lat is not null && lng is not null)
        {
            body["locationBias"] = new JsonObject
            {
                ["circle"] = new JsonObject
                {
                    ["center"] = new JsonObject { ["latitude"] = lat, ["longitude"] = lng },
                    ["radius"] = Math.Clamp((radiusKm ?? 10) * 1000, 100, 50000),
                },
            };
        }
        if (!string.IsNullOrWhiteSpace(pageToken)) body["pageToken"] = pageToken;

        using var request = new HttpRequestMessage(HttpMethod.Post, SearchUrl)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Goog-Api-Key", s.PlacesApiKey);
        request.Headers.Add("X-Goog-FieldMask", SearchFieldMask);
        var json = await SendAsync(request, ct);
        return ParseSearch(json);
    }

    public async Task<PlaceResult?> DetailsAsync(MarketingSettings s, string placeId, CancellationToken ct)
    {
        if (s.PlacesApiKey is null) throw new NotConnectedException(s.Places);
        using var request = new HttpRequestMessage(HttpMethod.Get, DetailsUrl + Uri.EscapeDataString(placeId));
        request.Headers.Add("X-Goog-Api-Key", s.PlacesApiKey);
        request.Headers.Add("X-Goog-FieldMask", Fields);
        try
        {
            using var doc = JsonDocument.Parse(await SendAsync(request, ct));
            return ParsePlace(doc.RootElement);
        }
        catch (GoogleApiException) { return null; }
    }

    private async Task<string> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google Places answered {(int)response.StatusCode}. {GoogleError(text)}".Trim());
        return text;
    }

    /// <summary>The "error.message" from a Google error body, if any (never contains our key).</summary>
    public static string GoogleError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object &&
                e.TryGetProperty("message", out var m)) return m.GetString() ?? "";
        }
        catch (JsonException) { }
        return "";
    }

    public static PlaceSearch ParseSearch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var places = new List<PlaceResult>();
        if (doc.RootElement.TryGetProperty("places", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var p in list.EnumerateArray())
                if (ParsePlace(p) is { } place) places.Add(place);
        var next = doc.RootElement.TryGetProperty("nextPageToken", out var t) ? t.GetString() : null;
        return new PlaceSearch(places, string.IsNullOrEmpty(next) ? null : next);
    }

    public static PlaceResult? ParsePlace(JsonElement p)
    {
        var id = Str(p, "id");
        if (string.IsNullOrEmpty(id)) return null;
        var name = p.TryGetProperty("displayName", out var dn) && dn.ValueKind == JsonValueKind.Object ? Str(dn, "text") : null;
        string? suburb = null, state = null, postcode = null;
        if (p.TryGetProperty("addressComponents", out var comps) && comps.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in comps.EnumerateArray())
            {
                var types = c.TryGetProperty("types", out var ts) && ts.ValueKind == JsonValueKind.Array
                    ? ts.EnumerateArray().Select(x => x.GetString()).ToList()
                    : [];
                if (types.Contains("locality")) suburb = Str(c, "longText");
                else if (types.Contains("administrative_area_level_1")) state = Str(c, "shortText");
                else if (types.Contains("postal_code")) postcode = Str(c, "longText");
            }
        }
        double? lat = null, lng = null;
        if (p.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Object)
        {
            lat = Num(loc, "latitude");
            lng = Num(loc, "longitude");
        }
        var placeTypes = p.TryGetProperty("types", out var pt) && pt.ValueKind == JsonValueKind.Array
            ? pt.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList()
            : [];
        var reviews = p.TryGetProperty("userRatingCount", out var rc) && rc.TryGetInt32(out var n) ? n : (int?)null;
        return new PlaceResult(id, name ?? "(no name)", Str(p, "formattedAddress"), suburb, state, postcode, lat, lng,
            Str(p, "nationalPhoneNumber"), Str(p, "websiteUri"), Num(p, "rating"), reviews, placeTypes);
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
}

public sealed record SearchRow(string Key, double Clicks, double Impressions, double Ctr, double Position);

public sealed record SearchKeysRow(IReadOnlyList<string> Keys, double Clicks, double Impressions, double Ctr, double Position);

public sealed record Ga4Row(string Key, long Sessions, long Users, double KeyEvents, double TrialSignups);

public sealed record AdsCampaignRow(string Id, string Name, string Status, decimal Cost, long Clicks, long Impressions,
    double Conversions, decimal? CostPerConversion);

/// <summary>
/// Read-only reporting calls: Search Console Search Analytics, the GA4 Data API (runReport) and Google Ads (GAQL
/// search over REST). Nothing here changes anything in Google.
/// </summary>
public sealed class GoogleReportsClient(IHttpClientFactory http, GoogleAuth auth)
{
    public const string SearchConsoleBase = "https://www.googleapis.com/webmasters/v3/sites/";
    public const string AnalyticsBase = "https://analyticsdata.googleapis.com/v1beta/properties/";
    public const string AdsBase = "https://googleads.googleapis.com/";

    /// <summary>Search Analytics rows by "query" or "page" for a date range (Search Console data lags about 2 to 3 days).</summary>
    public async Task<IReadOnlyList<SearchRow>> SearchAnalyticsAsync(MarketingSettings s, string dimension,
        DateOnly start, DateOnly end, int rowLimit, CancellationToken ct)
    {
        if (!s.HasGoogleCredentials) throw new NotConnectedException(s.SearchConsole);
        var token = await auth.GoogleTokenAsync(s, GoogleAuth.SearchConsoleScope, ct);
        var body = new JsonObject
        {
            ["startDate"] = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["endDate"] = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["dimensions"] = new JsonArray(dimension),
            ["rowLimit"] = rowLimit,
        };
        var url = SearchConsoleBase + Uri.EscapeDataString(s.SearchConsoleSite) + "/searchAnalytics/query";
        var json = await PostAsync(url, token, body, null, "Search Console", ct);
        using var doc = JsonDocument.Parse(json);
        var rows = new List<SearchRow>();
        if (doc.RootElement.TryGetProperty("rows", out var list))
            foreach (var r in list.EnumerateArray())
            {
                var key = r.GetProperty("keys").EnumerateArray().FirstOrDefault().GetString() ?? "";
                rows.Add(new SearchRow(key, D(r, "clicks"), D(r, "impressions"), D(r, "ctr"), D(r, "position")));
            }
        return rows;
    }

    /// <summary>Search Analytics rows by several dimensions at once (for example query and page).</summary>
    public async Task<IReadOnlyList<SearchKeysRow>> SearchAnalyticsKeysAsync(MarketingSettings s, string[] dimensions,
        DateOnly start, DateOnly end, int rowLimit, CancellationToken ct)
    {
        if (!s.HasGoogleCredentials) throw new NotConnectedException(s.SearchConsole);
        var token = await auth.GoogleTokenAsync(s, GoogleAuth.SearchConsoleScope, ct);
        var dims = new JsonArray();
        foreach (var d in dimensions) dims.Add(d);
        var body = new JsonObject
        {
            ["startDate"] = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["endDate"] = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["dimensions"] = dims,
            ["rowLimit"] = rowLimit,
        };
        var url = SearchConsoleBase + Uri.EscapeDataString(s.SearchConsoleSite) + "/searchAnalytics/query";
        var json = await PostAsync(url, token, body, null, "Search Console", ct);
        using var doc = JsonDocument.Parse(json);
        var rows = new List<SearchKeysRow>();
        if (doc.RootElement.TryGetProperty("rows", out var list))
            foreach (var r in list.EnumerateArray())
                rows.Add(new SearchKeysRow(r.GetProperty("keys").EnumerateArray().Select(k => k.GetString() ?? "").ToList(),
                    D(r, "clicks"), D(r, "impressions"), D(r, "ctr"), D(r, "position")));
        return rows;
    }

    /// <summary>
    /// GA4 sessions, users and key events by one dimension (sessionDefaultChannelGroup or landingPagePlusQueryString),
    /// plus trial sign-ups (eventCount of the trial event) by the same dimension.
    /// </summary>
    public async Task<IReadOnlyList<Ga4Row>> Ga4ByAsync(MarketingSettings s, string dimension, int days, CancellationToken ct)
    {
        if (!s.HasGoogleCredentials || s.Ga4PropertyId is null) throw new NotConnectedException(s.Analytics);
        var token = await auth.GoogleTokenAsync(s, GoogleAuth.AnalyticsScope, ct);
        var url = AnalyticsBase + Uri.EscapeDataString(s.Ga4PropertyId) + ":runReport";
        var range = new JsonArray(new JsonObject { ["startDate"] = $"{days}daysAgo", ["endDate"] = "yesterday" });

        var traffic = new JsonObject
        {
            ["dateRanges"] = range.DeepClone(),
            ["dimensions"] = new JsonArray(new JsonObject { ["name"] = dimension }),
            // keyEvents replaced "conversions" in the GA4 Data API (2024).
            ["metrics"] = new JsonArray(new JsonObject { ["name"] = "sessions" }, new JsonObject { ["name"] = "totalUsers" },
                new JsonObject { ["name"] = "keyEvents" }),
            ["limit"] = 50,
            ["orderBys"] = new JsonArray(new JsonObject
            {
                ["metric"] = new JsonObject { ["metricName"] = "sessions" }, ["desc"] = true,
            }),
        };
        var trials = new JsonObject
        {
            ["dateRanges"] = range.DeepClone(),
            ["dimensions"] = new JsonArray(new JsonObject { ["name"] = dimension }),
            ["metrics"] = new JsonArray(new JsonObject { ["name"] = "eventCount" }),
            ["dimensionFilter"] = new JsonObject
            {
                ["filter"] = new JsonObject
                {
                    ["fieldName"] = "eventName",
                    ["stringFilter"] = new JsonObject { ["matchType"] = "EXACT", ["value"] = s.Ga4TrialEvent },
                },
            },
            ["limit"] = 250,
        };
        var trafficRows = ParseGa4(await PostAsync(url, token, traffic, null, "Google Analytics", ct));
        var trialRows = ParseGa4(await PostAsync(url, token, trials, null, "Google Analytics", ct))
            .ToDictionary(r => r.Key, r => r.Values[0]);
        return trafficRows.Select(r => new Ga4Row(r.Key, (long)r.Values[0], (long)r.Values[1], r.Values[2],
            trialRows.GetValueOrDefault(r.Key))).ToList();
    }

    private static List<(string Key, double[] Values)> ParseGa4(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var result = new List<(string, double[])>();
        if (!doc.RootElement.TryGetProperty("rows", out var rows)) return result;
        foreach (var r in rows.EnumerateArray())
        {
            var key = r.GetProperty("dimensionValues").EnumerateArray().First().GetProperty("value").GetString() ?? "";
            var values = r.GetProperty("metricValues").EnumerateArray()
                .Select(v => double.TryParse(v.GetProperty("value").GetString(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var d) ? d : 0).ToArray();
            result.Add((key, values));
        }
        return result;
    }

    /// <summary>Campaign spend, clicks and conversions (GAQL, read only).</summary>
    public async Task<IReadOnlyList<AdsCampaignRow>> AdsCampaignsAsync(MarketingSettings s, DateOnly start, DateOnly end,
        CancellationToken ct)
    {
        if (!s.Ads.Connected) throw new NotConnectedException(s.Ads);
        var token = await auth.AdsTokenAsync(s, ct);
        var query = "SELECT campaign.id, campaign.name, campaign.status, metrics.cost_micros, metrics.clicks, " +
                    "metrics.impressions, metrics.conversions FROM campaign " +
                    $"WHERE segments.date BETWEEN '{start:yyyy-MM-dd}' AND '{end:yyyy-MM-dd}' " +
                    "AND campaign.status != 'REMOVED' ORDER BY metrics.cost_micros DESC";
        var url = $"{AdsBase}{s.AdsApiVersion}/customers/{s.AdsCustomerId}/googleAds:search";
        var headers = new Dictionary<string, string> { ["developer-token"] = s.AdsDeveloperToken! };
        if (s.AdsLoginCustomerId is { } login) headers["login-customer-id"] = login;

        var rows = new Dictionary<string, AdsCampaignRow>();
        string? pageToken = null;
        var pages = 0;
        do
        {
            var body = new JsonObject { ["query"] = query };
            if (pageToken is not null) body["pageToken"] = pageToken;
            using var doc = JsonDocument.Parse(await PostAsync(url, token, body, headers, "Google Ads", ct));
            if (doc.RootElement.TryGetProperty("results", out var results))
                foreach (var r in results.EnumerateArray())
                {
                    var c = r.GetProperty("campaign");
                    var m = r.TryGetProperty("metrics", out var mm) ? mm : default;
                    var id = c.TryGetProperty("id", out var idv) ? idv.ToString() : "";
                    // int64 fields come back as JSON strings in the REST API.
                    var cost = Long(m, "costMicros") / 1_000_000m;
                    var conv = m.ValueKind == JsonValueKind.Object && m.TryGetProperty("conversions", out var cv)
                        && cv.ValueKind == JsonValueKind.Number ? cv.GetDouble() : 0;
                    rows[id] = new AdsCampaignRow(id, c.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                        c.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "", Math.Round(cost, 2),
                        Long(m, "clicks"), Long(m, "impressions"), conv,
                        conv > 0 ? Math.Round(cost / (decimal)conv, 2) : null);
                }
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var t) ? t.GetString() : null;
        } while (!string.IsNullOrEmpty(pageToken) && ++pages < 20);
        return rows.Values.ToList();
    }

    private static long Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind == JsonValueKind.Number ? v.GetInt64()
            : long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0;
    }

    private static double D(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    private async Task<string> PostAsync(string url, string token, JsonObject body, Dictionary<string, string>? headers,
        string service, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (headers is not null) foreach (var (k, v) in headers) request.Headers.Add(k, v);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"{service} answered {(int)response.StatusCode}. {PlacesClient.GoogleError(text)}".Trim());
        return text;
    }
}
