using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Kavanii's own Google rating and recent reviews from Places API (New) Place Details, with a field mask so only the
/// rating, count and reviews are requested. The key goes in X-Goog-Api-Key, never the URL. Places returns at most 5
/// reviews.
/// </summary>
public sealed class ReviewsClient(IHttpClientFactory http)
{
    public const string FieldMask = "rating,userRatingCount,reviews";

    public async Task<ReviewSummary> FetchAsync(string apiKey, string placeId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, PlacesClient.DetailsUrl + Uri.EscapeDataString(placeId));
        request.Headers.Add("X-Goog-Api-Key", apiKey);
        request.Headers.Add("X-Goog-FieldMask", FieldMask);
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google Places answered {(int)response.StatusCode}. {PlacesClient.GoogleError(text)}".Trim());
        return ReviewsRules.ParsePlace(text);
    }
}

public static class ReviewsJobs
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

    /// <summary>Fetches and stores the rating and reviews when configured and the last check is a day old. True when checked.</summary>
    public static async Task<bool> RefreshIfDueAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var engage = sp.GetRequiredService<EngageSettings>();
        var marketing = sp.GetRequiredService<MarketingSettings>();
        if (engage.GooglePlaceId is null || marketing.PlacesApiKey is null) return false;
        var last = await db.Set<GoogleReviewSnapshot>().AsNoTracking().Where(s => s.PlaceId == engage.GooglePlaceId)
            .OrderByDescending(s => s.CheckedUtc).Select(s => (DateTime?)s.CheckedUtc).FirstOrDefaultAsync(ct);
        if (last is { } l && now - l < CheckEvery) return false;
        try
        {
            await RefreshAsync(sp, ct);
            // Best effort: AI sentiment labels for the new reviews.
            try
            {
                await ReviewHistory.LabelSentimentAsync(db, sp.GetRequiredService<global::Kavanii.BackOffice.Api.Ai.IAiClient>(), now, 10, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
            return true;
        }
        catch (Exception e) when (e is GoogleApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Fetches now and adds a snapshot (history kept) and any reviews not seen before. Throws <see cref="GoogleApiException"/> on Google errors.</summary>
    public static async Task<GoogleReviewSnapshot> RefreshAsync(IServiceProvider sp, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var engage = sp.GetRequiredService<EngageSettings>();
        var marketing = sp.GetRequiredService<MarketingSettings>();
        var summary = await sp.GetRequiredService<ReviewsClient>().FetchAsync(marketing.PlacesApiKey!, engage.GooglePlaceId!, ct);
        var json = JsonSerializer.Serialize(summary.Reviews, MarketingJobs.JsonOptions);
        var snapshot = new GoogleReviewSnapshot
        {
            PlaceId = engage.GooglePlaceId!, Rating = summary.Rating, ReviewCount = summary.ReviewCount,
            ReviewsJson = json.Length > 50000 ? "[]" : json, CheckedUtc = now,
        };
        // History is kept (daily snapshots for the trend, each review once); ReviewHistory prunes old snapshots.
        db.Set<GoogleReviewSnapshot>().Add(snapshot);
        await ReviewHistory.RecordAsync(db, engage.GooglePlaceId!, summary.Reviews, now, ct);
        await db.SaveChangesAsync(ct);
        return snapshot;
    }

    public static IReadOnlyList<GoogleReview> Reviews(GoogleReviewSnapshot s)
    {
        try { return JsonSerializer.Deserialize<List<GoogleReview>>(s.ReviewsJson, MarketingJobs.JsonOptions) ?? []; }
        catch (JsonException) { return []; }
    }
}
