using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Paid ads: Google Ads recommendations (wasted search terms, negatives, budget shifts by cost per lead or customer) and
// the changes that act on them. Nothing changes in Google Ads until a person approves it (or, on autopilot, negative
// keywords within the daily limit). Every change keeps its before and after values and is audited. The ads emergency
// stop blocks all of it; budget increases must keep the account inside the monthly ad budget cap.

public static class AdChangeKinds
{
    public const string NegativeKeyword = "negative-keyword";
    public const string Budget = "budget";
    public const string Pause = "pause";
    public static readonly string[] All = [NegativeKeyword, Budget, Pause];

    public static string Label(string kind) => kind switch
    {
        NegativeKeyword => "Add negative keyword", Budget => "Change daily budget", Pause => "Pause campaign", _ => kind,
    };
}

public static class AdChangeStatuses
{
    public const string Proposed = "proposed";
    public const string Applied = "applied";
    public const string Failed = "failed";
    public const string Rejected = "rejected";
    public static readonly string[] All = [Proposed, Applied, Failed, Rejected];
}

public static class AdChangeOrigins
{
    public const string Recommendation = "recommendation";
    public const string Manual = "manual";
}

/// <summary>Ads settings (one row, Id 1): the monthly budget cap and the thresholds the recommendations use.</summary>
public sealed class AdsSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;

    /// <summary>A$ a month across Google Ads campaign budgets. Budget increases that would go over it are refused.</summary>
    public decimal? MonthlyBudgetCap { get; set; }

    /// <summary>A search term must cost at least this (A$) with no conversions before a negative is suggested.</summary>
    public decimal MinWastedSpend { get; set; } = 20m;

    /// <summary>And have at least this many clicks.</summary>
    public int MinWastedClicks { get; set; } = 3;

    /// <summary>On autopilot, at most this many negatives are added a day.</summary>
    public int AutopilotNegativesPerDay { get; set; } = 5;

    public int LookbackDays { get; set; } = 30;

    public DateTime? RefreshedUtc { get; set; }
    public string? RefreshError { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

/// <summary>One change to Google Ads: proposed, then applied (or failed or rejected). Before and after are kept.</summary>
public sealed class AdChange
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Platform { get; set; } = AdPlatforms.GoogleAds;

    /// <summary>One of <see cref="AdChangeKinds"/>.</summary>
    public string Kind { get; set; } = AdChangeKinds.NegativeKeyword;

    /// <summary>The Google Ads campaign id (digits).</summary>
    public string CampaignId { get; set; } = "";
    public string CampaignName { get; set; } = "";

    /// <summary>The search term (negatives) or the campaign budget's resource name (budgets).</summary>
    public string? Target { get; set; }

    /// <summary>Daily budget A$ (budgets), status (pauses) or "none" (negatives) before the change.</summary>
    public string? Before { get; set; }

    /// <summary>The new daily budget, PAUSED, or the negative keyword and match type.</summary>
    public string After { get; set; } = "";

    /// <summary>Change in daily budget (A$), for the cap. Negative for decreases.</summary>
    public decimal? DailyDelta { get; set; }

    public string Reason { get; set; } = "";
    public string? Evidence { get; set; }

    /// <summary>Estimated A$ a month saved (negatives, pauses) or added (budget increases). An estimate.</summary>
    public decimal? MonthlyEffect { get; set; }

    public string Status { get; set; } = AdChangeStatuses.Proposed;
    public string Origin { get; set; } = AdChangeOrigins.Recommendation;

    /// <summary>Dedupes recommendations, e.g. "neg:123:free practice software".</summary>
    public string? SourceKey { get; set; }

    public string ProposedBy { get; set; } = "";
    public DateTime ProposedUtc { get; set; }
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime? AppliedUtc { get; set; }

    /// <summary>What Google returned (the new criterion's resource name), or why it failed.</summary>
    public string? Result { get; set; }
    public string? Error { get; set; }
}

public sealed class AdsSettingsConfiguration : IEntityTypeConfiguration<AdsSettings>
{
    public void Configure(EntityTypeBuilder<AdsSettings> e)
    {
        e.ToTable("MarketingAdsSettings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.MonthlyBudgetCap).HasPrecision(14, 2);
        e.Property(x => x.MinWastedSpend).HasPrecision(14, 2);
        e.Property(x => x.RefreshError).HasMaxLength(1000);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class AdChangeConfiguration : IEntityTypeConfiguration<AdChange>
{
    public void Configure(EntityTypeBuilder<AdChange> e)
    {
        e.ToTable("MarketingAdChanges");
        e.HasKey(x => x.Id);
        e.Property(x => x.Platform).HasMaxLength(20).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        e.Property(x => x.CampaignId).HasMaxLength(30).IsRequired();
        e.Property(x => x.CampaignName).HasMaxLength(300).IsRequired();
        e.Property(x => x.Target).HasMaxLength(300);
        e.Property(x => x.Before).HasMaxLength(300);
        e.Property(x => x.After).HasMaxLength(300).IsRequired();
        e.Property(x => x.DailyDelta).HasPrecision(14, 2);
        e.Property(x => x.MonthlyEffect).HasPrecision(14, 2);
        e.Property(x => x.Reason).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Evidence).HasMaxLength(2000);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Origin).HasMaxLength(20).IsRequired();
        e.Property(x => x.SourceKey).HasMaxLength(400);
        e.Property(x => x.ProposedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.DecidedBy).HasMaxLength(200);
        e.Property(x => x.Result).HasMaxLength(500);
        e.Property(x => x.Error).HasMaxLength(1000);
        e.HasIndex(x => new { x.Status, x.ProposedUtc });
        e.HasIndex(x => x.SourceKey);
    }
}

// ---------- Google Ads reads and mutates ----------

public sealed record AdsSearchTerm(string CampaignId, string CampaignName, string Term, decimal Cost, long Clicks, double Conversions);

public sealed record AdsCampaignBudget(string CampaignId, string CampaignName, string Status, string? BudgetResource,
    decimal DailyBudget, bool SharedBudget);

/// <summary>Google Ads REST calls for the ads manager: search terms, budgets, and the three mutates.</summary>
public sealed class GoogleAdsManager(IHttpClientFactory http, GoogleAuth auth)
{
    private static string Customer(MarketingSettings s) => $"{GoogleReportsClient.AdsBase}{s.AdsApiVersion}/customers/{s.AdsCustomerId}";

    /// <summary>Search terms that cost money with no conversions in the period, summed over ad groups.</summary>
    public async Task<List<AdsSearchTerm>> WastedSearchTermsAsync(MarketingSettings s, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var rows = await SearchAsync(s,
            "SELECT search_term_view.search_term, campaign.id, campaign.name, metrics.cost_micros, metrics.clicks, " +
            "metrics.conversions FROM search_term_view " +
            $"WHERE segments.date BETWEEN '{start:yyyy-MM-dd}' AND '{end:yyyy-MM-dd}' " +
            "AND metrics.cost_micros > 0 AND metrics.conversions = 0 ORDER BY metrics.cost_micros DESC LIMIT 500", ct);
        return rows.Select(r =>
            {
                var c = r.GetProperty("campaign");
                var m = r.TryGetProperty("metrics", out var mm) ? mm : default;
                var term = r.TryGetProperty("searchTermView", out var v) && v.TryGetProperty("searchTerm", out var t) ? t.GetString() ?? "" : "";
                return new AdsSearchTerm(Str(c, "id"), Str(c, "name"), term.Trim(), Long(m, "costMicros") / 1_000_000m,
                    Long(m, "clicks"), Dbl(m, "conversions"));
            })
            .Where(t => t.Term.Length > 0 && t.Conversions == 0)
            .GroupBy(t => (t.CampaignId, Term: t.Term.ToLowerInvariant()))
            .Select(g => new AdsSearchTerm(g.Key.CampaignId, g.First().CampaignName, g.First().Term, Math.Round(g.Sum(x => x.Cost), 2),
                g.Sum(x => x.Clicks), 0))
            .OrderByDescending(t => t.Cost).ToList();
    }

    /// <summary>Enabled and paused campaigns with their daily budgets.</summary>
    public async Task<List<AdsCampaignBudget>> BudgetsAsync(MarketingSettings s, CancellationToken ct)
    {
        var rows = await SearchAsync(s,
            "SELECT campaign.id, campaign.name, campaign.status, campaign_budget.resource_name, " +
            "campaign_budget.amount_micros, campaign_budget.explicitly_shared FROM campaign " +
            "WHERE campaign.status IN ('ENABLED', 'PAUSED')", ct);
        return rows.Select(r =>
        {
            var c = r.GetProperty("campaign");
            var b = r.TryGetProperty("campaignBudget", out var bb) ? bb : default;
            return new AdsCampaignBudget(Str(c, "id"), Str(c, "name"), Str(c, "status"),
                b.ValueKind == JsonValueKind.Object && b.TryGetProperty("resourceName", out var rn) ? rn.GetString() : null,
                Math.Round(Long(b, "amountMicros") / 1_000_000m, 2),
                b.ValueKind == JsonValueKind.Object && b.TryGetProperty("explicitlyShared", out var sh) && sh.ValueKind == JsonValueKind.True);
        }).ToList();
    }

    /// <summary>Adds an exact-match negative keyword to a campaign. Returns the new criterion's resource name.</summary>
    public Task<string?> AddNegativeAsync(MarketingSettings s, string campaignId, string term, CancellationToken ct) =>
        MutateAsync(s, "campaignCriteria", new JsonObject
        {
            ["create"] = new JsonObject
            {
                ["campaign"] = $"customers/{s.AdsCustomerId}/campaigns/{campaignId}",
                ["negative"] = true,
                ["keyword"] = new JsonObject { ["text"] = term, ["matchType"] = "EXACT" },
            },
        }, ct);

    public Task<string?> SetBudgetAsync(MarketingSettings s, string budgetResource, decimal daily, CancellationToken ct) =>
        MutateAsync(s, "campaignBudgets", new JsonObject
        {
            ["update"] = new JsonObject
            {
                ["resourceName"] = budgetResource,
                ["amountMicros"] = ((long)Math.Round(daily * 1_000_000m)).ToString(CultureInfo.InvariantCulture),
            },
            ["updateMask"] = "amountMicros",
        }, ct);

    public Task<string?> PauseAsync(MarketingSettings s, string campaignId, CancellationToken ct) =>
        MutateAsync(s, "campaigns", new JsonObject
        {
            ["update"] = new JsonObject
            {
                ["resourceName"] = $"customers/{s.AdsCustomerId}/campaigns/{campaignId}",
                ["status"] = "PAUSED",
            },
            ["updateMask"] = "status",
        }, ct);

    /// <summary>
    /// Reports one ad click that became a trial or a paying practice (offline click conversion). Returns null when Google took
    /// it, or Google's partial-failure message.
    /// </summary>
    public async Task<string?> UploadClickConversionAsync(MarketingSettings s, string conversionActionId, string gclid, DateTime atUtc,
        decimal? valueDollars, string orderId, CancellationToken ct)
    {
        if (!s.Ads.Connected) throw new NotConnectedException(s.Ads);
        var token = await auth.AdsTokenAsync(s, ct);
        var conversion = new JsonObject
        {
            ["gclid"] = gclid,
            ["conversionAction"] = $"customers/{s.AdsCustomerId}/conversionActions/{conversionActionId}",
            ["conversionDateTime"] = atUtc.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "+00:00",
            ["orderId"] = orderId,
        };
        if (valueDollars is { } v)
        {
            conversion["conversionValue"] = (double)v;
            conversion["currencyCode"] = "AUD";
        }
        var text = await PostAsync(s, $"{Customer(s)}:uploadClickConversions", token,
            new JsonObject { ["conversions"] = new JsonArray(conversion), ["partialFailure"] = true }, ct);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.TryGetProperty("partialFailureError", out var err) && err.ValueKind == JsonValueKind.Object &&
               err.TryGetProperty("message", out var m) ? m.GetString() : null;
    }

    private async Task<string?> MutateAsync(MarketingSettings s, string service, JsonObject operation, CancellationToken ct)
    {
        if (!s.Ads.Connected) throw new NotConnectedException(s.Ads);
        var token = await auth.AdsTokenAsync(s, ct);
        var text = await PostAsync(s, $"{Customer(s)}/{service}:mutate", token,
            new JsonObject { ["operations"] = new JsonArray(operation) }, ct);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array &&
               results.GetArrayLength() > 0 && results[0].TryGetProperty("resourceName", out var rn)
            ? rn.GetString() : null;
    }

    private async Task<List<JsonElement>> SearchAsync(MarketingSettings s, string query, CancellationToken ct)
    {
        if (!s.Ads.Connected) throw new NotConnectedException(s.Ads);
        var token = await auth.AdsTokenAsync(s, ct);
        var all = new List<JsonElement>();
        string? pageToken = null;
        var pages = 0;
        do
        {
            var body = new JsonObject { ["query"] = query };
            if (pageToken is not null) body["pageToken"] = pageToken;
            using var doc = JsonDocument.Parse(await PostAsync(s, $"{Customer(s)}/googleAds:search", token, body, ct));
            if (doc.RootElement.TryGetProperty("results", out var results))
                all.AddRange(results.EnumerateArray().Select(r => r.Clone()));
            pageToken = doc.RootElement.TryGetProperty("nextPageToken", out var t) ? t.GetString() : null;
        } while (!string.IsNullOrEmpty(pageToken) && ++pages < 20);
        return all;
    }

    private async Task<string> PostAsync(MarketingSettings s, string url, string token, JsonObject body, CancellationToken ct)
    {
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Add("developer-token", s.AdsDeveloperToken!);
        if (s.AdsLoginCustomerId is { } login) request.Headers.Add("login-customer-id", login);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google Ads answered {(int)response.StatusCode}. {PlacesClient.GoogleError(text)}".Trim());
        return text;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ToString() : "";

    internal static long Long(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return 0;
        return v.ValueKind == JsonValueKind.Number ? v.GetInt64()
            : long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0;
    }

    private static double Dbl(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}

// ---------- Rules ----------

/// <summary>A campaign's results for the budget rules: spend, leads and customers it brought (from attribution when linked).</summary>
public sealed record AdsCampaignResult(string CampaignId, string CampaignName, decimal Spend, decimal Leads, int Customers,
    string LeadSource, AdsCampaignBudget? Budget);

public sealed record AdsBudgetSuggestion(string CampaignId, string CampaignName, string Kind, decimal? NewDaily, decimal? DailyDelta,
    string Reason, string Evidence, decimal? MonthlyEffect);

public static class AdsRules
{
    /// <summary>Days in an average month, for daily budget x month.</summary>
    public const decimal DaysPerMonth = 30.4m;

    /// <summary>Budget changes are this share of the current budget (20%).</summary>
    public const decimal Step = 0.2m;

    /// <summary>A campaign needs this much spend in the period before budget rules look at it.</summary>
    public const decimal MinSpendForBudget = 100m;

    /// <summary>Why a change to daily budgets would break the monthly cap, or null when it's fine. Decreases are always fine.</summary>
    public static string? CapProblem(decimal? cap, decimal currentDailyTotal, decimal dailyDelta)
    {
        if (dailyDelta <= 0) return null;
        if (cap is not > 0) return "Set a monthly ad budget cap before increasing budgets.";
        var after = (currentDailyTotal + dailyDelta) * DaysPerMonth;
        return after > cap
            ? $"This would take Google Ads budgets to about ${after:N0} a month, over the ${cap:N0} cap."
            : null;
    }

    public static decimal Monthly(decimal daily) => Math.Round(daily * DaysPerMonth, 2);

    /// <summary>
    /// Budget suggestions from cost per lead (or per customer when two or more came in): campaigns well under the
    /// account's average get 20% more, those well over it 20% less, and campaigns with real spend and no leads or
    /// conversions at all are suggested for pausing. Suggestions only: a person decides.
    /// </summary>
    public static List<AdsBudgetSuggestion> Budgets(IReadOnlyList<AdsCampaignResult> campaigns)
    {
        var list = new List<AdsBudgetSuggestion>();
        var measured = campaigns.Where(c => c.Spend >= MinSpendForBudget).ToList();
        var leads = measured.Sum(c => c.Leads);
        var spend = measured.Sum(c => c.Spend);
        decimal? accountCpl = leads > 0 ? spend / leads : null;
        var customers = measured.Sum(c => c.Customers);
        decimal? accountCac = customers >= 2 ? spend / customers : null;

        foreach (var c in measured)
        {
            var budget = c.Budget;
            if (c.Leads == 0 && c.Customers == 0)
            {
                if (budget is null || budget.Status != "ENABLED") continue;
                list.Add(new(c.CampaignId, c.CampaignName, AdChangeKinds.Pause, null, -budget.DailyBudget,
                    $"${c.Spend:N0} spent with no leads or conversions. Pause it, or fix the targeting or landing page first.",
                    $"${c.Spend:N0} spend, 0 leads ({c.LeadSource}).", Monthly(budget.DailyBudget)));
                continue;
            }
            if (budget is not { BudgetResource: not null, SharedBudget: false } || budget.Status != "ENABLED" || budget.DailyBudget <= 0) continue;
            // Customers are the better measure once there are a few; otherwise cost per lead.
            var useCac = accountCac is not null && c.Customers > 0;
            var own = useCac ? c.Spend / c.Customers : c.Leads > 0 ? c.Spend / c.Leads : (decimal?)null;
            var average = useCac ? accountCac : accountCpl;
            if (own is null || average is not > 0) continue;
            var measure = useCac ? "cost per customer" : "cost per lead";
            var ratio = own.Value / average.Value;
            var evidence = $"{measure}: ${own:N0} against ${average:N0} across campaigns; ${c.Spend:N0} spend, " +
                           $"{c.Leads:0.#} leads, {c.Customers} customers ({c.LeadSource}).";
            if (ratio <= 0.75m && c.Leads >= 3)
            {
                var next = Math.Round(budget.DailyBudget * (1 + Step), 2);
                list.Add(new(c.CampaignId, c.CampaignName, AdChangeKinds.Budget, next, next - budget.DailyBudget,
                    $"Its {measure} is {Math.Round((1 - ratio) * 100):0}% below average: a 20% bigger budget should bring more at a good price.",
                    evidence, Monthly(next - budget.DailyBudget)));
            }
            else if (ratio >= 1.5m)
            {
                var next = Math.Round(budget.DailyBudget * (1 - Step), 2);
                list.Add(new(c.CampaignId, c.CampaignName, AdChangeKinds.Budget, next, next - budget.DailyBudget,
                    $"Its {measure} is {Math.Round((ratio - 1) * 100):0}% above average: trim the budget by 20% and move it to cheaper campaigns.",
                    evidence, Monthly(budget.DailyBudget - next)));
            }
        }
        return list;
    }

    /// <summary>Search terms worth a negative keyword: real cost, enough clicks, no conversions.</summary>
    public static List<AdsSearchTerm> Wasted(IEnumerable<AdsSearchTerm> terms, AdsSettings s) =>
        terms.Where(t => t.Conversions == 0 && t.Cost >= s.MinWastedSpend && t.Clicks >= s.MinWastedClicks && t.Term.Length <= 80)
            .OrderByDescending(t => t.Cost).Take(50).ToList();
}

// ---------- The manager ----------

public sealed record AdsApplyResult(bool Applied, string Message);

public static class AdsManager
{
    public const string AuditAction = "marketing.ads";
    public const string Autopilot = "Ads autopilot";

    public static async Task<AdsSettings> LoadAsync(BackOfficeDbContext db, CancellationToken ct) =>
        await db.Set<AdsSettings>().FirstOrDefaultAsync(x => x.Id == AdsSettings.SingletonId, ct) ?? new AdsSettings();

    /// <summary>
    /// Pulls search terms and budgets from Google Ads, and campaign results from attribution, then records new proposed
    /// changes. On autopilot, applies proposed negatives up to the daily limit. Returns how many were proposed.
    /// </summary>
    public static async Task<(int Proposed, int AutoApplied)> RefreshAsync(BackOfficeDbContext db, GoogleAdsManager ads,
        GoogleReportsClient reports, MarketingSettings settings, AuditLog audit, DateTime now, CancellationToken ct)
    {
        var s = await db.Set<AdsSettings>().FirstOrDefaultAsync(x => x.Id == AdsSettings.SingletonId, ct);
        if (s is null) db.Set<AdsSettings>().Add(s = new AdsSettings());
        var end = DateOnly.FromDateTime(now).AddDays(-1);
        var start = end.AddDays(-(Math.Clamp(s.LookbackDays, 7, 90) - 1));

        var terms = await ads.WastedSearchTermsAsync(settings, start, end, ct);
        var budgets = await ads.BudgetsAsync(settings, ct);
        var performance = await reports.AdsCampaignsAsync(settings, start, end, ct);
        var attribution = await MarketingEndpoints.BuildAttributionAsync(start, end, AttributionRules.FirstTouch, db, now, ct);
        var links = await db.Set<AdCampaignLink>().AsNoTracking().Where(l => l.Platform == AdPlatforms.GoogleAds).ToListAsync(ct);

        var results = performance.Select(p =>
        {
            var link = links.FirstOrDefault(l => string.Equals(l.AdCampaign, p.Name, StringComparison.OrdinalIgnoreCase));
            var row = link is null ? null : attribution.Campaigns.FirstOrDefault(c => c.CampaignId == link.CampaignId);
            return row is not null
                ? new AdsCampaignResult(p.Id, p.Name, p.Cost, row.Leads, row.Customers, "Back Office attribution",
                    budgets.FirstOrDefault(b => b.CampaignId == p.Id))
                : new AdsCampaignResult(p.Id, p.Name, p.Cost, (decimal)p.Conversions, 0, "Google Ads conversions",
                    budgets.FirstOrDefault(b => b.CampaignId == p.Id));
        }).ToList();

        var known = (await db.Set<AdChange>().AsNoTracking().Where(c => c.SourceKey != null &&
                (c.Status == AdChangeStatuses.Proposed || c.Status == AdChangeStatuses.Applied ||
                 (c.Status == AdChangeStatuses.Rejected && c.DecidedUtc > now.AddDays(-90))))
            .Select(c => c.SourceKey!).ToListAsync(ct)).ToHashSet();
        var proposed = new List<AdChange>();
        foreach (var t in AdsRules.Wasted(terms, s))
        {
            var key = $"neg:{t.CampaignId}:{t.Term.ToLowerInvariant()}";
            if (!known.Add(key)) continue;
            proposed.Add(new AdChange
            {
                Kind = AdChangeKinds.NegativeKeyword, CampaignId = t.CampaignId, CampaignName = Cut(t.CampaignName, 300),
                Target = Cut(t.Term, 300), Before = "none", After = Cut($"[{t.Term}] exact", 300),
                Reason = $"“{t.Term}” cost ${t.Cost:N2} over {t.Clicks} clicks with no conversions. A negative keyword stops paying for it.",
                Evidence = $"Search terms report {start:d MMM} to {end:d MMM}: ${t.Cost:N2}, {t.Clicks} clicks, 0 conversions.",
                MonthlyEffect = Math.Round(t.Cost / ((end.DayNumber - start.DayNumber) + 1) * AdsRules.DaysPerMonth, 2),
                SourceKey = key, ProposedBy = "Recommendations", ProposedUtc = now,
            });
        }
        var month = $"{now:yyyy-MM}";
        foreach (var b in AdsRules.Budgets(results))
        {
            var key = b.Kind == AdChangeKinds.Pause ? $"pause:{b.CampaignId}:{month}" : $"budget:{b.CampaignId}:{month}";
            if (!known.Add(key)) continue;
            var budget = budgets.First(x => x.CampaignId == b.CampaignId);
            proposed.Add(new AdChange
            {
                Kind = b.Kind, CampaignId = b.CampaignId, CampaignName = Cut(b.CampaignName, 300),
                Target = b.Kind == AdChangeKinds.Budget ? budget.BudgetResource : null,
                Before = b.Kind == AdChangeKinds.Pause ? budget.Status : budget.DailyBudget.ToString("0.00", CultureInfo.InvariantCulture),
                After = b.Kind == AdChangeKinds.Pause ? "PAUSED" : b.NewDaily!.Value.ToString("0.00", CultureInfo.InvariantCulture),
                DailyDelta = b.DailyDelta, Reason = Cut(b.Reason, 1000), Evidence = b.Evidence, MonthlyEffect = b.MonthlyEffect,
                SourceKey = key, ProposedBy = "Recommendations", ProposedUtc = now,
            });
        }
        db.Set<AdChange>().AddRange(proposed);
        s.RefreshedUtc = now;
        s.RefreshError = null;
        await db.SaveChangesAsync(ct);

        var auto = 0;
        if (await Automation.ModeAsync(db, AutomationActivities.Ads, ct) == AutomationModes.Autopilot &&
            await Automation.StoppedAsync(db, AutomationStops.Ads, ct) is null)
        {
            var today = now.Date;
            var doneToday = await db.Set<AdChange>().CountAsync(c => c.Kind == AdChangeKinds.NegativeKeyword &&
                c.Status == AdChangeStatuses.Applied && c.DecidedBy == Autopilot && c.AppliedUtc >= today, ct);
            var room = Math.Max(0, s.AutopilotNegativesPerDay - doneToday);
            var queue = await db.Set<AdChange>().Where(c => c.Kind == AdChangeKinds.NegativeKeyword &&
                    c.Status == AdChangeStatuses.Proposed && c.Origin == AdChangeOrigins.Recommendation)
                .OrderByDescending(c => c.MonthlyEffect).Take(room).ToListAsync(ct);
            foreach (var c in queue)
                if ((await ApplyAsync(db, ads, settings, audit, c, Autopilot, true, now, ct)).Applied) auto++;
        }
        return (proposed.Count, auto);
    }

    /// <summary>
    /// Applies one proposed change in Google Ads, after every check: the ads stop, the mode (advisory changes nothing),
    /// the live before-value, shared budgets and the monthly cap. Records the outcome and audits it.
    /// </summary>
    public static async Task<AdsApplyResult> ApplyAsync(BackOfficeDbContext db, GoogleAdsManager ads, MarketingSettings settings,
        AuditLog audit, AdChange c, string by, bool autopilot, DateTime now, CancellationToken ct)
    {
        if (c.Status != AdChangeStatuses.Proposed && c.Status != AdChangeStatuses.Failed)
            return new(false, "This change has already been decided.");
        if (await Automation.StoppedAsync(db, AutomationStops.Ads, ct) is { } stopped) return new(false, stopped);
        var mode = await Automation.ModeAsync(db, AutomationActivities.Ads, ct);
        if (mode == AutomationModes.Advisory)
            return new(false, "Ad changes are set to advisory in Command centre → Automation, so nothing is changed in Google Ads.");
        if (autopilot && (mode != AutomationModes.Autopilot || c.Kind != AdChangeKinds.NegativeKeyword))
            return new(false, "Only negative keywords are applied on autopilot.");
        if (!settings.Ads.Connected) return new(false, settings.Ads.Message);

        var s = await LoadAsync(db, ct);
        string? result;
        try
        {
            switch (c.Kind)
            {
                case AdChangeKinds.NegativeKeyword:
                    if (c.Target is not { Length: > 0 } term) return new(false, "There's no search term to add.");
                    result = await ads.AddNegativeAsync(settings, c.CampaignId, term, ct);
                    break;
                case AdChangeKinds.Budget:
                {
                    var budgets = await ads.BudgetsAsync(settings, ct);
                    var live = budgets.FirstOrDefault(b => b.CampaignId == c.CampaignId);
                    if (live?.BudgetResource is null) return new(false, "Google Ads no longer has this campaign's budget.");
                    if (live.SharedBudget)
                        return new(false, "This campaign uses a shared budget; change it in Google Ads so the other campaigns are considered.");
                    if (!decimal.TryParse(c.After, NumberStyles.Number, CultureInfo.InvariantCulture, out var next) || next <= 0)
                        return new(false, "The new budget isn't a valid amount.");
                    var delta = next - live.DailyBudget;
                    var current = budgets.Where(b => b.Status == "ENABLED" && b.BudgetResource is not null)
                        .GroupBy(b => b.BudgetResource).Sum(g => g.First().DailyBudget);
                    if (AdsRules.CapProblem(s.MonthlyBudgetCap, current, delta) is { } capped) return new(false, capped);
                    c.Before = live.DailyBudget.ToString("0.00", CultureInfo.InvariantCulture);
                    c.DailyDelta = delta;
                    c.Target = live.BudgetResource;
                    result = await ads.SetBudgetAsync(settings, live.BudgetResource, next, ct);
                    break;
                }
                case AdChangeKinds.Pause:
                {
                    var live = (await ads.BudgetsAsync(settings, ct)).FirstOrDefault(b => b.CampaignId == c.CampaignId);
                    if (live is null) return new(false, "Google Ads no longer has this campaign.");
                    if (live.Status == "PAUSED") return new(false, "This campaign is already paused.");
                    c.Before = live.Status;
                    result = await ads.PauseAsync(settings, c.CampaignId, ct);
                    break;
                }
                default:
                    return new(false, "Unknown change.");
            }
        }
        catch (Exception e) when (e is GoogleApiException or HttpRequestException or TaskCanceledException or NotConnectedException)
        {
            var message = e switch
            {
                GoogleApiException or NotConnectedException => e.Message,
                HttpRequestException => "Couldn't reach Google Ads.",
                _ => "Google Ads took too long to answer.",
            };
            c.Status = AdChangeStatuses.Failed;
            c.Error = Cut(message, 1000);
            c.DecidedBy = by;
            c.DecidedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteAsync(autopilot ? "system" : AuditActorTypes.Staff, null, by, AuditAction,
                $"ad change {c.Id}", AuditStatus.Failure, Cut($"{AdChangeKinds.Label(c.Kind)} on {c.CampaignName}: {message}", 1000));
            return new(false, message);
        }
        c.Status = AdChangeStatuses.Applied;
        c.Result = result is null ? null : Cut(result, 500);
        c.Error = null;
        c.DecidedBy = by;
        c.DecidedUtc = now;
        c.AppliedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(autopilot ? "system" : AuditActorTypes.Staff, null, by, AuditAction, $"ad change {c.Id}",
            AuditStatus.Success, Cut($"{AdChangeKinds.Label(c.Kind)} on {c.CampaignName}: {c.Before ?? "-"} → {c.After}", 1000));
        return new(true, $"{AdChangeKinds.Label(c.Kind)} applied in Google Ads.");
    }

    /// <summary>Daily: refresh recommendations when Google Ads is connected, and pull spend from connected ad APIs.</summary>
    public static async Task DailyAsync(IServiceProvider sp, DateTime now, CancellationToken ct)
    {
        var db = sp.GetRequiredService<BackOfficeDbContext>();
        var settings = sp.GetRequiredService<MarketingSettings>();
        if (settings.Ads.Connected)
        {
            try
            {
                await RefreshAsync(db, sp.GetRequiredService<GoogleAdsManager>(), sp.GetRequiredService<GoogleReportsClient>(),
                    settings, sp.GetRequiredService<AuditLog>(), now, ct);
            }
            catch (Exception e) when (e is GoogleApiException or HttpRequestException or TaskCanceledException or NotConnectedException)
            {
                var s = await db.Set<AdsSettings>().FirstOrDefaultAsync(x => x.Id == AdsSettings.SingletonId, ct);
                if (s is null) db.Set<AdsSettings>().Add(s = new AdsSettings());
                s.RefreshError = Cut(e is GoogleApiException or NotConnectedException ? e.Message : "Couldn't reach Google Ads.", 1000);
                await db.SaveChangesAsync(ct);
            }
        }
        var spend = sp.GetRequiredService<AdSpendApis>();
        var config = sp.GetRequiredService<IConfiguration>();
        var end = DateOnly.FromDateTime(now).AddDays(-1);
        foreach (var platform in AdSpendApis.Platforms)
        {
            if (!AdSpendApis.Configured(platform, config)) continue;
            try { await spend.SyncAsync(db, platform, config, end.AddDays(-6), end, AdSpendApis.ScheduledBy, now, ct); }
            catch (AdSpendApiException) { /* shown on the next manual sync; the CSV import still works */ }
        }
    }

    /// <summary>Command-centre recommendations: proposed changes waiting for a person, biggest effect first.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var open = await db.Set<AdChange>().AsNoTracking().Where(c => c.Status == AdChangeStatuses.Proposed)
            .OrderByDescending(c => c.MonthlyEffect).Take(20).ToListAsync(ct);
        return open.Select(c => new RecommendationCandidate(AdsSources.AdChange, $"ad-change:{c.Id}", "ads",
                c.Kind switch
                {
                    AdChangeKinds.NegativeKeyword => $"Add “{c.Target}” as a negative keyword in {c.CampaignName}",
                    AdChangeKinds.Budget => $"Change {c.CampaignName}'s daily budget from ${c.Before} to ${c.After}",
                    _ => $"Pause {c.CampaignName}",
                },
                c.Reason, (c.Evidence ?? "") + (c.MonthlyEffect is { } m ? $" About ${m:N0} a month (estimate)." : ""),
                c.Kind == AdChangeKinds.Pause || c.MonthlyEffect >= 100 ? RecommendationImpacts.High : RecommendationImpacts.Medium,
                "none", c.Kind == AdChangeKinds.NegativeKeyword, true, "#/marketing/ad-changes",
                Urgency: c.MonthlyEffect >= 100 ? 2 : 1))
            .ToList();
    }

    internal static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

public static class AdsSources
{
    public const string AdChange = "ad-change";
    public const string AbWinner = "ab-winner";
    public const string BudgetShift = "budget-shift";
}

// ---------- Endpoints ----------

public sealed record AdsSettingsRequest(decimal? MonthlyBudgetCap, decimal? MinWastedSpend, int? MinWastedClicks,
    int? AutopilotNegativesPerDay, int? LookbackDays, bool? ClearCap);

public sealed record AdChangeRequest(string? Kind, string? CampaignId, string? CampaignName, string? SearchTerm,
    decimal? DailyBudget, string? Reason);

public static partial class MarketingEndpoints
{
    private static void MapAdsManagerEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/ads/manager", AdsManagerView);
        manage.MapPut("/ads/settings", PutAdsSettings);
        manage.MapPost("/ads/refresh", RefreshAds);
        manage.MapPost("/ads/changes", ProposeAdChange);
        manage.MapPost("/ads/changes/{id:guid}/approve", ApproveAdChange);
        manage.MapPost("/ads/changes/{id:guid}/reject", RejectAdChange);
        manage.MapPost("/ads/spend/{platform}/sync", SyncAdSpend);
    }

    private static async Task<IResult> AdsManagerView(string? status, ClaimsPrincipal user, BackOfficeDbContext db,
        MarketingSettings settings, IConfiguration config, CancellationToken ct)
    {
        var s = await AdsManager.LoadAsync(db, ct);
        var automation = await Automation.LoadAsync(db, ct);
        var q = db.Set<AdChange>().AsNoTracking();
        q = Clean(status, 20) is { } st && AdChangeStatuses.All.Contains(st) ? q.Where(c => c.Status == st) : q;
        var changes = await q.OrderByDescending(c => c.Status == AdChangeStatuses.Proposed).ThenByDescending(c => c.ProposedUtc)
            .Take(200).ToListAsync(ct);
        return Results.Ok(new
        {
            connected = settings.Ads.Connected, connection = settings.Ads.Message,
            mode = automation.ModeOf(AutomationActivities.Ads),
            stopped = automation.Stopped(AutomationStops.Ads), stopReason = automation.StopReason,
            canManage = CanManage(user),
            settings = new
            {
                s.MonthlyBudgetCap, s.MinWastedSpend, s.MinWastedClicks, s.AutopilotNegativesPerDay, s.LookbackDays,
                s.RefreshedUtc, s.RefreshError, s.UpdatedBy, s.UpdatedUtc,
            },
            changes = changes.Select(c => new
            {
                c.Id, c.Kind, kindLabel = AdChangeKinds.Label(c.Kind), c.CampaignId, c.CampaignName, c.Target, c.Before, c.After,
                c.DailyDelta, c.Reason, c.Evidence, c.MonthlyEffect, c.Status, c.Origin, c.ProposedBy, c.ProposedUtc,
                c.DecidedBy, c.DecidedUtc, c.AppliedUtc, c.Result, c.Error,
            }),
            spendApis = AdSpendApis.Platforms.Select(p => new
            {
                platform = p, label = AdSpendApis.Label(p), configured = AdSpendApis.Configured(p, config),
            }),
            notes = new[]
            {
                "Recommendations use the search terms report and campaign results for the last " + s.LookbackDays + " days. " +
                "Monthly effects are estimates from that period.",
                "Budget suggestions use cost per customer when campaigns have brought two or more customers, otherwise cost per " +
                "lead. Leads come from Back Office attribution for campaigns linked on the Results tab, otherwise from Google Ads conversions.",
                "Nothing changes in Google Ads until a person approves it. On autopilot, only negative keywords are added, up to the daily limit.",
            },
        });
    }

    private static async Task<IResult> PutAdsSettings(AdsSettingsRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (r is null) return Bad("Nothing to save.");
        if (r.MonthlyBudgetCap is < 0 or > 10_000_000) return Bad("Enter a monthly cap between $0 and $10,000,000.");
        if (r.MinWastedSpend is < 1 or > 100_000) return Bad("Enter a wasted-spend threshold of at least $1.");
        if (r.MinWastedClicks is < 1 or > 1000) return Bad("Enter at least 1 click.");
        if (r.AutopilotNegativesPerDay is < 0 or > 50) return Bad("Autopilot can add 0 to 50 negatives a day.");
        if (r.LookbackDays is < 7 or > 90) return Bad("Look back 7 to 90 days.");
        var s = await db.Set<AdsSettings>().FirstOrDefaultAsync(x => x.Id == AdsSettings.SingletonId, ct);
        if (s is null) db.Set<AdsSettings>().Add(s = new AdsSettings());
        var before = s.MonthlyBudgetCap;
        if (r.ClearCap == true) s.MonthlyBudgetCap = null;
        else if (r.MonthlyBudgetCap is { } cap) s.MonthlyBudgetCap = Math.Round(cap, 2);
        if (r.MinWastedSpend is { } w) s.MinWastedSpend = Math.Round(w, 2);
        if (r.MinWastedClicks is { } k) s.MinWastedClicks = k;
        if (r.AutopilotNegativesPerDay is { } n) s.AutopilotNegativesPerDay = n;
        if (r.LookbackDays is { } d) s.LookbackDays = d;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AdsManager.AuditAction, "ads settings", AuditStatus.Success,
            $"monthly cap {(before is null ? "none" : $"${before:N2}")} → {(s.MonthlyBudgetCap is null ? "none" : $"${s.MonthlyBudgetCap:N2}")}");
        return Results.Ok(new { saved = true });
    }

    private static async Task<IResult> RefreshAds(ClaimsPrincipal user, BackOfficeDbContext db, GoogleAdsManager ads,
        GoogleReportsClient reports, MarketingSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        await Google(async () =>
        {
            var (proposed, auto) = await AdsManager.RefreshAsync(db, ads, reports, settings, audit, Now(clock), ct);
            await audit.WriteStaffAsync(user, AdsManager.AuditAction, "ads refresh", AuditStatus.Success,
                $"{proposed} proposed, {auto} applied on autopilot");
            return Results.Ok(new { proposed, autoApplied = auto });
        });

    /// <summary>A person proposes a change by hand. It still waits for approval.</summary>
    private static async Task<IResult> ProposeAdChange(AdChangeRequest? r, ClaimsPrincipal user, BackOfficeDbContext db,
        GoogleAdsManager ads, MarketingSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var kind = Clean(r?.Kind, 30);
        if (kind is null || !AdChangeKinds.All.Contains(kind)) return Bad("Choose a change: negative keyword, budget or pause.");
        var campaignId = Clean(r!.CampaignId, 30);
        if (campaignId is null || !campaignId.All(char.IsAsciiDigit)) return Bad("Choose the Google Ads campaign.");
        var reason = Clean(r.Reason, 1000) ?? "Proposed by hand.";
        return await Google(async () =>
        {
            var live = (await ads.BudgetsAsync(settings, ct)).FirstOrDefault(b => b.CampaignId == campaignId);
            if (live is null) return Bad("Google Ads doesn't have that campaign.");
            var c = new AdChange
            {
                Kind = kind, CampaignId = campaignId, CampaignName = AdsManager.Cut(live.CampaignName, 300), Reason = reason,
                Origin = AdChangeOrigins.Manual, ProposedBy = StaffName(user), ProposedUtc = Now(clock),
            };
            switch (kind)
            {
                case AdChangeKinds.NegativeKeyword:
                    var term = Clean(r.SearchTerm, 80);
                    if (term is null) return Bad("Enter the search term to exclude (up to 80 characters).");
                    c.Target = term;
                    c.Before = "none";
                    c.After = $"[{term}] exact";
                    break;
                case AdChangeKinds.Budget:
                    if (r.DailyBudget is not { } daily || daily < 1 || daily > 100_000) return Bad("Enter the new daily budget in A$.");
                    if (live.BudgetResource is null) return Bad("This campaign has no budget to change.");
                    c.Target = live.BudgetResource;
                    c.Before = live.DailyBudget.ToString("0.00", CultureInfo.InvariantCulture);
                    c.After = Math.Round(daily, 2).ToString("0.00", CultureInfo.InvariantCulture);
                    c.DailyDelta = Math.Round(daily, 2) - live.DailyBudget;
                    c.MonthlyEffect = AdsRules.Monthly(Math.Abs(c.DailyDelta.Value));
                    break;
                default:
                    c.Before = live.Status;
                    c.After = "PAUSED";
                    c.MonthlyEffect = AdsRules.Monthly(live.DailyBudget);
                    break;
            }
            db.Set<AdChange>().Add(c);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, AdsManager.AuditAction, $"ad change {c.Id}", AuditStatus.Success,
                $"proposed: {AdChangeKinds.Label(kind)} on {c.CampaignName}: {c.Before} → {c.After}");
            return Results.Ok(new { c.Id });
        });
    }

    private static async Task<IResult> ApproveAdChange(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, GoogleAdsManager ads,
        MarketingSettings settings, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<AdChange>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("ad change");
        var result = await AdsManager.ApplyAsync(db, ads, settings, audit, c, StaffName(user), false, Now(clock), ct);
        return result.Applied
            ? Results.Ok(new { applied = true, result.Message })
            : Problem(c.Status == AdChangeStatuses.Failed ? StatusCodes.Status502BadGateway : StatusCodes.Status409Conflict, result.Message);
    }

    private static async Task<IResult> RejectAdChange(Guid id, string? reason, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<AdChange>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("ad change");
        if (c.Status is not (AdChangeStatuses.Proposed or AdChangeStatuses.Failed)) return Bad("This change has already been decided.");
        c.Status = AdChangeStatuses.Rejected;
        c.DecidedBy = StaffName(user);
        c.DecidedUtc = Now(clock);
        c.Error = Clean(reason, 1000);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AdsManager.AuditAction, $"ad change {c.Id}", AuditStatus.Success,
            $"rejected: {AdChangeKinds.Label(c.Kind)} on {c.CampaignName}");
        return Results.Ok(new { rejected = true });
    }

    private static async Task<IResult> SyncAdSpend(string platform, int? days, ClaimsPrincipal user, BackOfficeDbContext db,
        AdSpendApis apis, IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!AdSpendApis.Platforms.Contains(platform)) return NotFound("ad platform");
        var now = Now(clock);
        var end = DateOnly.FromDateTime(now).AddDays(-1);
        var start = end.AddDays(-(Math.Clamp(days ?? 30, 1, 90) - 1));
        try
        {
            var result = await apis.SyncAsync(db, platform, config, start, end, StaffName(user), now, ct);
            await audit.WriteStaffAsync(user, ResultsAuditActions.Import, $"{platform} api", AuditStatus.Success,
                $"{result.Rows} rows {start:yyyy-MM-dd} to {end:yyyy-MM-dd}, {result.Replaced} replaced");
            return Results.Ok(result);
        }
        catch (AdSpendApiException e)
        {
            await audit.WriteStaffAsync(user, ResultsAuditActions.Import, $"{platform} api", AuditStatus.Failure, e.Message);
            return Problem(StatusCodes.Status502BadGateway, e.Message);
        }
    }
}
