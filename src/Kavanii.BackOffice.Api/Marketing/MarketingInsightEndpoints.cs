using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record CompetitorRequest(string? Name, string? Website, string? Segments, string? PricingNotes,
    string? Strengths, string? Weaknesses, string? SourceLinks, bool? MarkReviewed);

public sealed record BriefRequest(string? Text);

public sealed record KeywordRequest(string? Keyword, string? TargetPage);

public sealed record PromptRequest(string? Text, string? Specialty);

public sealed record VisibilityCheckRequest(string? Engine, string? ResultText, bool? KavaniiMentioned,
    string? CompetitorsMentioned);

public sealed record MoverDto(string Query, double? PreviousPosition, double CurrentPosition, double Change,
    double Clicks, double Impressions);

/// <summary>Competitors, SEO (Search Console and tracked keywords), GA4, Google Ads and AI search visibility.</summary>
public static partial class MarketingEndpoints
{
    private static void MapInsightEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/competitors", Competitors);
        manage.MapPost("/competitors", CreateCompetitor);
        manage.MapPut("/competitors/{id:guid}", UpdateCompetitor);
        manage.MapDelete("/competitors/{id:guid}", DeleteCompetitor);
        manage.MapPost("/competitors/{id:guid}/brief", CompetitorBrief);

        view.MapGet("/seo/search-console", SearchConsole);
        view.MapGet("/seo/keywords", Keywords);
        manage.MapPost("/seo/keywords", AddKeyword);
        manage.MapDelete("/seo/keywords/{id:guid}", DeleteKeyword);

        view.MapGet("/analytics", Analytics);
        view.MapGet("/ads/campaigns", AdsCampaigns);

        view.MapGet("/visibility", Visibility);
        manage.MapPost("/visibility/prompts", AddPrompt);
        manage.MapPost("/visibility/prompts/{id:guid}/active", TogglePrompt);
        manage.MapPost("/visibility/prompts/{id:guid}/checks", AddCheck);
        manage.MapPost("/visibility/suggest", VisibilitySuggest);
    }

    // ---------- Competitors ----------

    private static async Task<IResult> Competitors(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(new { items = await db.Set<Competitor>().AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct) });

    private static string? ApplyCompetitor(Competitor c, CompetitorRequest r, DateTime now)
    {
        var name = Clean(r.Name, 200);
        if (name is null) return "Enter the competitor's name.";
        c.Name = name;
        c.Website = Clean(r.Website, 500);
        c.Segments = Clean(r.Segments, 500);
        c.PricingNotes = Clean(r.PricingNotes, MaxText);
        c.Strengths = Clean(r.Strengths, MaxText);
        c.Weaknesses = Clean(r.Weaknesses, MaxText);
        c.SourceLinks = Clean(r.SourceLinks, MaxText);
        if (r.MarkReviewed == true) c.LastReviewedUtc = now;
        c.UpdatedUtc = now;
        return null;
    }

    private static async Task<IResult> CreateCompetitor(CompetitorRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var c = new Competitor { CreatedUtc = now, LastReviewedUtc = now };
        if (request is null || ApplyCompetitor(c, request, now) is not null) return Bad("Enter the competitor's name.");
        db.Set<Competitor>().Add(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Competitor, c.Name, AuditStatus.Success, "create");
        return Results.Ok(c);
    }

    private static async Task<IResult> UpdateCompetitor(Guid id, CompetitorRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<Competitor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("competitor");
        if (request is null || ApplyCompetitor(c, request, Now(clock)) is not null) return Bad("Enter the competitor's name.");
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Competitor, c.Name, AuditStatus.Success, "update");
        return Results.Ok(c);
    }

    private static async Task<IResult> DeleteCompetitor(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var c = await db.Set<Competitor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("competitor");
        db.Remove(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Competitor, c.Name, AuditStatus.Success, "delete");
        return Results.NoContent();
    }

    /// <summary>
    /// An AI research brief summarised only from text staff paste in (their notes, a pricing page they copied). The
    /// Back Office never browses or scrapes competitor sites.
    /// </summary>
    private static async Task<IResult> CompetitorBrief(Guid id, BriefRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, IAiClient ai, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var c = await db.Set<Competitor>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return NotFound("competitor");
        var text = Clean(request?.Text, MaxPaste);
        if (text is null) return Bad("Paste the text to summarise (for example their pricing page or your notes).");
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("competitor-brief",
            "You are a market analyst for Kavanii, Australian practice management software for allied health and " +
            "medical practices. Using ONLY the pasted text, write a short research brief in Markdown with headings: " +
            "Summary, Segments, Pricing, Strengths, Weaknesses, How Kavanii compares, Open questions. Use plain " +
            "Australian English. If the text doesn't say something, write \"Not stated\" rather than guessing. For " +
            "\"How Kavanii compares\", use only the approved facts below.\n\n" + BrandRules.PromptFacts(brand),
            [new AiMessage("user", $"Competitor: {c.Name}\nWebsite: {c.Website ?? "not given"}\n\nPasted text:\n{text}")],
            MaxTokens: 1500, CustomerSensitive: false), ct);
        if (!result.Ok) return AiUnavailable(result);
        var now = Now(clock);
        c.ResearchBrief = Clean(result.Text, 20000);
        c.BriefUtc = now;
        c.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.CompetitorBrief, c.Name, AuditStatus.Success);
        return Results.Ok(c);
    }

    // ---------- SEO ----------

    private static async Task<IResult> SearchConsole(int? days, string? dimension, MarketingSettings s,
        GoogleReportsClient reports, TimeProvider clock, CancellationToken ct)
    {
        var length = days is 90 ? 90 : 28;
        var dim = dimension == "page" ? "page" : "query";
        return await Google(async () =>
        {
            // Search Console data settles after 2 to 3 days.
            var end = DateOnly.FromDateTime(Now(clock)).AddDays(-3);
            var start = end.AddDays(-(length - 1));
            var current = await reports.SearchAnalyticsAsync(s, dim, start, end, 1000, ct);
            var previous = await reports.SearchAnalyticsAsync(s, dim, start.AddDays(-length), start.AddDays(-1), 1000, ct);
            var before = previous.GroupBy(r => r.Key).ToDictionary(g => g.Key, g => g.First());
            var movers = current.Where(r => r.Impressions >= 10)
                .Select(r => new MoverDto(r.Key, before.GetValueOrDefault(r.Key)?.Position, Math.Round(r.Position, 1),
                    before.TryGetValue(r.Key, out var b) ? Math.Round(b.Position - r.Position, 1) : 0, r.Clicks, r.Impressions))
                .Where(m => m.PreviousPosition is not null && m.Change != 0)
                .ToList();
            return Results.Ok(new
            {
                site = s.SearchConsoleSite,
                startDate = start,
                endDate = end,
                dimension = dim,
                totals = new
                {
                    clicks = current.Sum(r => r.Clicks),
                    impressions = current.Sum(r => r.Impressions),
                    ctr = current.Sum(r => r.Impressions) > 0 ? current.Sum(r => r.Clicks) / current.Sum(r => r.Impressions) : 0,
                },
                rows = current.OrderByDescending(r => r.Clicks).Take(200).ToList(),
                moversUp = movers.OrderByDescending(m => m.Change).Take(10).ToList(),
                moversDown = movers.OrderBy(m => m.Change).Take(10).ToList(),
            });
        });
    }

    private static async Task<IResult> Keywords(BackOfficeDbContext db, MarketingSettings s, CancellationToken ct)
    {
        var keywords = await db.Set<KeywordTrack>().AsNoTracking().OrderBy(k => k.Keyword).ToListAsync(ct);
        var ids = keywords.Select(k => k.Id).ToList();
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-90);
        var history = await db.Set<KeywordSnapshot>().AsNoTracking()
            .Where(h => ids.Contains(h.KeywordId) && h.Date >= since).OrderBy(h => h.Date).ToListAsync(ct);
        var byKeyword = history.GroupBy(h => h.KeywordId).ToDictionary(g => g.Key, g => g.ToList());
        return Results.Ok(new
        {
            searchConsole = s.SearchConsole,
            items = keywords.Select(k => new
            {
                k.Id, k.Keyword, k.TargetPage, k.CurrentPosition, k.Clicks, k.Impressions, k.LastCheckedUtc,
                history = byKeyword.GetValueOrDefault(k.Id, []).Select(h => new { h.Date, h.Position, h.Clicks, h.Impressions }),
            }),
        });
    }

    private static async Task<IResult> AddKeyword(KeywordRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var keyword = Clean(request?.Keyword, 200)?.ToLowerInvariant();
        if (keyword is null) return Bad("Enter a keyword.");
        if (await db.Set<KeywordTrack>().AnyAsync(k => k.Keyword == keyword, ct))
            return Problem(StatusCodes.Status409Conflict, "That keyword is already tracked.");
        var k = new KeywordTrack { Keyword = keyword, TargetPage = Clean(request!.TargetPage, 500), CreatedUtc = Now(clock) };
        db.Set<KeywordTrack>().Add(k);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Keyword, keyword, AuditStatus.Success, "add");
        return Results.Ok(k);
    }

    private static async Task<IResult> DeleteKeyword(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var k = await db.Set<KeywordTrack>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (k is null) return NotFound("keyword");
        db.Set<KeywordSnapshot>().RemoveRange(await db.Set<KeywordSnapshot>().Where(h => h.KeywordId == id).ToListAsync(ct));
        db.Remove(k);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Keyword, k.Keyword, AuditStatus.Success, "remove");
        return Results.NoContent();
    }

    // ---------- GA4 ----------

    private static async Task<IResult> Analytics(int? days, MarketingSettings s, GoogleReportsClient reports,
        CancellationToken ct)
    {
        var length = days is 7 or 90 ? days.Value : 28;
        return await Google(async () =>
        {
            var channels = await reports.Ga4ByAsync(s, "sessionDefaultChannelGroup", length, ct);
            var pages = await reports.Ga4ByAsync(s, "landingPagePlusQueryString", length, ct);
            var sessions = channels.Sum(c => c.Sessions);
            var trials = channels.Sum(c => c.TrialSignups);
            return Results.Ok(new
            {
                days = length,
                trialEvent = s.Ga4TrialEvent,
                totals = new
                {
                    sessions,
                    users = channels.Sum(c => c.Users),
                    keyEvents = channels.Sum(c => c.KeyEvents),
                    trialSignups = trials,
                    trialConversionRate = sessions > 0 ? trials / sessions : 0,
                },
                byChannel = channels,
                byLandingPage = pages.Take(25).ToList(),
            });
        });
    }

    // ---------- Google Ads (read only) ----------

    private static async Task<IResult> AdsCampaigns(int? days, MarketingSettings s, GoogleReportsClient reports,
        TimeProvider clock, CancellationToken ct)
    {
        var length = days is 7 or 90 ? days.Value : 30;
        return await Google(async () =>
        {
            var end = DateOnly.FromDateTime(Now(clock)).AddDays(-1);
            var rows = await reports.AdsCampaignsAsync(s, end.AddDays(-(length - 1)), end, ct);
            var cost = rows.Sum(r => r.Cost);
            var conversions = rows.Sum(r => r.Conversions);
            return Results.Ok(new
            {
                days = length,
                note = "Cost per trial assumes the account's conversion action is the trial sign-up. Read only: change campaigns in Google Ads.",
                totals = new
                {
                    cost,
                    clicks = rows.Sum(r => r.Clicks),
                    impressions = rows.Sum(r => r.Impressions),
                    conversions,
                    costPerTrial = conversions > 0 ? Math.Round(cost / (decimal)conversions, 2) : (decimal?)null,
                },
                items = rows.OrderByDescending(r => r.Cost).ToList(),
            });
        });
    }

    // ---------- AI search visibility ----------

    private static async Task<IResult> Visibility(BackOfficeDbContext db, CancellationToken ct)
    {
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().OrderBy(p => p.Text).ToListAsync(ct);
        var checks = await db.Set<VisibilityCheck>().AsNoTracking().OrderByDescending(c => c.CheckedUtc).Take(1000)
            .ToListAsync(ct);
        var byPrompt = checks.GroupBy(c => c.PromptId).ToDictionary(g => g.Key, g => g.ToList());
        return Results.Ok(new
        {
            mentionRate = checks.Count == 0 ? 0 : (double)checks.Count(c => c.KavaniiMentioned) / checks.Count,
            totalChecks = checks.Count,
            items = prompts.Select(p =>
            {
                var list = byPrompt.GetValueOrDefault(p.Id, []);
                return new
                {
                    p.Id, p.Text, p.Specialty, p.Active, p.CreatedUtc,
                    checks = list.Count,
                    mentioned = list.Count(c => c.KavaniiMentioned),
                    recent = list.Take(10).Select(c => new
                    {
                        c.Id, c.Engine, c.ResultText, c.KavaniiMentioned, c.CompetitorsMentioned, c.Source,
                        c.RecordedBy, c.CheckedUtc,
                    }),
                };
            }),
        });
    }

    private static async Task<IResult> AddPrompt(PromptRequest? request, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var text = Clean(request?.Text, 500);
        if (text is null) return Bad("Enter the question people might ask.");
        var p = new VisibilityPrompt { Text = text, Specialty = Clean(request!.Specialty, 60), CreatedUtc = Now(clock) };
        db.Set<VisibilityPrompt>().Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Visibility, $"prompt {p.Id}", AuditStatus.Success, "add");
        return Results.Ok(p);
    }

    private static async Task<IResult> TogglePrompt(Guid id, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, CancellationToken ct)
    {
        var p = await db.Set<VisibilityPrompt>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prompt");
        p.Active = !p.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Visibility, $"prompt {p.Id}", AuditStatus.Success,
            p.Active ? "active" : "paused");
        return Results.Ok(p);
    }

    /// <summary>Records an answer staff got from an AI assistant. Mentions are detected if not given.</summary>
    private static async Task<IResult> AddCheck(Guid id, VisibilityCheckRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = await db.Set<VisibilityPrompt>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return NotFound("prompt");
        var engine = Clean(request?.Engine, 60);
        var text = Clean(request?.ResultText, 20000);
        if (engine is null || text is null) return Bad("Enter which assistant you asked and paste its answer.");
        var competitors = Clean(request!.CompetitorsMentioned, 1000);
        if (competitors is null)
        {
            var names = await db.Set<Competitor>().AsNoTracking().Select(c => c.Name).ToListAsync(ct);
            var found = names.Where(n => text.Contains(n, StringComparison.OrdinalIgnoreCase)).ToList();
            competitors = found.Count == 0 ? null : Clean(string.Join(", ", found), 1000);
        }
        var check = new VisibilityCheck
        {
            PromptId = p.Id, Engine = engine, ResultText = text,
            KavaniiMentioned = request.KavaniiMentioned ?? text.Contains("kavanii", StringComparison.OrdinalIgnoreCase),
            CompetitorsMentioned = competitors, Source = "manual", RecordedBy = StaffName(user), CheckedUtc = Now(clock),
        };
        db.Set<VisibilityCheck>().Add(check);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Visibility, $"prompt {p.Id}", AuditStatus.Success,
            $"check {engine}: {(check.KavaniiMentioned ? "mentioned" : "not mentioned")}");
        return Results.Ok(check);
    }

    private static async Task<IResult> VisibilitySuggest(ClaimsPrincipal user, BackOfficeDbContext db, IAiClient ai,
        AuditLog audit, CancellationToken ct)
    {
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var prompts = await db.Set<VisibilityPrompt>().AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Text, ct);
        var checks = await db.Set<VisibilityCheck>().AsNoTracking().OrderByDescending(c => c.CheckedUtc).Take(40)
            .ToListAsync(ct);
        if (checks.Count == 0) return Bad("Record some checks first.");
        var summary = string.Join("\n\n", checks.Select(c =>
            $"Question: {prompts.GetValueOrDefault(c.PromptId)}\nAssistant: {c.Engine}\nKavanii mentioned: " +
            $"{(c.KavaniiMentioned ? "yes" : "no")}\nCompetitors mentioned: {c.CompetitorsMentioned ?? "none"}\n" +
            $"Answer (start): {(c.ResultText.Length > 800 ? c.ResultText[..800] + "..." : c.ResultText)}"));
        var brand = await BrandRules.LoadAsync(db, ct);
        var result = await ai.CompleteAsync(new AiRequest("visibility-suggestions",
            "You advise Kavanii (Australian practice management software for allied health and medical practices) on " +
            "being recommended by AI assistants. From these recorded answers, give 5 to 8 specific, practical steps in " +
            "Markdown (content to publish, comparison pages, reviews and listings to pursue, facts to make clear on " +
            "kavanii.com.au). Plain Australian English. No made-up statistics. Only suggest promoting features the " +
            "approved facts below list as available today.\n\n" + BrandRules.PromptFacts(brand),
            [new AiMessage("user", summary)], MaxTokens: 1500), ct);
        if (!result.Ok) return AiUnavailable(result);
        await audit.WriteStaffAsync(user, MarketingAuditActions.Visibility, null, AuditStatus.Success, "suggestions");
        return Results.Ok(new { suggestions = result.Text });
    }
}
