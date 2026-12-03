using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// AI visibility without an AI-search provider: visits from AI assistants (GA4), whether AI crawlers may read the site
// (robots.txt), an llms.txt for the site, and trends of the answers staff record by hand. Nothing here asks an AI
// assistant anything, and nothing is presented as a search result.

// ---------- Entities ----------

/// <summary>The latest robots.txt verdict for one AI crawler on one site.</summary>
public sealed class AiCrawlerCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Scheme and host, for example https://kavanii.com.au.</summary>
    public string SiteUrl { get; set; } = "";

    /// <summary>The crawler's user-agent token, for example GPTBot.</summary>
    public string Bot { get; set; } = "";

    /// <summary>May it fetch the home page? Null when robots.txt couldn't be read.</summary>
    public bool? Allowed { get; set; }

    /// <summary>A group names this crawler (rather than falling back to "*").</summary>
    public bool NamedGroup { get; set; }

    public string? Detail { get; set; }
    public DateTime CheckedUtc { get; set; }
}

/// <summary>An llms.txt for the website: drafted, approved by someone else, then published through the website publisher.</summary>
public sealed class LlmsTxtDraft
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Body { get; set; } = "";

    /// <summary>draft, approved, published or failed.</summary>
    public string Status { get; set; } = "draft";

    public string EditedBy { get; set; } = "";
    public Guid EditedById { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? PublishedBy { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public string? ChangeUrl { get; set; }
    public string? Error { get; set; }
}

public sealed class AiCrawlerCheckConfiguration : IEntityTypeConfiguration<AiCrawlerCheck>
{
    public void Configure(EntityTypeBuilder<AiCrawlerCheck> e)
    {
        e.ToTable("AiVisibilityCrawlerCheck");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.SiteUrl, x.Bot }).IsUnique();
        e.Property(x => x.SiteUrl).HasMaxLength(300).IsRequired();
        e.Property(x => x.Bot).HasMaxLength(60).IsRequired();
        e.Property(x => x.Detail).HasMaxLength(500);
    }
}

public sealed class LlmsTxtDraftConfiguration : IEntityTypeConfiguration<LlmsTxtDraft>
{
    public void Configure(EntityTypeBuilder<LlmsTxtDraft> e)
    {
        e.ToTable("AiVisibilityLlmsTxt");
        e.HasKey(x => x.Id);
        e.Property(x => x.Body).HasMaxLength(AiVisibilitySignals.LlmsMax).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.EditedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.ApprovedBy).HasMaxLength(200);
        e.Property(x => x.PublishedBy).HasMaxLength(200);
        e.Property(x => x.ChangeUrl).HasMaxLength(500);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => x.UpdatedUtc);
    }
}

// ---------- Rules ----------

public sealed record AiReferralRow(string Source, string Assistant, long Sessions, long Users, double KeyEvents);

public static class AiVisibilitySignals
{
    public const string AuditAction = "marketing.visibility.ai";
    public const int LlmsMax = 20000;

    /// <summary>GA4 session sources that are AI assistants, and their names.</summary>
    public static readonly (string Host, string Assistant)[] Referrers =
    [
        ("chatgpt.com", "ChatGPT"), ("chat.openai.com", "ChatGPT"), ("perplexity.ai", "Perplexity"),
        ("copilot.microsoft.com", "Microsoft Copilot"), ("gemini.google.com", "Gemini"), ("claude.ai", "Claude"),
    ];

    /// <summary>AI crawlers and what blocking each one means.</summary>
    public static readonly (string Bot, string Owner, string Purpose, bool Answers)[] Crawlers =
    [
        ("GPTBot", "OpenAI", "Collects pages to train OpenAI models.", false),
        ("OAI-SearchBot", "OpenAI", "Finds pages to show and link in ChatGPT search answers.", true),
        ("ClaudeBot", "Anthropic", "Collects pages to train Anthropic models.", false),
        ("PerplexityBot", "Perplexity", "Finds pages to show and link in Perplexity answers.", true),
        ("Google-Extended", "Google", "Lets Google use pages for Gemini (doesn't affect Google Search).", false),
        ("CCBot", "Common Crawl", "Builds the open web archive many AI models are trained on.", false),
    ];

    public static string? AssistantFor(string source)
    {
        var s = source.Trim().ToLowerInvariant();
        foreach (var (host, name) in Referrers)
            if (s == host || s.EndsWith("." + host, StringComparison.Ordinal) || s.StartsWith(host + "/", StringComparison.Ordinal)) return name;
        return null;
    }

    /// <summary>The GA4 filter: session source matches one of the assistants.</summary>
    public static string ReferrerPattern =>
        "^(.*\\.)?(" + string.Join("|", Referrers.Select(r => r.Host.Replace(".", "\\."))) + ")$";

    /// <summary>The robots.txt verdict for each AI crawler (the home page; "Disallow: /" style blocks).</summary>
    public static IReadOnlyList<(string Bot, bool Allowed, bool Named)> RobotsVerdicts(string robots)
    {
        var agents = robots.Split('\n').Select(l => l.Split('#')[0].Trim())
            .Where(l => l.StartsWith("user-agent:", StringComparison.OrdinalIgnoreCase))
            .Select(l => l["user-agent:".Length..].Trim().ToLowerInvariant()).ToHashSet();
        return Crawlers.Select(c =>
        {
            var token = c.Bot.ToLowerInvariant();
            var rules = SeoRobots.Parse(robots, token);
            return (c.Bot, rules.IsAllowed(new Uri("https://x/")), agents.Any(a => a != "*" && a.Length > 0 && token.Contains(a)));
        }).ToList();
    }

    /// <summary>A starting llms.txt from the brand profile (approved facts only; features not available today are left out).</summary>
    public static string DefaultLlms(BrandProfile brand, string? siteUrl)
    {
        var site = (brand.WebsiteUrl ?? siteUrl)?.TrimEnd('/');
        var b = new StringBuilder();
        b.Append("# ").Append(brand.ProductName).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(brand.Summary)) b.Append("> ").Append(brand.Summary.Trim().Replace("\n", " ")).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(brand.IdealCustomers)) b.Append(brand.IdealCustomers.Trim()).Append("\n\n");
        var facts = new List<string>();
        if (!string.IsNullOrWhiteSpace(brand.Specialties)) facts.Add("Made for: " + string.Join(", ", BrandRules.Lines(brand.Specialties)));
        if (!string.IsNullOrWhiteSpace(brand.Regions)) facts.Add("Where: " + string.Join(", ", BrandRules.Lines(brand.Regions)));
        if (!string.IsNullOrWhiteSpace(brand.PricingNote)) facts.Add("Pricing: " + brand.PricingNote.Trim().Replace("\n", " "));
        facts.AddRange(BrandRules.Lines(brand.ApprovedClaims));
        if (facts.Count > 0)
        {
            b.Append("## Key facts\n\n");
            foreach (var f in facts) b.Append("- ").Append(f).Append('\n');
            b.Append('\n');
        }
        var features = brand.Features().Where(f => f.Status == BrandFeatureStatuses.Available).ToList();
        if (features.Count > 0)
        {
            b.Append("## Features available today\n\n");
            foreach (var f in features)
                b.Append("- ").Append(f.Name).Append(string.IsNullOrWhiteSpace(f.Note) ? "" : ": " + f.Note.Trim()).Append('\n');
            b.Append('\n');
        }
        if (site is not null)
        {
            b.Append("## Links\n\n");
            b.Append("- [Website](").Append(site).Append(")\n");
            b.Append("- [Blog](").Append(site).Append("/blog)\n");
        }
        return b.ToString().TrimEnd() + "\n";
    }

    /// <summary>Monday of the week (UTC).</summary>
    public static DateOnly WeekOf(DateTime utc)
    {
        var d = DateOnly.FromDateTime(utc);
        return d.AddDays(-(((int)d.DayOfWeek + 6) % 7));
    }

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var answerBots = Crawlers.Where(c => c.Answers).Select(c => c.Bot).ToList();
        var blocked = await db.Set<AiCrawlerCheck>().AsNoTracking()
            .Where(c => c.Allowed == false && answerBots.Contains(c.Bot)).ToListAsync(ct);
        foreach (var g in blocked.GroupBy(c => c.SiteUrl))
            list.Add(new RecommendationCandidate("ai-crawler", $"ai-crawler:{g.Key}", "seo",
                $"Review AI search crawler access on {CommandCentre.ShortUrl(g.Key)}",
                "robots.txt blocks crawlers that AI assistants use to find and link pages, so they can't cite the site. If that isn't deliberate, allow them.",
                "Blocked: " + string.Join(", ", g.Select(c => c.Bot)) + $". Checked {g.Max(c => c.CheckedUtc):d MMM yyyy}.",
                RecommendationImpacts.Medium, "none", false, true, "#/marketing/ai-signals", Urgency: 2));
        var llms = await db.Set<LlmsTxtDraft>().AsNoTracking().OrderByDescending(d => d.UpdatedUtc).FirstOrDefaultAsync(ct);
        if (llms is { Status: "approved" or "failed" })
            list.Add(new RecommendationCandidate("llms-txt", $"llms-txt:{llms.Id}", "seo",
                llms.Status == "failed" ? "Retry publishing llms.txt" : "Publish the approved llms.txt",
                llms.Status == "failed" ? $"It didn't reach the website: {llms.Error}" : "It's approved but isn't on the website yet.",
                null, RecommendationImpacts.Low, "none", false, true, "#/marketing/ai-signals"));
        var active = await db.Set<VisibilityPrompt>().AsNoTracking().CountAsync(p => p.Active, ct);
        if (active > 0)
        {
            var since = now.AddDays(-30);
            var recent = await db.Set<VisibilityCheck>().AsNoTracking().AnyAsync(c => c.CheckedUtc >= since, ct);
            if (!recent)
                list.Add(new RecommendationCandidate("ai-answers", $"ai-answers:{now:yyyy-MM}", "seo",
                    $"Re-check AI answers for {active} question{(active == 1 ? "" : "s")}",
                    "No answers were recorded in the last 30 days, so the mention trend is going stale. Ask the assistants and record what they say.",
                    null, RecommendationImpacts.Low, "low", false, false, "#/marketing/visibility"));
        }
        return list;
    }
}

/// <summary>GA4 sessions from AI assistants (session source filtered to their domains), by source and by week.</summary>
public sealed class AiReferralsClient(IHttpClientFactory http, GoogleAuth auth)
{
    public async Task<(IReadOnlyList<AiReferralRow> Sources, IReadOnlyList<(DateOnly Week, string Assistant, long Sessions)> Weekly)>
        ReportAsync(MarketingSettings s, int days, CancellationToken ct)
    {
        if (!s.HasGoogleCredentials || s.Ga4PropertyId is null) throw new NotConnectedException(s.Analytics);
        var token = await auth.GoogleTokenAsync(s, GoogleAuth.AnalyticsScope, ct);
        var url = GoogleReportsClient.AnalyticsBase + Uri.EscapeDataString(s.Ga4PropertyId) + ":runReport";
        var body = new JsonObject
        {
            ["dateRanges"] = new JsonArray(new JsonObject { ["startDate"] = $"{days}daysAgo", ["endDate"] = "yesterday" }),
            ["dimensions"] = new JsonArray(new JsonObject { ["name"] = "sessionSource" }, new JsonObject { ["name"] = "date" }),
            ["metrics"] = new JsonArray(new JsonObject { ["name"] = "sessions" }, new JsonObject { ["name"] = "totalUsers" },
                new JsonObject { ["name"] = "keyEvents" }),
            ["dimensionFilter"] = new JsonObject
            {
                ["filter"] = new JsonObject
                {
                    ["fieldName"] = "sessionSource",
                    ["stringFilter"] = new JsonObject
                    {
                        ["matchType"] = "FULL_REGEXP", ["value"] = AiVisibilitySignals.ReferrerPattern, ["caseSensitive"] = false,
                    },
                },
            },
            ["limit"] = 5000,
        };
        using var client = http.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GoogleApiException($"Google Analytics answered {(int)response.StatusCode}. {PlacesClient.GoogleError(text)}".Trim());
        var rows = new List<(string Source, DateOnly Date, long Sessions, long Users, double Key)>();
        if (JsonNode.Parse(text)?["rows"] is JsonArray list)
            foreach (var r in list)
            {
                var dims = r?["dimensionValues"] as JsonArray;
                var mets = r?["metricValues"] as JsonArray;
                var source = dims?.ElementAtOrDefault(0)?["value"]?.GetValue<string>();
                var date = dims?.ElementAtOrDefault(1)?["value"]?.GetValue<string>();
                if (source is null || date is null || AiVisibilitySignals.AssistantFor(source) is null) continue;
                if (!DateOnly.TryParseExact(date, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
                rows.Add((source.ToLowerInvariant(), day, L(mets, 0), L(mets, 1), D(mets, 2)));
            }
        var sources = rows.GroupBy(r => r.Source)
            .Select(g => new AiReferralRow(g.Key, AiVisibilitySignals.AssistantFor(g.Key)!, g.Sum(x => x.Sessions), g.Sum(x => x.Users),
                Math.Round(g.Sum(x => x.Key), 2)))
            .OrderByDescending(r => r.Sessions).ToList();
        var weekly = rows.GroupBy(r => (Week: AiVisibilitySignals.WeekOf(r.Date.ToDateTime(TimeOnly.MinValue)), Assistant: AiVisibilitySignals.AssistantFor(r.Source)!))
            .Select(g => (g.Key.Week, g.Key.Assistant, g.Sum(x => x.Sessions))).OrderBy(x => x.Week).ToList();
        return (sources, weekly);
    }

    private static long L(JsonArray? a, int i) =>
        long.TryParse(a?.ElementAtOrDefault(i)?["value"]?.GetValue<string>(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static double D(JsonArray? a, int i) =>
        double.TryParse(a?.ElementAtOrDefault(i)?["value"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
}

/// <summary>Writes one file (llms.txt) to the website repository, the same way posts go (commit or pull request).</summary>
public sealed partial class WebsitePublisher
{
    public async Task<WebsitePublishResult> PublishFileAsync(WebsiteSettings s, string path, byte[] data, string message, CancellationToken ct)
    {
        if (!s.Configured) throw new WebsitePublishException("The website isn't connected. Add " + string.Join(" and ", s.Missing()) + " in Admin → Settings.");
        using var client = Client(s);
        var branch = s.Branch;
        if (s.Mode == WebsiteModes.PullRequest)
        {
            var baseSha = (await SendAsync(client, HttpMethod.Get, $"repos/{s.Repository}/git/ref/heads/{Uri.EscapeDataString(s.Branch)}", null, ct))!
                ["object"]!["sha"]!.GetValue<string>();
            branch = $"backoffice/{Slug(Path.GetFileNameWithoutExtension(path))}-{DateTime.UtcNow:yyyyMMddHHmmss}";
            await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/git/refs",
                new JsonObject { ["ref"] = $"refs/heads/{branch}", ["sha"] = baseSha }, ct);
        }
        var commit = await PutFileAsync(client, s, branch, path, data, message, ct);
        var url = s.SiteUrl is null ? null : $"{s.SiteUrl}/{Path.GetFileName(path)}";
        if (s.Mode != WebsiteModes.PullRequest)
            return new WebsitePublishResult(path, url, commit ?? $"https://github.com/{s.Repository}/blob/{s.Branch}/{path}", false);
        var pr = await SendAsync(client, HttpMethod.Post, $"repos/{s.Repository}/pulls", new JsonObject
        {
            ["title"] = message, ["head"] = branch, ["base"] = s.Branch,
            ["body"] = "Approved in the Kavanii Back Office. Merge to publish.",
        }, ct);
        return new WebsitePublishResult(path, url, pr!["html_url"]!.GetValue<string>(), true);
    }
}

// ---------- Endpoints ----------

public sealed record CrawlerCheckRequest(string? Url);

public sealed record LlmsRequest(string? Body);

public static partial class MarketingEndpoints
{
    private static void MapAiVisibilitySignalEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/visibility/ai", AiSignalsOverview);
        view.MapGet("/visibility/ai/referrals", AiReferrals);
        manage.MapPost("/visibility/ai/crawlers/check", CheckAiCrawlers);
        manage.MapPost("/visibility/ai/llms", SaveLlms);
        manage.MapPost("/visibility/ai/llms/{id:guid}/approve", ApproveLlms);
        manage.MapPost("/visibility/ai/llms/{id:guid}/publish", PublishLlms);
    }

    private static string LlmsPath(IConfiguration config) =>
        WebsiteSettings.Folder(config["Website:LlmsTxtPath"]) is { } p && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? p : "public/llms.txt";

    private static async Task<IResult> AiSignalsOverview(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var crawlers = await db.Set<AiCrawlerCheck>().AsNoTracking().OrderBy(c => c.SiteUrl).ToListAsync(ct);
        var drafts = await db.Set<LlmsTxtDraft>().AsNoTracking().OrderByDescending(d => d.UpdatedUtc).Take(10).ToListAsync(ct);
        var since = now.AddDays(-26 * 7);
        var checks = await db.Set<VisibilityCheck>().AsNoTracking().Where(c => c.CheckedUtc >= since)
            .Select(c => new { c.Engine, c.KavaniiMentioned, c.CheckedUtc, c.CompetitorsMentioned }).ToListAsync(ct);
        var weeks = checks.GroupBy(c => AiVisibilitySignals.WeekOf(c.CheckedUtc)).OrderBy(g => g.Key).Select(g => new
        {
            week = g.Key, checks = g.Count(), mentioned = g.Count(c => c.KavaniiMentioned),
            rate = Math.Round((double)g.Count(c => c.KavaniiMentioned) / g.Count(), 3),
            engines = g.GroupBy(c => c.Engine).Select(e => new { engine = e.Key, checks = e.Count(), mentioned = e.Count(c => c.KavaniiMentioned) }),
        });
        var engines = checks.GroupBy(c => c.Engine).Select(g => new
        {
            engine = g.Key, checks = g.Count(), mentioned = g.Count(c => c.KavaniiMentioned),
            rate = Math.Round((double)g.Count(c => c.KavaniiMentioned) / g.Count(), 3),
            lastCheckedUtc = g.Max(c => c.CheckedUtc),
        }).OrderByDescending(e => e.checks);
        var competitors = checks.Where(c => c.CompetitorsMentioned is not null)
            .SelectMany(c => c.CompetitorsMentioned!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Select(g => new { name = g.Key, mentions = g.Count() })
            .OrderByDescending(x => x.mentions).Take(10);
        var sites = await db.Set<SeoSite>().AsNoTracking().Select(s => s.BaseUrl).ToListAsync(ct);
        if (sites.Count == 0 && WebsiteSettings.From(config).SiteUrl is { } siteUrl) sites.Add(siteUrl);
        return Results.Ok(new
        {
            crawlers = AiVisibilitySignals.Crawlers.Select(c => new
            {
                bot = c.Bot, owner = c.Owner, purpose = c.Purpose, answers = c.Answers,
                results = crawlers.Where(r => r.Bot == c.Bot).Select(r => new { r.SiteUrl, r.Allowed, r.NamedGroup, r.Detail, r.CheckedUtc }),
            }),
            sites,
            llms = new
            {
                path = LlmsPath(config),
                websiteConnected = WebsiteSettings.From(config).Configured,
                drafts = drafts.Select(d => new
                {
                    d.Id, d.Body, d.Status, d.EditedBy, d.UpdatedUtc, d.ApprovedBy, d.ApprovedUtc, d.PublishedBy, d.PublishedUtc,
                    d.ChangeUrl, d.Error, mayApprove = MayApprove(user, d.EditedById),
                }),
            },
            answers = new
            {
                weeks, engines, competitors, total = checks.Count,
                note = "From the answers staff recorded by hand on the AI search visibility tab. Nothing here asks an AI assistant; cited sources stay in each recorded answer.",
            },
            canManage = CanManageArea(user, "seo"),
            canPublish = CanManage(user),
        });
    }

    private static Task<IResult> AiReferrals(int? days, MarketingSettings settings, AiReferralsClient client, CancellationToken ct) =>
        Google(async () =>
        {
            var span = Math.Clamp(days ?? 90, 7, 365);
            var (sources, weekly) = await client.ReportAsync(settings, span, ct);
            return Results.Ok(new
            {
                days = span,
                total = sources.Sum(s => s.Sessions),
                sources,
                weekly = weekly.Select(w => new { week = w.Week, assistant = w.Assistant, sessions = w.Sessions }),
                note = "Sessions GA4 attributes to an AI assistant's site (when the assistant passes the link on). Visits from apps that hide the referrer show as direct.",
            });
        });

    /// <summary>Reads robots.txt on the SEO sites (or one given address) and records each AI crawler's verdict.</summary>
    private static async Task<IResult> CheckAiCrawlers(CrawlerCheckRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        SeoFetcher fetcher, IConfiguration config, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var targets = new List<string>();
        if (Clean(request?.Url, 300) is { } given)
        {
            if (!Uri.TryCreate(given, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return Bad("Enter a website address starting with https://.");
            targets.Add($"{u.Scheme}://{u.Authority}");
        }
        else
        {
            targets.AddRange(await db.Set<SeoSite>().AsNoTracking().Select(s => s.BaseUrl).Take(5).ToListAsync(ct));
            if (targets.Count == 0 && WebsiteSettings.From(config).SiteUrl is { } site) targets.Add(site);
        }
        if (targets.Count == 0) return Bad("Add the site on the SEO tab (or set the website address in Admin → Settings) first.");
        var now = Now(clock);
        var results = new List<object>();
        foreach (var target in targets.Select(t => t.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var fetched = await fetcher.FetchAsync(new Uri(target + "/robots.txt"), ct);
            List<(string Bot, bool? Allowed, bool Named, string Detail)> verdicts;
            if (!fetched.Ok)
                verdicts = AiVisibilitySignals.Crawlers.Select(c => (c.Bot, (bool?)null, false, $"robots.txt couldn't be read: {fetched.Blocked ?? fetched.Error}")).ToList();
            else if (fetched.StatusCode is >= 400 and < 500)
                verdicts = AiVisibilitySignals.Crawlers.Select(c => (c.Bot, (bool?)true, false, $"No robots.txt ({fetched.StatusCode}), so every crawler may read the site.")).ToList();
            else if (fetched.StatusCode >= 500)
                verdicts = AiVisibilitySignals.Crawlers.Select(c => (c.Bot, (bool?)null, false, $"robots.txt answered {fetched.StatusCode}; crawlers usually wait and try again.")).ToList();
            else
                verdicts = AiVisibilitySignals.RobotsVerdicts(fetched.Body).Select(v => (v.Bot, (bool?)v.Allowed, v.Named,
                    (v.Allowed ? "Allowed" : "Blocked") + (v.Named ? " by a rule naming it." : " by the rules for all crawlers (*)."))).ToList();
            var existing = await db.Set<AiCrawlerCheck>().Where(c => c.SiteUrl == target).ToDictionaryAsync(c => c.Bot, ct);
            foreach (var v in verdicts)
            {
                if (!existing.TryGetValue(v.Bot, out var row)) db.Set<AiCrawlerCheck>().Add(row = new AiCrawlerCheck { SiteUrl = target, Bot = v.Bot });
                row.Allowed = v.Allowed;
                row.NamedGroup = v.Named;
                row.Detail = SocialPublishing.Cut(v.Detail, 500);
                row.CheckedUtc = now;
            }
            results.Add(new { site = target, verdicts = verdicts.Select(v => new { bot = v.Bot, allowed = v.Allowed, named = v.Named, detail = v.Detail }) });
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AiVisibilitySignals.AuditAction, "crawlers", AuditStatus.Success, $"robots check: {results.Count} site(s)");
        return Results.Ok(new { results, sample = fetcher.IsSample });
    }

    /// <summary>Saves an llms.txt draft: the given text, or (with none) a starting draft from the brand profile.</summary>
    private static async Task<IResult> SaveLlms(LlmsRequest? request, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var body = request?.Body?.Replace("\r\n", "\n").Trim();
        if (body is { Length: > AiVisibilitySignals.LlmsMax }) return Bad($"Keep it under {AiVisibilitySignals.LlmsMax:N0} characters.");
        if (string.IsNullOrWhiteSpace(body))
            body = AiVisibilitySignals.DefaultLlms(await BrandRules.LoadAsync(db, ct), WebsiteSettings.From(config).SiteUrl);
        else if (!body.StartsWith("# ", StringComparison.Ordinal)) return Bad("An llms.txt starts with a \"# Name\" heading.");
        var now = Now(clock);
        var draft = new LlmsTxtDraft
        {
            Body = body.TrimEnd() + "\n", EditedBy = StaffName(user), EditedById = StaffId(user), CreatedUtc = now, UpdatedUtc = now,
        };
        db.Set<LlmsTxtDraft>().Add(draft);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AiVisibilitySignals.AuditAction, $"llms {draft.Id}", AuditStatus.Success, "draft saved");
        return Results.Ok(draft);
    }

    private static async Task<IResult> ApproveLlms(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var d = await db.Set<LlmsTxtDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound("llms.txt draft");
        if (d.Status != "draft") return Problem(StatusCodes.Status409Conflict, "Only a draft can be approved.");
        if (!MayApprove(user, d.EditedById)) return Problem(StatusCodes.Status409Conflict, "Someone other than the person who wrote it must approve it.");
        d.Status = "approved";
        d.ApprovedBy = StaffName(user);
        d.ApprovedUtc = d.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AiVisibilitySignals.AuditAction, $"llms {d.Id}", AuditStatus.Success, "approved");
        return Results.Ok(d);
    }

    private static async Task<IResult> PublishLlms(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        WebsitePublisher publisher, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!CanManage(user)) return Problem(StatusCodes.Status403Forbidden, "Publishing to the website needs Marketing edit.");
        var d = await db.Set<LlmsTxtDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound("llms.txt draft");
        if (d.Status is not ("approved" or "failed") || d.ApprovedBy is null)
            return Problem(StatusCodes.Status409Conflict, "Only an approved llms.txt can be published.");
        if (await Automation.StoppedAsync(db, AutomationStops.Publishing, ct) is { } stopped) return Problem(StatusCodes.Status409Conflict, stopped);
        var website = WebsiteSettings.From(config);
        if (!website.Configured)
            return Problem(StatusCodes.Status503ServiceUnavailable, "The website isn't connected. Add " + string.Join(" and ", website.Missing()) + " in Admin → Settings.");
        var now = Now(clock);
        try
        {
            var result = await publisher.PublishFileAsync(website, LlmsPath(config), Encoding.UTF8.GetBytes(d.Body), "llms.txt (from Kavanii Back Office)", ct);
            d.Status = "published";
            d.PublishedBy = StaffName(user);
            d.PublishedUtc = now;
            d.ChangeUrl = SocialPublishing.Cut(result.ChangeUrl, 500);
            d.Error = null;
        }
        catch (WebsitePublishException ex)
        {
            d.Status = "failed";
            d.Error = SocialPublishing.Cut(ex.Message, 500);
        }
        d.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, AiVisibilitySignals.AuditAction, $"llms {d.Id}", d.Error is null ? AuditStatus.Success : AuditStatus.Failure,
            d.Error ?? $"published: {d.ChangeUrl}");
        return d.Error is null ? Results.Ok(d) : Problem(StatusCodes.Status502BadGateway, "It wasn't published: " + d.Error);
    }
}
