using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// DataForSEO (pay as you go): keyword volume, CPC, difficulty and intent; true Google ranks by device in Australia;
// competitor keywords and the backlink gap. Every figure is DataForSEO's, stored with when it was fetched. Nothing is
// estimated or filled in: without a connection the screens say so and show nothing.

/// <summary>DataForSeo:Login, DataForSeo:Password, DataForSeo:MonthlyBudgetUsd, DataForSeo:MaxRankChecksPerMonth, DataForSeo:AudPerUsd.</summary>
public sealed class DataForSeoSettings
{
    public const string BaseUrl = "https://api.dataforseo.com/v3/";

    /// <summary>Australia.</summary>
    public const int LocationCode = 2036;

    public const string LanguageCode = "en";
    public const decimal DefaultBudgetUsd = 60m;
    public const int DefaultMaxRankChecks = 1500;

    public string? Login { get; init; }
    public string? Password { get; init; }
    public decimal MonthlyBudgetUsd { get; init; } = DefaultBudgetUsd;
    public int MaxRankChecksPerMonth { get; init; } = DefaultMaxRankChecks;

    /// <summary>Configured monthly limits by feature key (US$). Missing keys use <see cref="DataForSeoFeatures.DefaultLimitUsd"/>.</summary>
    public IReadOnlyDictionary<string, decimal> FeatureLimitsUsd { get; init; } = new Dictionary<string, decimal>();

    /// <summary>This feature's monthly limit in US$ (the setting, else the default). Null for a feature we don't know: only the overall budget applies.</summary>
    public decimal? LimitUsd(string feature) =>
        FeatureLimitsUsd.TryGetValue(feature, out var v) ? v : DataForSeoFeatures.DefaultLimitUsd(feature);

    public static string LimitKey(string feature) => "DataForSeo:Limit:" + feature;

    /// <summary>For Usage and cost: Australian dollars per US dollar. Without it the line shows DataForSEO's US$ charge only.</summary>
    public decimal? AudPerUsd { get; init; }

    public bool Connected => Login is not null && Password is not null;

    public ConnectionStatus Status => Connected
        ? ConnectionStatus.Ok("DataForSEO", $"Budget US${MonthlyBudgetUsd:0.##} a month, up to {MaxRankChecksPerMonth} rank checks.")
        : ConnectionStatus.Missing("DataForSEO", ["DataForSeo:Login", "DataForSeo:Password"]);

    public static DataForSeoSettings From(IConfiguration c)
    {
        static string? V(IConfiguration c, string k) => string.IsNullOrWhiteSpace(c[k]) ? null : c[k]!.Trim();
        static decimal? D(string? v) => decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
        return new DataForSeoSettings
        {
            Login = V(c, "DataForSeo:Login"),
            Password = V(c, "DataForSeo:Password"),
            MonthlyBudgetUsd = Math.Clamp(D(V(c, "DataForSeo:MonthlyBudgetUsd")) ?? DefaultBudgetUsd, 0, 10_000),
            MaxRankChecksPerMonth = Math.Clamp(int.TryParse(V(c, "DataForSeo:MaxRankChecksPerMonth"), out var n) ? n : DefaultMaxRankChecks, 0, 100_000),
            AudPerUsd = D(V(c, "DataForSeo:AudPerUsd")) is > 0 and var r ? r : null,
            FeatureLimitsUsd = DataForSeoFeatures.All
                .Select(f => (f, v: D(V(c, LimitKey(f)))))
                .Where(x => x.v is not null)
                .ToDictionary(x => x.f, x => Math.Clamp(x.v!.Value, 0, 10_000)),
        };
    }
}

/// <summary>LimitReached is true when a monthly budget or per-feature limit stopped the call (nothing was sent).</summary>
public sealed class DataForSeoException(string message, bool limitReached = false) : Exception(message)
{
    public bool LimitReached => limitReached;
}

/// <summary>
/// The features DataForSEO spend is split into, each with its own monthly limit (US$). Pass the key to
/// <see cref="DataForSeoClient.PostAsync"/> to check the limit before a call and charge the call to the feature.
/// </summary>
public static class DataForSeoFeatures
{
    public const string RankTracking = "rank-tracking";
    public const string KeywordData = "keyword-data";

    /// <summary>SERP analysis for blog drafts.</summary>
    public const string SerpAnalysis = "serp-analysis";

    public const string AiOverview = "ai-overview";
    public const string Backlinks = "backlinks";

    public static readonly string[] All = [RankTracking, KeywordData, SerpAnalysis, AiOverview, Backlinks];

    public static string Label(string feature) => feature switch
    {
        RankTracking => "Rank tracking",
        KeywordData => "Keyword data",
        SerpAnalysis => "SERP analysis for drafts",
        AiOverview => "AI Overview tracking",
        Backlinks => "Backlinks",
        _ => feature,
    };

    /// <summary>Defaults add up to the default monthly budget of US$60.</summary>
    public static decimal? DefaultLimitUsd(string feature) => feature switch
    {
        RankTracking => 25m,
        KeywordData => 10m,
        SerpAnalysis => 10m,
        AiOverview => 10m,
        Backlinks => 5m,
        _ => null,
    };
}

// ---------- Entities ----------

/// <summary>One DataForSEO request and what it cost (US$, as DataForSEO reports it).</summary>
public sealed class SeoDataCall
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Endpoint { get; set; } = "";
    public decimal CostUsd { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public DateTime Utc { get; set; }

    /// <summary>The <see cref="DataForSeoFeatures"/> key the call was charged to; null for older calls and the login test.</summary>
    public string? Feature { get; set; }
}

/// <summary>Keyword volume, CPC, competition, difficulty and intent for Australia, from DataForSEO.</summary>
public sealed class KeywordMetric
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Lower case.</summary>
    public string Keyword { get; set; } = "";

    public int? SearchVolume { get; set; }
    public decimal? Cpc { get; set; }

    /// <summary>Google Ads competition: LOW, MEDIUM or HIGH.</summary>
    public string? Competition { get; set; }

    public int? CompetitionIndex { get; set; }

    /// <summary>Monthly searches, oldest first: JSON [{"month":"2026-10","volume":110}].</summary>
    public string? MonthlyJson { get; set; }

    /// <summary>DataForSEO Labs keyword difficulty, 0–100.</summary>
    public int? Difficulty { get; set; }

    /// <summary>informational, navigational, commercial or transactional.</summary>
    public string? Intent { get; set; }

    public string Source { get; set; } = "dataforseo";
    public DateTime FetchedUtc { get; set; }
}

/// <summary>Where we ranked for a tracked keyword on one day and device (Google Australia, organic, top 100).</summary>
public sealed class RankCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid KeywordId { get; set; }
    public string Keyword { get; set; } = "";

    /// <summary>desktop or mobile.</summary>
    public string Device { get; set; } = "desktop";

    public int LocationCode { get; set; } = DataForSeoSettings.LocationCode;
    public DateOnly Date { get; set; }

    /// <summary>Organic position (rank_group); null when we're not in the top 100.</summary>
    public int? Rank { get; set; }

    /// <summary>Position counting every result on the page (rank_absolute).</summary>
    public int? RankAbsolute { get; set; }

    public string? Url { get; set; }

    /// <summary>SERP features on the page, comma separated (featured_snippet, people_also_ask, local_pack...).</summary>
    public string Features { get; set; } = "";

    /// <summary>Competitors' positions: JSON [{"domain":"x.com","rank":3,"tracked":true}].</summary>
    public string CompetitorsJson { get; set; } = "[]";

    public DateTime CheckedUtc { get; set; }
}

/// <summary>A keyword a competitor ranks for (DataForSEO Labs ranked keywords, Australia).</summary>
public sealed class CompetitorKeyword
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CompetitorId { get; set; }
    public string Domain { get; set; } = "";
    public string Keyword { get; set; } = "";
    public int? Rank { get; set; }
    public string? Url { get; set; }
    public int? SearchVolume { get; set; }
    public decimal? Cpc { get; set; }
    public DateTime FetchedUtc { get; set; }
}

public sealed class SeoDataConfiguration :
    IEntityTypeConfiguration<SeoDataCall>, IEntityTypeConfiguration<KeywordMetric>, IEntityTypeConfiguration<RankCheck>,
    IEntityTypeConfiguration<CompetitorKeyword>
{
    public void Configure(EntityTypeBuilder<SeoDataCall> e)
    {
        e.ToTable("MarketingSeoDataCall");
        e.HasKey(x => x.Id);
        e.Property(x => x.Endpoint).HasMaxLength(120).IsRequired();
        e.Property(x => x.CostUsd).HasPrecision(12, 6);
        e.Property(x => x.Error).HasMaxLength(500);
        e.Property(x => x.Feature).HasMaxLength(40);
        e.HasIndex(x => x.Utc);
    }

    public void Configure(EntityTypeBuilder<KeywordMetric> e)
    {
        e.ToTable("MarketingKeywordMetric");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Keyword).IsUnique();
        e.Property(x => x.Cpc).HasPrecision(10, 2);
        e.Property(x => x.Competition).HasMaxLength(10);
        e.Property(x => x.MonthlyJson).HasMaxLength(2000);
        e.Property(x => x.Intent).HasMaxLength(20);
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
    }

    public void Configure(EntityTypeBuilder<RankCheck> e)
    {
        e.ToTable("MarketingRankCheck");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.Property(x => x.Device).HasMaxLength(10).IsRequired();
        e.Property(x => x.Url).HasMaxLength(2000);
        e.Property(x => x.Features).HasMaxLength(500).IsRequired();
        e.Property(x => x.CompetitorsJson).HasMaxLength(2000).IsRequired();
        e.HasIndex(x => new { x.KeywordId, x.Device, x.Date }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<CompetitorKeyword> e)
    {
        e.ToTable("MarketingCompetitorKeyword");
        e.HasKey(x => x.Id);
        e.Property(x => x.Domain).HasMaxLength(200).IsRequired();
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.Property(x => x.Url).HasMaxLength(2000);
        e.Property(x => x.Cpc).HasPrecision(10, 2);
        e.HasIndex(x => new { x.CompetitorId, x.Keyword }).IsUnique();
    }
}

// ---------- Parsed results ----------

public sealed record KeywordVolume(string Keyword, int? SearchVolume, decimal? Cpc, string? Competition, int? CompetitionIndex,
    IReadOnlyList<(string Month, int Volume)> Monthly);

public sealed record SerpResult(string Keyword, string Device, IReadOnlyList<string> Features, IReadOnlyList<SerpOrganic> Organic);

public sealed record SerpOrganic(int RankGroup, int RankAbsolute, string Domain, string Url);

public sealed record RankedKeyword(string Keyword, int? Rank, string? Url, int? SearchVolume, decimal? Cpc);

public sealed record GapDomain(string Domain, IReadOnlyList<string> LinksTo, int? Rank, long? Backlinks);

/// <summary>
/// Calls DataForSEO (Basic auth). Each call is logged with its cost and refused once the month's budget is spent.
/// Response shape: {status_code, status_message, tasks:[{status_code, status_message, cost, result:[...]}]}; 20000 is OK.
/// </summary>
public sealed partial class DataForSeoClient(IHttpClientFactory http, IConfiguration config, BackOfficeDbContext db, TimeProvider clock)
{
    public const string HttpClientName = "dataforseo";

    public DataForSeoSettings Settings => DataForSeoSettings.From(config);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public static DateTime MonthStart(DateTime utc) => new(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);

    public async Task<decimal> SpentThisMonthUsdAsync(CancellationToken ct)
    {
        var from = MonthStart(Now);
        return (await db.Set<SeoDataCall>().AsNoTracking().Where(c => c.Utc >= from).Select(c => c.CostUsd).ToListAsync(ct)).Sum();
    }

    /// <summary>This month's DataForSEO charges for one feature (US$).</summary>
    public async Task<decimal> FeatureSpentThisMonthUsdAsync(string feature, CancellationToken ct)
    {
        var from = MonthStart(Now);
        return (await db.Set<SeoDataCall>().AsNoTracking().Where(c => c.Utc >= from && c.Feature == feature).Select(c => c.CostUsd)
            .ToListAsync(ct)).Sum();
    }

    /// <summary>US$ left this month for a feature: its limit less what it has spent, and never more than the overall budget has left.</summary>
    public async Task<decimal> FeatureRemainingUsdAsync(string feature, CancellationToken ct)
    {
        var s = Settings;
        var overall = s.MonthlyBudgetUsd - await SpentThisMonthUsdAsync(ct);
        var own = s.LimitUsd(feature) is { } limit ? limit - await FeatureSpentThisMonthUsdAsync(feature, ct) : decimal.MaxValue;
        return Math.Max(0, Math.Min(overall, own));
    }

    /// <summary>True when the feature can make another call: connected, under the overall budget and under its own monthly limit.</summary>
    public async Task<bool> CanSpendAsync(string feature, CancellationToken ct) =>
        Settings.Connected && await FeatureRemainingUsdAsync(feature, ct) > 0;

    /// <summary>
    /// The generic call for any feature: checks the overall budget and the feature's monthly limit, sends the request through the
    /// "dataforseo" HttpClient, logs it and charges it to <paramref name="feature"/>. Returns the task's result array.
    /// </summary>
    public Task<List<JsonNode?>> PostAsync(string path, JsonArray body, string feature, CancellationToken ct) =>
        SendAsync(path, body, ct, feature: feature);

    /// <summary>Checks the login and returns the account balance in US$ (GET appendix/user_data).</summary>
    public async Task<decimal?> TestAsync(CancellationToken ct)
    {
        var result = await SendAsync("appendix/user_data", null, ct, checkBudget: false);
        var first = result.FirstOrDefault();
        return first is JsonObject o && o["money"] is JsonObject money ? Dec(money["balance"]) : null;
    }

    public async Task<List<KeywordVolume>> SearchVolumeAsync(IReadOnlyList<string> keywords, CancellationToken ct)
    {
        var body = Task(new JsonObject { ["keywords"] = Array(keywords) });
        var list = new List<KeywordVolume>();
        foreach (var node in await SendAsync("keywords_data/google_ads/search_volume/live", body, ct, feature: DataForSeoFeatures.KeywordData))
        {
            if (node is not JsonObject o || Str(o["keyword"]) is not { } kw) continue;
            var monthly = new List<(string, int)>();
            if (o["monthly_searches"] is JsonArray months)
                foreach (var m in months.OfType<JsonObject>())
                    if (Int(m["year"]) is { } y && Int(m["month"]) is { } mo && Int(m["search_volume"]) is { } v)
                        monthly.Add(($"{y:0000}-{mo:00}", v));
            list.Add(new KeywordVolume(kw.ToLowerInvariant(), Int(o["search_volume"]), Dec(o["cpc"]), Str(o["competition"]),
                Int(o["competition_index"]), monthly.OrderBy(m => m.Item1).ToList()));
        }
        return list;
    }

    public async Task<Dictionary<string, int>> DifficultyAsync(IReadOnlyList<string> keywords, CancellationToken ct)
    {
        var body = Task(new JsonObject { ["keywords"] = Array(keywords) });
        var map = new Dictionary<string, int>();
        foreach (var item in Items(await SendAsync("dataforseo_labs/google/bulk_keyword_difficulty/live", body, ct, feature: DataForSeoFeatures.KeywordData)))
            if (Str(item["keyword"]) is { } kw && Int(item["keyword_difficulty"]) is { } d)
                map[kw.ToLowerInvariant()] = d;
        return map;
    }

    public async Task<Dictionary<string, string>> IntentAsync(IReadOnlyList<string> keywords, CancellationToken ct)
    {
        var body = new JsonArray(new JsonObject { ["keywords"] = Array(keywords), ["language_code"] = DataForSeoSettings.LanguageCode });
        var map = new Dictionary<string, string>();
        foreach (var item in Items(await SendAsync("dataforseo_labs/google/search_intent/live", body, ct, feature: DataForSeoFeatures.KeywordData)))
            if (Str(item["keyword"]) is { } kw && item["keyword_intent"] is JsonObject ki && Str(ki["label"]) is { } label)
                map[kw.ToLowerInvariant()] = label.ToLowerInvariant();
        return map;
    }

    public async Task<SerpResult> SerpAsync(string keyword, string device, CancellationToken ct,
        string feature = DataForSeoFeatures.RankTracking, int depth = 100)
    {
        var body = Task(new JsonObject { ["keyword"] = keyword, ["device"] = device, ["depth"] = depth });
        var result = (await SendAsync("serp/google/organic/live/advanced", body, ct, feature: feature)).OfType<JsonObject>().FirstOrDefault();
        var features = new SortedSet<string>();
        var organic = new List<SerpOrganic>();
        if (result?["item_types"] is JsonArray types)
            foreach (var t in types) if (Str(t) is { } s && s != "organic") features.Add(s);
        if (result?["items"] is JsonArray items)
            foreach (var i in items.OfType<JsonObject>())
            {
                var type = Str(i["type"]);
                if (type is null) continue;
                if (type != "organic") { features.Add(type); continue; }
                if (Int(i["rank_group"]) is { } rg && Str(i["url"]) is { } url)
                    organic.Add(new SerpOrganic(rg, Int(i["rank_absolute"]) ?? rg, SeoDataRules.Domain(Str(i["domain"]) ?? url) ?? "", url));
            }
        return new SerpResult(keyword, device, features.ToList(), organic.OrderBy(o => o.RankGroup).ToList());
    }

    public async Task<List<RankedKeyword>> RankedKeywordsAsync(string domain, int limit, CancellationToken ct)
    {
        var body = Task(new JsonObject { ["target"] = domain, ["limit"] = Math.Clamp(limit, 1, 1000) });
        var list = new List<RankedKeyword>();
        foreach (var item in Items(await SendAsync("dataforseo_labs/google/ranked_keywords/live", body, ct, feature: DataForSeoFeatures.KeywordData)))
        {
            var kd = item["keyword_data"] as JsonObject;
            var kw = Str(kd?["keyword"]);
            if (kw is null) continue;
            var info = kd?["keyword_info"] as JsonObject;
            var serp = (item["ranked_serp_element"] as JsonObject)?["serp_item"] as JsonObject;
            list.Add(new RankedKeyword(kw.ToLowerInvariant(), Int(serp?["rank_group"]), Str(serp?["url"]), Int(info?["search_volume"]),
                Dec(info?["cpc"])));
        }
        return list;
    }

    /// <summary>Domains linking to the competitors (each index 1..n) and not to us (backlinks/domain_intersection).</summary>
    public async Task<List<GapDomain>> DomainIntersectionAsync(IReadOnlyList<string> competitors, string ourDomain, int limit,
        CancellationToken ct)
    {
        var targets = new JsonObject();
        for (var i = 0; i < competitors.Count; i++) targets[(i + 1).ToString(CultureInfo.InvariantCulture)] = competitors[i];
        var body = new JsonArray(new JsonObject
        {
            ["targets"] = targets, ["exclude_targets"] = new JsonArray(ourDomain), ["limit"] = Math.Clamp(limit, 1, 1000),
        });
        var list = new List<GapDomain>();
        foreach (var item in Items(await SendAsync("backlinks/domain_intersection/live", body, ct, feature: DataForSeoFeatures.Backlinks)))
        {
            if (item["domain_intersection"] is not JsonObject inter) continue;
            string? domain = null;
            int? rank = null;
            long? backlinks = null;
            var linksTo = new List<string>();
            foreach (var (key, value) in inter)
            {
                if (value is not JsonObject v) continue;
                domain ??= SeoDataRules.Domain(Str(v["target"]) ?? Str(v["domain"]));
                rank ??= Int(v["rank"]);
                backlinks = (backlinks ?? 0) + (long)(Dec(v["backlinks"]) ?? 0);
                if (int.TryParse(key, out var idx) && idx >= 1 && idx <= competitors.Count) linksTo.Add(competitors[idx - 1]);
            }
            if (domain is not null) list.Add(new GapDomain(domain, linksTo, rank, backlinks));
        }
        return list;
    }

    // ---------- Plumbing ----------

    private static JsonArray Task(JsonObject o)
    {
        o["location_code"] = DataForSeoSettings.LocationCode;
        o["language_code"] = DataForSeoSettings.LanguageCode;
        return new JsonArray(o);
    }

    private static JsonArray Array(IEnumerable<string> items) => new(items.Select(i => (JsonNode)JsonValue.Create(i)!).ToArray());

    private static IEnumerable<JsonObject> Items(IEnumerable<JsonNode?> result) =>
        result.OfType<JsonObject>().SelectMany(r => r["items"] is JsonArray a ? a.OfType<JsonObject>() : []);

    private async Task<List<JsonNode?>> SendAsync(string path, JsonArray? body, CancellationToken ct, bool checkBudget = true,
        string? feature = null)
    {
        var s = Settings;
        if (!s.Connected) throw new NotConnectedException(s.Status);
        if (checkBudget && await SpentThisMonthUsdAsync(ct) >= s.MonthlyBudgetUsd)
            throw new DataForSeoException($"This month's DataForSEO budget (US${s.MonthlyBudgetUsd:0.##}) is used up. Raise it in Settings or wait for next month.", true);
        if (checkBudget && feature is not null && s.LimitUsd(feature) is { } limit &&
            await FeatureSpentThisMonthUsdAsync(feature, ct) >= limit)
            throw new DataForSeoException($"This month's limit for {DataForSeoFeatures.Label(feature).ToLowerInvariant()} (US${limit:0.##}) is used up. Raise it in Settings or wait for next month.", true);

        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, DataForSeoSettings.BaseUrl + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.Login}:{s.Password}")));
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        var call = new SeoDataCall { Endpoint = path.Length > 120 ? path[..120] : path, Utc = Now, Feature = feature };
        try
        {
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            if ((int)response.StatusCode == 401) throw new DataForSeoException("DataForSEO refused the login. Check it in Settings.");
            JsonNode? root;
            try { root = JsonNode.Parse(text); }
            catch (JsonException) { throw new DataForSeoException($"DataForSEO answered with status {(int)response.StatusCode}."); }
            if (Int(root?["status_code"]) is not 20000)
                throw new DataForSeoException("DataForSEO: " + (Str(root?["status_message"]) ?? $"status {(int)response.StatusCode}"));
            var tasks = root?["tasks"] as JsonArray ?? [];
            call.CostUsd = Dec(root?["cost"]) ?? tasks.OfType<JsonObject>().Sum(t => Dec(t["cost"]) ?? 0);
            var task = tasks.OfType<JsonObject>().FirstOrDefault();
            if (task is not null && Int(task["status_code"]) is { } tc && tc != 20000)
                throw new DataForSeoException("DataForSEO: " + (Str(task["status_message"]) ?? $"task status {tc}"));
            call.Ok = true;
            return task?["result"] is JsonArray result ? result.ToList() : [];
        }
        catch (Exception e) when (e is DataForSeoException or HttpRequestException or TaskCanceledException)
        {
            call.Error = e.Message.Length > 500 ? e.Message[..500] : e.Message;
            throw;
        }
        finally
        {
            db.Set<SeoDataCall>().Add(call);
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    internal static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

    internal static int? Int(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<int>(out var i) ? i
        : v.TryGetValue<long>(out var l) ? (int)Math.Clamp(l, int.MinValue, int.MaxValue)
        : v.TryGetValue<double>(out var d) ? (int)Math.Round(d)
        : null
        : null;

    internal static decimal? Dec(JsonNode? n) => n is JsonValue v
        ? v.TryGetValue<decimal>(out var m) ? m
        : v.TryGetValue<double>(out var d) ? (decimal)d
        : v.TryGetValue<long>(out var l) ? l
        : null
        : null;
}

/// <summary>The "SEO data" line in Usage and cost: DataForSEO's own charge per call, as it reports it.</summary>
public static class SeoDataUsage
{
    public static async Task<(long Calls, decimal Usd)> MeasureAsync(BackOfficeDbContext db, DateTime fromUtc, CancellationToken ct)
    {
        var costs = await db.Set<SeoDataCall>().AsNoTracking().Where(c => c.Utc >= fromUtc).Select(c => c.CostUsd).ToListAsync(ct);
        return (costs.Count, costs.Sum());
    }

    public static UsageLine Line(UsageCosts.Usage u, decimal? audPerUsd)
    {
        var cost = audPerUsd is { } rate ? Math.Round(u.SeoDataUsd * rate, 2) : (decimal?)null;
        return new UsageLine(UsageCategories.SeoData, UsageCategories.Label(UsageCategories.SeoData), "requests", u.SeoDataCalls, null,
            cost, null, null, audPerUsd is not null,
            $"DataForSEO's charge for each request: US${u.SeoDataUsd:0.####} this month" +
            (audPerUsd is { } r ? $" × A${r:0.####} per US$." : ". Add the exchange rate in Settings → DataForSEO to see it in A$."));
    }
}

public static class DataForSeoTest
{
    public static async Task<(bool, string)> RunAsync(DataForSeoClient client, CancellationToken ct)
    {
        if (!client.Settings.Connected) return (false, "Add the API login and password first.");
        try
        {
            var balance = await client.TestAsync(ct);
            return (true, balance is { } b ? $"DataForSEO accepted the login. Balance US${b:0.00}." : "DataForSEO accepted the login.");
        }
        catch (DataForSeoException e) { return (false, e.Message); }
        catch (HttpRequestException) { return (false, "Couldn't reach DataForSEO."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return (false, "DataForSEO took too long to answer."); }
    }
}
