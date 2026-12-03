namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// "Test connection" for Google and Google Ads: one small, read-only call to each connected service, reporting what
/// answered. Nothing is written to Google.
/// </summary>
public static class GoogleConnectionTest
{
    public static async Task<(bool Ok, string Message)> GoogleAsync(MarketingSettings s, PlacesClient places,
        GoogleReportsClient reports, DateTime now, CancellationToken ct)
    {
        var results = new List<(bool Ok, string Text)>();
        if (s.PlacesApiKey is not null)
            results.Add(await Try("Places", async () =>
            {
                var r = await places.SearchAsync(s, "physiotherapy Sydney", null, null, null, null, ct);
                return "answered";
            }));
        if (s.HasGoogleCredentials)
        {
            var end = DateOnly.FromDateTime(now).AddDays(-3);
            results.Add(await Try("Search Console", async () =>
            {
                var rows = await reports.SearchAnalyticsAsync(s, "query", end.AddDays(-6), end, 1, ct);
                return $"answered for {s.SearchConsoleSite}" + (rows.Count == 0 ? " (no rows for the last week)" : "");
            }));
            if (s.Ga4PropertyId is not null)
                results.Add(await Try("Analytics", async () =>
                {
                    await reports.Ga4ByAsync(s, "sessionDefaultChannelGroup", 7, ct);
                    return $"answered for property {s.Ga4PropertyId}";
                }));
        }
        if (results.Count == 0)
            return (false, "Not connected. Add a Places API key, or a service account or OAuth credentials for Search Console and Analytics.");
        return (results.All(r => r.Ok), string.Join(" ", results.Select(r => r.Text)));
    }

    public static async Task<(bool Ok, string Message)> AdsAsync(MarketingSettings s, GoogleReportsClient reports, DateTime now,
        CancellationToken ct)
    {
        if (!s.Ads.Connected) return (false, s.Ads.Message);
        var day = DateOnly.FromDateTime(now).AddDays(-1);
        var r = await Try("Google Ads", async () =>
        {
            var rows = await reports.AdsCampaignsAsync(s, day, day, ct);
            return $"answered for customer {s.AdsCustomerId}: {rows.Count} campaign{(rows.Count == 1 ? "" : "s")} with data yesterday";
        });
        return (r.Ok, r.Text);
    }

    private static async Task<(bool Ok, string Text)> Try(string name, Func<Task<string>> call)
    {
        try { return (true, $"{name}: {await call()}."); }
        catch (NotConnectedException e) { return (false, $"{name}: {e.Message}"); }
        catch (GoogleApiException e) { return (false, $"{name} refused: {e.Message}"); }
        catch (HttpRequestException) { return (false, $"{name}: couldn't reach Google."); }
        catch (TaskCanceledException) { return (false, $"{name}: Google took too long to answer."); }
    }
}
