using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Automatic AI visibility for Google, from DataForSEO's SERP data. These are what Google's own results showed in Australia:
// the AI Overview on the search page, and Google AI Mode. We never ask ChatGPT, Perplexity or other AI APIs and present
// the answer as a search result: those stay manual (VisibilityCheck). Every row carries its source label.

public static class AiOverviewEngines
{
    public const string Overview = "google-ai-overview";
    public const string Mode = "google-ai-mode";
    public static readonly string[] All = [Overview, Mode];

    public const string OverviewLabel = "Google AI Overview via DataForSEO";
    public const string ModeLabel = "Google AI Mode via DataForSEO";

    public static string Label(string engine) => engine == Mode ? ModeLabel : OverviewLabel;
}

public sealed record AiSource(string Domain, string Url, string? Title);

public sealed record AiOverviewResult(bool Present, string? Text, IReadOnlyList<AiSource> Sources);

/// <summary>One automatic check of one prompt on one Google engine.</summary>
public sealed class AiOverviewCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PromptId { get; set; }

    /// <summary>One of <see cref="AiOverviewEngines"/>.</summary>
    public string Engine { get; set; } = AiOverviewEngines.Overview;

    /// <summary>For example "Google AI Overview via DataForSEO". Shown wherever the answer is.</summary>
    public string SourceLabel { get; set; } = AiOverviewEngines.OverviewLabel;

    /// <summary>Did Google show an AI answer for this search? False is a real result, not a failure.</summary>
    public bool HasOverview { get; set; }

    public string? OverviewText { get; set; }

    /// <summary>JSON [{"domain":"x.com","url":"https://x.com/a","title":"..."}].</summary>
    public string SourcesJson { get; set; } = "[]";

    /// <summary>Our name appears in the answer text.</summary>
    public bool KavaniiMentioned { get; set; }

    /// <summary>One of our domains is among the cited sources.</summary>
    public bool KavaniiCited { get; set; }

    /// <summary>Competitor names (from Competitors) named in the text, comma separated.</summary>
    public string? CompetitorsMentioned { get; set; }

    /// <summary>Competitor names whose website is a cited source, comma separated.</summary>
    public string? CompetitorsCited { get; set; }

    public DateTime CheckedUtc { get; set; }
}

public sealed class AiOverviewCheckConfiguration : IEntityTypeConfiguration<AiOverviewCheck>
{
    public void Configure(EntityTypeBuilder<AiOverviewCheck> e)
    {
        e.ToTable("AiOverviewCheck");
        e.HasKey(x => x.Id);
        e.Property(x => x.Engine).HasMaxLength(30).IsRequired();
        e.Property(x => x.SourceLabel).HasMaxLength(80).IsRequired();
        e.Property(x => x.OverviewText).HasMaxLength(AiOverviewTracking.MaxTextLength);
        e.Property(x => x.SourcesJson).HasMaxLength(8000).IsRequired();
        e.Property(x => x.CompetitorsMentioned).HasMaxLength(1000);
        e.Property(x => x.CompetitorsCited).HasMaxLength(1000);
        e.HasIndex(x => new { x.PromptId, x.Engine, x.CheckedUtc });
    }
}

public sealed partial class DataForSeoClient
{
    /// <summary>
    /// Google Australia desktop SERP for a question, with the AI Overview when Google shows one (serp/google/organic/live/advanced
    /// with load_async_ai_overview, which DataForSEO charges extra for and refunds when there isn't one).
    /// </summary>
    public async Task<AiOverviewResult> AiOverviewAsync(string keyword, CancellationToken ct)
    {
        var body = new JsonArray(new JsonObject
        {
            ["keyword"] = keyword, ["device"] = "desktop", ["depth"] = 10, ["load_async_ai_overview"] = true,
            ["location_code"] = DataForSeoSettings.LocationCode, ["language_code"] = DataForSeoSettings.LanguageCode,
        });
        var result = await PostAsync("serp/google/organic/live/advanced", body, DataForSeoFeatures.AiOverview, ct);
        return AiOverviewParser.Parse(result.OfType<JsonObject>().FirstOrDefault());
    }

    /// <summary>Google AI Mode's answer and the sites it used (serp/google/ai_mode/live/advanced).</summary>
    public async Task<AiOverviewResult> AiModeAsync(string keyword, CancellationToken ct)
    {
        var body = new JsonArray(new JsonObject
        {
            ["keyword"] = keyword, ["device"] = "desktop",
            ["location_code"] = DataForSeoSettings.LocationCode, ["language_code"] = DataForSeoSettings.LanguageCode,
        });
        var result = await PostAsync("serp/google/ai_mode/live/advanced", body, DataForSeoFeatures.AiOverview, ct);
        return AiOverviewParser.Parse(result.OfType<JsonObject>().FirstOrDefault());
    }
}

/// <summary>Reads the ai_overview item out of a DataForSEO SERP result (organic or AI Mode).</summary>
public static class AiOverviewParser
{
    public static AiOverviewResult Parse(JsonObject? serpResult)
    {
        var item = (serpResult?["items"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => DataForSeoClient.Str(i["type"]) == "ai_overview");
        if (item is null) return new AiOverviewResult(false, null, []);

        var sources = new List<AiSource>();
        CollectReferences(item, sources);
        var text = DataForSeoClient.Str(item["markdown"]) ?? DataForSeoClient.Str(item["text"]) ?? ElementText(item);
        return new AiOverviewResult(true, AiOverviewTracking.Trim(text), sources.DistinctBy(s => s.Url).ToList());
    }

    private static string? ElementText(JsonObject item)
    {
        var parts = new List<string>();
        if (item["items"] is JsonArray elements)
            foreach (var el in elements.OfType<JsonObject>())
            {
                var t = DataForSeoClient.Str(el["text"]) ?? DataForSeoClient.Str(el["markdown"]);
                if (t is not null) parts.Add(t);
            }
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>References sit at several levels (element, table, component...), so walk everything under the item.</summary>
    private static void CollectReferences(JsonNode? node, List<AiSource> into)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["references"] is JsonArray refs)
                    foreach (var r in refs.OfType<JsonObject>())
                        if (DataForSeoClient.Str(r["url"]) is { } url &&
                            (SeoDataRules.Domain(DataForSeoClient.Str(r["domain"]) ?? url) is { } domain))
                            into.Add(new AiSource(domain, url.Length > 500 ? url[..500] : url, Short(DataForSeoClient.Str(r["title"]), 200)));
                foreach (var (key, child) in o)
                    if (key != "references") CollectReferences(child, into);
                break;
            case JsonArray a:
                foreach (var child in a) CollectReferences(child, into);
                break;
        }
    }

    private static string? Short(string? s, int max) => s is { Length: > 0 } && s.Length > max ? s[..max] : s;
}

public sealed record AiCompetitor(string Name, string? Domain);

public sealed record AiAnalysis(bool KavaniiMentioned, bool KavaniiCited, IReadOnlyList<string> CompetitorsMentioned,
    IReadOnlyList<string> CompetitorsCited);

public sealed record AiCheckRunResult(int Checked, int Skipped, string? Message);

public static class AiOverviewTracking
{
    public const int MaxTextLength = 4000;
    public const int MaxSources = 25;

    /// <summary>The most prompts one run checks, so a long list can't use the month's limit in one go.</summary>
    public const int MaxPromptsPerRun = 40;

    public static readonly string[] BrandTerms = ["kavanii"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? Trim(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        return t.Length > MaxTextLength ? t[..(MaxTextLength - 1)].TrimEnd() + "…" : t;
    }

    /// <summary>Mentioned = named in the answer text. Cited = the site is one of the sources Google used. They're kept apart.</summary>
    public static AiAnalysis Analyse(AiOverviewResult result, IReadOnlyList<string> ourDomains, IReadOnlyList<AiCompetitor> competitors)
    {
        if (!result.Present) return new AiAnalysis(false, false, [], []);
        var text = result.Text ?? "";
        bool Has(string term) => term.Length >= 3 && text.Contains(term, StringComparison.OrdinalIgnoreCase);
        var ourStems = ourDomains.Select(Stem).OfType<string>();
        var mentioned = BrandTerms.Concat(ourStems).Any(Has);
        var cited = result.Sources.Any(s => ourDomains.Any(d => SeoDataRules.SameSite(s.Domain, d)));
        var compMentioned = new List<string>();
        var compCited = new List<string>();
        foreach (var c in competitors)
        {
            var terms = new[] { c.Name, Stem(c.Domain) }.OfType<string>();
            if (terms.Any(Has)) compMentioned.Add(c.Name);
            if (c.Domain is not null && result.Sources.Any(s => SeoDataRules.SameSite(s.Domain, c.Domain))) compCited.Add(c.Name);
        }
        return new AiAnalysis(mentioned, cited, compMentioned, compCited);
    }

    /// <summary>The first label of a domain ("cliniko" for cliniko.com), when it's long enough to match on.</summary>
    private static string? Stem(string? domain) => domain?.Split('.')[0] is { Length: >= 5 } s ? s : null;

    public static async Task<List<AiCompetitor>> CompetitorsAsync(BackOfficeDbContext db, CancellationToken ct) =>
        (await db.Set<Competitor>().AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Name, c.Website }).ToListAsync(ct))
            .Select(c => new AiCompetitor(c.Name, SeoDataRules.Domain(c.Website))).ToList();

    public static List<AiSource> ParseSources(string json)
    {
        try { return JsonSerializer.Deserialize<List<AiSource>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static string? Join(IReadOnlyList<string> names) => names.Count == 0 ? null : Cap(string.Join(", ", names), 1000);

    private static string Cap(string s, int max) => s.Length > max ? s[..max] : s;

    public static List<string> Split(string? csv) =>
        string.IsNullOrWhiteSpace(csv) ? [] : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static AiOverviewCheck ToCheck(VisibilityPrompt prompt, string engine, AiOverviewResult result, AiAnalysis a, DateTime now) => new()
    {
        PromptId = prompt.Id, Engine = engine, SourceLabel = AiOverviewEngines.Label(engine), HasOverview = result.Present,
        OverviewText = result.Text, SourcesJson = JsonSerializer.Serialize(result.Sources.Take(MaxSources), Json),
        KavaniiMentioned = a.KavaniiMentioned, KavaniiCited = a.KavaniiCited,
        CompetitorsMentioned = Join(a.CompetitorsMentioned), CompetitorsCited = Join(a.CompetitorsCited), CheckedUtc = now,
    };

    /// <summary>Checks each given prompt on both Google engines, stopping as soon as the AI Overview limit or the budget is used.</summary>
    public static async Task<AiCheckRunResult> CheckAsync(BackOfficeDbContext db, DataForSeoClient client, IReadOnlyList<VisibilityPrompt> prompts,
        DateTime now, CancellationToken ct)
    {
        if (prompts.Count == 0) return new(0, 0, null);
        var ours = await SeoDataRules.OurDomainsAsync(db, ct);
        if (ours.Count == 0) return new(0, 0, "Add your website under SEO → Sites so we know which source is ours.");
        var competitors = await CompetitorsAsync(db, ct);
        int done = 0, skipped = 0;
        string? message = null;
        foreach (var p in prompts)
            foreach (var engine in AiOverviewEngines.All)
            {
                if (message is not null) { skipped++; continue; }
                try
                {
                    var result = engine == AiOverviewEngines.Mode ? await client.AiModeAsync(p.Text, ct) : await client.AiOverviewAsync(p.Text, ct);
                    db.Set<AiOverviewCheck>().Add(ToCheck(p, engine, result, Analyse(result, ours, competitors), now));
                    await db.SaveChangesAsync(ct);
                    done++;
                }
                catch (DataForSeoException e) when (e.LimitReached)
                {
                    message = e.Message;
                    skipped++;
                }
            }
        return new(done, skipped, message is null ? null : $"{skipped} checks skipped. {message}");
    }

    /// <summary>The Monday of the current week (UTC) is when a prompt becomes due again, so each prompt is checked once a week.</summary>
    public static async Task<List<VisibilityPrompt>> DuePromptsAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var weekStart = AiVisibilitySignals.WeekOf(now).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var checkedThisWeek = (await db.Set<AiOverviewCheck>().AsNoTracking().Where(c => c.CheckedUtc >= weekStart).Select(c => c.PromptId)
            .Distinct().ToListAsync(ct)).ToHashSet();
        var active = await db.Set<VisibilityPrompt>().AsNoTracking().Where(p => p.Active).OrderBy(p => p.CreatedUtc).ToListAsync(ct);
        return active.Where(p => !checkedThisWeek.Contains(p.Id)).Take(MaxPromptsPerRun).ToList();
    }

    /// <summary>Called by the daily marketing upkeep. Does the weekly checks for prompts not yet checked this week.</summary>
    public static async Task<string?> WeeklyAsync(BackOfficeDbContext db, DataForSeoClient client, DateTime now, ILogger log, CancellationToken ct)
    {
        if (!client.Settings.Connected) return null;
        var due = await DuePromptsAsync(db, now, ct);
        if (due.Count == 0) return null;
        var run = await CheckAsync(db, client, due, now, ct);
        if (run.Message is not null) log.LogInformation("AI Overview checks: {Message}", run.Message);
        return run.Message;
    }

    // ---------- Reading the checks ----------

    /// <summary>The most recent check for each prompt and engine.</summary>
    public static List<AiOverviewCheck> Latest(IEnumerable<AiOverviewCheck> checks) =>
        checks.GroupBy(c => (c.PromptId, c.Engine)).Select(g => g.OrderByDescending(c => c.CheckedUtc).First()).ToList();

    public sealed record WeekPoint(DateOnly Week, int Checks, int WithOverview, int Ours, int CompetitorAppearances, double? ShareOfVoice,
        IReadOnlyDictionary<string, int> Competitors);

    /// <summary>
    /// Share of voice per week: how often we appear (mentioned or cited) out of all appearances by us and the named competitors,
    /// counting each check where the answer exists once per brand. Null when nobody appeared.
    /// </summary>
    public static List<WeekPoint> Trend(IEnumerable<AiOverviewCheck> checks) =>
        checks.GroupBy(c => AiVisibilitySignals.WeekOf(c.CheckedUtc)).OrderBy(g => g.Key).Select(g =>
        {
            var withOverview = g.Where(c => c.HasOverview).ToList();
            var ours = withOverview.Count(c => c.KavaniiMentioned || c.KavaniiCited);
            var perCompetitor = withOverview
                .SelectMany(c => Split(c.CompetitorsMentioned).Concat(Split(c.CompetitorsCited)).Distinct())
                .GroupBy(n => n).ToDictionary(x => x.Key, x => x.Count());
            var theirs = perCompetitor.Values.Sum();
            return new WeekPoint(g.Key, g.Count(), withOverview.Count, ours, theirs,
                ours + theirs == 0 ? null : Math.Round((double)ours / (ours + theirs), 3), perCompetitor);
        }).ToList();

    public sealed record GapRow(string Domain, int Prompts, IReadOnlyList<string> ExamplePrompts, IReadOnlyList<string> Urls, string? Competitor);

    /// <summary>
    /// Domains cited in the latest answers where we're not cited ourselves, with how many of our questions they were cited for.
    /// Our own domains are left out.
    /// </summary>
    public static List<GapRow> Gap(IEnumerable<AiOverviewCheck> latest, IReadOnlyDictionary<Guid, string> promptText,
        IReadOnlyList<string> ours, IReadOnlyList<AiCompetitor> competitors)
    {
        var rows = new Dictionary<string, (HashSet<Guid> Prompts, HashSet<string> Urls)>();
        foreach (var c in latest.Where(c => c.HasOverview && !c.KavaniiCited))
            foreach (var s in ParseSources(c.SourcesJson))
            {
                if (ours.Any(d => SeoDataRules.SameSite(s.Domain, d))) continue;
                if (!rows.TryGetValue(s.Domain, out var r)) rows[s.Domain] = r = ([], []);
                r.Prompts.Add(c.PromptId);
                if (r.Urls.Count < 3) r.Urls.Add(s.Url);
            }
        return rows.OrderByDescending(r => r.Value.Prompts.Count).ThenBy(r => r.Key).Take(30).Select(r => new GapRow(r.Key, r.Value.Prompts.Count,
            r.Value.Prompts.Select(id => promptText.GetValueOrDefault(id)).OfType<string>().Take(3).ToList(), r.Value.Urls.ToList(),
            competitors.FirstOrDefault(c => c.Domain is not null && SeoDataRules.SameSite(r.Key, c.Domain))?.Name)).ToList();
    }

    // ---------- Command centre ----------

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var since = now.AddDays(-30);
        var latest = Latest(await db.Set<AiOverviewCheck>().AsNoTracking().Where(c => c.CheckedUtc >= since).ToListAsync(ct))
            .Where(c => c.HasOverview).ToList();
        if (latest.Count == 0) return list;
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Text, ct);
        var names = latest.SelectMany(c => Split(c.CompetitorsCited)).Distinct().ToList();
        var month = $"{now:yyyy-MM}";
        foreach (var name in names)
        {
            var theirs = latest.Where(c => Split(c.CompetitorsCited).Contains(name) && !c.KavaniiCited).Select(c => c.PromptId).Distinct().ToList();
            if (theirs.Count == 0) continue;
            var examples = theirs.Select(id => prompts.GetValueOrDefault(id)).OfType<string>().Take(2).ToList();
            list.Add(new RecommendationCandidate("ai-overview-gap", $"ai-overview-gap:{name.ToLowerInvariant()}:{month}", "seo",
                $"Get cited where {name} is cited in Google's AI answers",
                $"{name} is cited in Google AI Overviews or AI Mode for {theirs.Count} of our question{(theirs.Count == 1 ? "" : "s")}, and we're not. " +
                "Look at what they're cited for and whether a page or a link from a cited source would help.",
                $"Latest checks, {AiOverviewEngines.OverviewLabel} and {AiOverviewEngines.ModeLabel}. Example: " + string.Join("; ", examples.Select(e => $"“{e}”")) + ".",
                theirs.Count >= 3 ? RecommendationImpacts.High : RecommendationImpacts.Medium, "low", false, true, "#/marketing/visibility"));
        }
        return list.OrderByDescending(c => c.Impact == RecommendationImpacts.High).Take(3).ToList();
    }
}

public sealed record AiOverviewGapIdeaRequest(string? Domain);

public sealed record AiOverviewCheckNowRequest(Guid? PromptId);

public static partial class MarketingEndpoints
{
    private static void MapAiOverviewEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/visibility/google", AiOverviewOverview);
        manage.MapPost("/visibility/google/check", AiOverviewCheckNow);
        manage.MapPost("/visibility/google/gap-idea", AiOverviewGapIdea);
    }

    private static async Task<IResult> AiOverviewOverview(BackOfficeDbContext db, DataForSeoClient client, TimeProvider clock, CancellationToken ct)
    {
        var s = client.Settings;
        var now = Now(clock);
        var since = now.AddDays(-120);
        var checks = await db.Set<AiOverviewCheck>().AsNoTracking().Where(c => c.CheckedUtc >= since).OrderBy(c => c.CheckedUtc).ToListAsync(ct);
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().OrderBy(p => p.Text).ToListAsync(ct);
        var promptText = prompts.ToDictionary(p => p.Id, p => p.Text);
        var ours = await SeoDataRules.OurDomainsAsync(db, ct);
        var competitors = await AiOverviewTracking.CompetitorsAsync(db, ct);
        var latest = AiOverviewTracking.Latest(checks);
        var site = await db.Set<SeoSite>().AsNoTracking().OrderBy(x => x.CreatedUtc).FirstOrDefaultAsync(ct);
        var ideaDomains = site is null ? []
            : (await db.Set<SeoBacklink>().AsNoTracking().Where(b => b.SiteId == site.Id && b.Domain != null).Select(b => b.Domain!).ToListAsync(ct)).ToHashSet();
        var weekStart = AiVisibilitySignals.WeekOf(now).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return Results.Ok(new
        {
            connected = s.Connected,
            status = s.Status.Message,
            sourceLabels = new { overview = AiOverviewEngines.OverviewLabel, mode = AiOverviewEngines.ModeLabel },
            note = "These are what Google showed for the search in Australia, taken from DataForSEO. Answers from ChatGPT, Perplexity and other assistants are only the ones staff paste in by hand.",
            feature = new
            {
                key = DataForSeoFeatures.AiOverview, label = DataForSeoFeatures.Label(DataForSeoFeatures.AiOverview),
                limitUsd = s.LimitUsd(DataForSeoFeatures.AiOverview),
                spentUsd = s.Connected ? Math.Round(await client.FeatureSpentThisMonthUsdAsync(DataForSeoFeatures.AiOverview, ct), 4) : 0,
            },
            lastCheckedUtc = checks.Count == 0 ? (DateTime?)null : checks[^1].CheckedUtc,
            nextRun = "Each active question is checked once a week, in the daily upkeep job, as long as the AI Overview limit has room.",
            duePrompts = prompts.Count(p => p.Active && !checks.Any(c => c.PromptId == p.Id && c.CheckedUtc >= weekStart)),
            trend = AiOverviewTracking.Trend(checks).Select(w => new
            {
                week = w.Week, w.Checks, w.WithOverview, w.Ours, w.CompetitorAppearances, w.ShareOfVoice, w.Competitors,
            }),
            prompts = prompts.Select(p => new
            {
                p.Id, p.Text, p.Active,
                latest = latest.Where(c => c.PromptId == p.Id).OrderBy(c => c.Engine).Select(c => new
                {
                    c.Id, c.Engine, c.SourceLabel, c.HasOverview, c.OverviewText, sources = AiOverviewTracking.ParseSources(c.SourcesJson),
                    c.KavaniiMentioned, c.KavaniiCited, competitorsMentioned = AiOverviewTracking.Split(c.CompetitorsMentioned),
                    competitorsCited = AiOverviewTracking.Split(c.CompetitorsCited), c.CheckedUtc,
                }),
            }),
            gap = AiOverviewTracking.Gap(latest, promptText, ours, competitors).Select(g => new
            {
                g.Domain, g.Prompts, g.ExamplePrompts, g.Urls, g.Competitor, hasIdea = ideaDomains.Contains(g.Domain),
            }),
            canCreateIdea = site is not null,
        });
    }

    private static Task<IResult> AiOverviewCheckNow(AiOverviewCheckNowRequest? r, BackOfficeDbContext db, DataForSeoClient client,
        TimeProvider clock, ClaimsPrincipal user, AuditLog audit, CancellationToken ct) => SeoDataCall(async () =>
    {
        if (!client.Settings.Connected) throw new NotConnectedException(client.Settings.Status);
        var query = db.Set<VisibilityPrompt>().AsNoTracking();
        var prompts = r?.PromptId is { } id ? await query.Where(p => p.Id == id).ToListAsync(ct)
            : await query.Where(p => p.Active).OrderBy(p => p.CreatedUtc).Take(AiOverviewTracking.MaxPromptsPerRun).ToListAsync(ct);
        if (prompts.Count == 0) return r?.PromptId is null ? Bad("Add a question first.") : NotFound("question");
        var result = await AiOverviewTracking.CheckAsync(db, client, prompts, Now(clock), ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Visibility, r?.PromptId is { } pid ? $"prompt {pid}" : null,
            AuditStatus.Success, $"google ai checks ({result.Checked})");
        return Results.Ok(result);
    });

    /// <summary>A cited source we're absent from becomes a backlink idea (kind "ai-cited"), once per domain.</summary>
    private static async Task<IResult> AiOverviewGapIdea(AiOverviewGapIdeaRequest? r, BackOfficeDbContext db, TimeProvider clock,
        ClaimsPrincipal user, AuditLog audit, CancellationToken ct)
    {
        var domain = SeoDataRules.Domain(r?.Domain);
        if (domain is null) return Bad("Choose a domain.");
        var site = await db.Set<SeoSite>().AsNoTracking().OrderBy(s => s.CreatedUtc).FirstOrDefaultAsync(ct);
        if (site is null) return Bad("Add your website under SEO → Sites first.");
        var since = Now(clock).AddDays(-120);
        var latest = AiOverviewTracking.Latest(await db.Set<AiOverviewCheck>().AsNoTracking().Where(c => c.CheckedUtc >= since).ToListAsync(ct));
        var promptText = await db.Set<VisibilityPrompt>().AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Text, ct);
        var ours = await SeoDataRules.OurDomainsAsync(db, ct);
        var row = AiOverviewTracking.Gap(latest, promptText, ours, await AiOverviewTracking.CompetitorsAsync(db, ct))
            .FirstOrDefault(g => g.Domain == domain);
        if (row is null) return Bad("That domain isn't cited in the latest answers.");
        if (await db.Set<SeoBacklink>().AnyAsync(b => b.SiteId == site.Id && b.Domain == domain, ct))
            return Bad("There's already a backlink idea for that domain.");
        var now = Now(clock);
        var idea = new SeoBacklink
        {
            SiteId = site.Id, Kind = "ai-cited", Title = $"Get cited or linked from {domain}",
            Guidance = Truncate($"Cited by Google's AI answers for {row.Prompts} of our question{(row.Prompts == 1 ? "" : "s")} where we're not " +
                       $"(DataForSEO, {now:d MMM yyyy}). Look at what they cover and whether we have something as useful. Never pay for a followed link.", 1000),
            Domain = domain, PageUrl = row.Urls.FirstOrDefault(), Status = SeoBacklinkStatuses.Idea, CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<SeoBacklink>().Add(idea);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, SeoAuditActions.Backlink, $"site {site.Id}", AuditStatus.Success, "idea from AI answers");
        return Results.Ok(new { idea.Id, idea.Title });
    }

    private static string Truncate(string s, int max) => s.Length > max ? s[..max] : s;
}
