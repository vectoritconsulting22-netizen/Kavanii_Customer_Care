using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record AdSpendInput(string? Platform, DateOnly? Date, string? AdCampaign, decimal? Spend, Guid? CampaignId);

public sealed record AdLinkInput(string? Platform, string? AdCampaign, Guid? CampaignId);

public sealed record CampaignLinkInput(Guid? CampaignId);

public sealed record CampaignResult(Guid? CampaignId, string Name, int Leads, int Qualified, int ContentItems, int EmailsSent,
    int EmailsOpened, int EmailsClicked, double? OpenRate, double? ClickRate, int SmsSent, int SmsParts, decimal AdSpend,
    decimal? CostPerLead, decimal? CostPerQualified);

public static class ResultsAuditActions
{
    public const string Import = "marketing.results.adspend-import";
    public const string Manual = "marketing.results.adspend";
    public const string Link = "marketing.results.link";
}

/// <summary>
/// Results: per campaign (leads, MQL or better, content, email opens and clicks, SMS, ad spend, cost per lead and per
/// MQL), leads by source and spend by platform. Ad spend comes from CSV exports or is added by hand; ad campaigns are
/// linked to our campaigns by name so re-imports keep the link.
/// </summary>
public static partial class MarketingEndpoints
{
    private static void MapResultsEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/results", ResultsSummary);
        view.MapGet("/results/ad-spend", AdSpend);
        manage.MapPost("/results/ad-spend/import", ImportAdSpend);
        manage.MapPost("/results/ad-spend", AddAdSpend);
        manage.MapDelete("/results/ad-spend/{id:guid}", DeleteAdSpend);
        manage.MapPost("/results/ad-campaigns/link", LinkAdCampaign);
        manage.MapPost("/results/leads/{id:guid}/campaign", LinkLeadToCampaign);
        manage.MapPost("/results/content/{id:guid}/campaign", LinkContentToCampaign);
    }

    private static (DateOnly From, DateOnly To) Period(DateOnly? from, DateOnly? to, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(Now(clock));
        var end = to ?? today;
        var start = from ?? end.AddDays(-89);
        if (start > end) (start, end) = (end, start);
        if (end.DayNumber - start.DayNumber > 3 * 366) start = end.AddDays(-3 * 366);
        return (start, end);
    }

    private static async Task<IResult> ResultsSummary(DateOnly? from, DateOnly? to, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var (start, end) = Period(from, to, clock);
        var startUtc = start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endUtc = end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var leads = await db.Set<Lead>().AsNoTracking().Where(l => l.CreatedUtc >= startUtc && l.CreatedUtc < endUtc)
            .Select(l => new { l.CampaignId, l.Source, l.Status, l.Stage, l.LinkedAccountId }).ToListAsync(ct);
        var content = await db.Set<ContentDraft>().AsNoTracking()
            .Where(d => d.CampaignId != null && d.Status != ContentStatuses.Archived && d.CreatedUtc < endUtc &&
                        (d.PublishedUtc == null || d.PublishedUtc >= startUtc))
            .Select(d => d.CampaignId).ToListAsync(ct);
        var messages = await db.Set<MarketingMessage>().AsNoTracking()
            .Where(m => m.CreatedUtc >= startUtc && m.CreatedUtc < endUtc && MessageStatuses.Delivered.Contains(m.Status))
            .Select(m => new { m.CampaignId, m.Channel, m.Segments, Opened = m.FirstOpenUtc != null, Clicked = m.FirstClickUtc != null })
            .ToListAsync(ct);
        var spend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= start && s.Date <= end)
            .Select(s => new { s.Platform, s.AdCampaign, s.Spend }).ToListAsync(ct);
        var links = await db.Set<AdCampaignLink>().AsNoTracking().ToListAsync(ct);
        var linkOf = links.ToDictionary(l => (l.Platform, l.AdCampaign.ToLowerInvariant()), l => l.CampaignId);
        Guid? CampaignOf(string platform, string ad) => linkOf.TryGetValue((platform, ad.ToLowerInvariant()), out var id) ? id : null;

        // Names: what sends and links recorded when the campaign gate last approved them.
        var names = new Dictionary<Guid, string>();
        foreach (var l in links) if (l.CampaignName is { } n) names[l.CampaignId] = n;
        foreach (var b in await db.Set<MarketingBatch>().AsNoTracking().Where(b => b.CampaignId != null && b.CampaignName != null)
                     .Select(b => new { b.CampaignId, b.CampaignName }).ToListAsync(ct)) names[b.CampaignId!.Value] = b.CampaignName!;
        foreach (var s in await db.Set<NurtureSequence>().AsNoTracking().Where(s => s.CampaignId != null && s.CampaignName != null)
                     .Select(s => new { s.CampaignId, s.CampaignName }).ToListAsync(ct)) names[s.CampaignId!.Value] = s.CampaignName!;

        var ids = leads.Select(l => l.CampaignId).Concat(content).Concat(messages.Select(m => m.CampaignId))
            .Concat(spend.Select(s => CampaignOf(s.Platform, s.AdCampaign))).Distinct().ToList();
        var campaigns = ids.Select(id =>
        {
            var ls = leads.Where(l => l.CampaignId == id).ToList();
            var qualified = ls.Count(l => l.Stage != LeadStages.New || ResultsRules.IsQualified(l.Stage, l.Status, l.LinkedAccountId));
            var emails = messages.Where(m => m.CampaignId == id && m.Channel == "email").ToList();
            var sms = messages.Where(m => m.CampaignId == id && m.Channel == "sms").ToList();
            var money = spend.Where(s => CampaignOf(s.Platform, s.AdCampaign) == id).Sum(s => s.Spend);
            var opened = emails.Count(m => m.Opened);
            var clicked = emails.Count(m => m.Clicked);
            return new CampaignResult(id,
                id is { } g ? names.GetValueOrDefault(g) ?? $"Campaign {g.ToString()[..8]}" : "Not linked to a campaign",
                ls.Count, qualified, content.Count(c => c == id), emails.Count, opened, clicked,
                ResultsRules.Rate(opened, emails.Count), ResultsRules.Rate(clicked, emails.Count), sms.Count, sms.Sum(m => m.Segments),
                money, ResultsRules.CostPer(money, ls.Count), ResultsRules.CostPer(money, qualified));
        }).OrderBy(c => c.CampaignId is null).ThenByDescending(c => c.AdSpend).ThenByDescending(c => c.Leads).ToList();

        // The referral program as its own channel: practices referred in the period, how many went on to pay, the rewards.
        var referred = await db.Set<Referrals.Referral>().AsNoTracking().Where(r => r.CreatedUtc >= startUtc && r.CreatedUtc < endUtc)
            .Select(r => new { r.Id, r.FirstPaidUtc, r.Status }).ToListAsync(ct);
        var referralIds = referred.Select(r => r.Id).ToList();
        var referralCost = await db.Set<Referrals.ReferralReward>().AsNoTracking()
            .Where(x => referralIds.Contains(x.ReferralId) && x.Status != Referrals.ReferralRewardStatuses.Reversed &&
                        x.Status != Referrals.ReferralRewardStatuses.Rejected)
            .SumAsync(x => x.AmountCents, ct);
        var referralChannel = new
        {
            referred = referred.Count,
            paying = referred.Count(r => r.FirstPaidUtc != null),
            rewarded = referred.Count(r => r.Status == Referrals.ReferralStatuses.Rewarded),
            rewardCostCents = referralCost,
            costPerPayingCents = referred.Count(r => r.FirstPaidUtc != null) is var p and > 0 ? referralCost / p : (long?)null,
        };

        var totalSpend = spend.Sum(s => s.Spend);
        var totalQualified = leads.Count(l => l.Stage != LeadStages.New || ResultsRules.IsQualified(l.Stage, l.Status, l.LinkedAccountId));
        var unmatched = spend.Where(s => CampaignOf(s.Platform, s.AdCampaign) is null)
            .GroupBy(s => (s.Platform, s.AdCampaign))
            .Select(g => new { platform = g.Key.Platform, adCampaign = g.Key.AdCampaign, spend = g.Sum(x => x.Spend) })
            .OrderByDescending(x => x.spend).ToList();
        return Results.Ok(new
        {
            from = start, to = end,
            totals = new
            {
                leads = leads.Count, qualified = totalQualified, adSpend = totalSpend,
                costPerLead = ResultsRules.CostPer(totalSpend, leads.Count),
                costPerQualified = ResultsRules.CostPer(totalSpend, totalQualified),
                emailsSent = messages.Count(m => m.Channel == "email"), smsSent = messages.Count(m => m.Channel == "sms"),
            },
            qualifiedMeans = "MQL or better: leads scored as marketing-qualified or handed to Sales, plus any that reached demo booked, trial or won.",
            opensNote = "Opens are counted from a tracking image, which many mail apps block or load automatically, so treat open rates as rough. Clicks are reliable.",
            campaigns,
            referrals = referralChannel,
            leadsBySource = leads.GroupBy(l => l.Source).Select(g => new { source = g.Key, leads = g.Count(),
                qualified = g.Count(l => l.Stage != LeadStages.New || ResultsRules.IsQualified(l.Stage, l.Status, l.LinkedAccountId)) })
                .OrderByDescending(x => x.leads).ToList(),
            spendByPlatform = spend.GroupBy(s => s.Platform).Select(g => new { platform = g.Key, spend = g.Sum(x => x.Spend) })
                .OrderByDescending(x => x.spend).ToList(),
            unmatchedAdCampaigns = unmatched,
        });
    }

    private static async Task<IResult> AdSpend(DateOnly? from, DateOnly? to, string? platform, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var (start, end) = Period(from, to, clock);
        var q = db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= start && s.Date <= end);
        if (Clean(platform, 20) is { } p) q = q.Where(s => s.Platform == p);
        var rows = await q.ToListAsync(ct);
        var links = await db.Set<AdCampaignLink>().AsNoTracking().ToListAsync(ct);
        var campaigns = rows.GroupBy(r => (r.Platform, r.AdCampaign)).Select(g =>
        {
            var link = links.FirstOrDefault(l => l.Platform == g.Key.Platform &&
                                                 string.Equals(l.AdCampaign, g.Key.AdCampaign, StringComparison.OrdinalIgnoreCase));
            return new
            {
                platform = g.Key.Platform, adCampaign = g.Key.AdCampaign, spend = g.Sum(x => x.Spend),
                days = g.Count(), first = g.Min(x => x.Date), last = g.Max(x => x.Date),
                clicks = g.Sum(x => x.Clicks ?? 0), impressions = g.Sum(x => x.Impressions ?? 0),
                campaignId = link?.CampaignId, campaignName = link?.CampaignName,
            };
        }).OrderByDescending(x => x.spend).ToList();
        var manual = rows.Where(r => r.Source == "manual").OrderByDescending(r => r.Date).Take(100)
            .Select(r => new { r.Id, r.Platform, r.Date, r.AdCampaign, r.Spend, r.CreatedBy });
        return Results.Ok(new { from = start, to = end, campaigns, manual, total = rows.Sum(r => r.Spend) });
    }

    /// <summary>
    /// A CSV export from Google Ads, LinkedIn Campaign Manager or Meta Ads Manager, by day, in A$. Importing again
    /// replaces that platform's imported rows for the same days (hand-added rows are kept).
    /// </summary>
    private static async Task<IResult> ImportAdSpend(HttpRequest http, string? platform, bool? dryRun, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = Clean(platform, 20);
        if (p is null || p == AdPlatforms.Other || !AdPlatforms.All.Contains(p))
            return Bad("Choose the platform the export came from: Google Ads, LinkedIn or Meta.");
        if (http.ContentLength is > MaxImportBytes) return Bad("The file is too big. Import up to 2 MB at a time.");
        string text;
        using (var reader = new StreamReader(http.Body))
        {
            var buffer = new char[MaxImportBytes + 1];
            var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
            if (read > MaxImportBytes) return Bad("The file is too big. Import up to 2 MB at a time.");
            text = new string(buffer, 0, read);
        }
        var parsed = ResultsRules.ParseAdSpend(p, text);
        if (parsed.Rows.Count == 0)
            return Results.Problem(title: parsed.Problems.FirstOrDefault() ?? "Nothing to import.", statusCode: StatusCodes.Status400BadRequest,
                extensions: new Dictionary<string, object?> { ["problems"] = parsed.Problems });
        var first = parsed.Rows.Min(r => r.Date);
        var last = parsed.Rows.Max(r => r.Date);
        var replaced = await db.Set<AdSpendDay>().Where(s => s.Platform == p && s.Source == "import" && s.Date >= first && s.Date <= last)
            .ToListAsync(ct);
        var summary = new
        {
            dryRun = dryRun == true, platform = p, from = first, to = last, rows = parsed.Rows.Count,
            campaigns = parsed.Rows.Select(r => r.AdCampaign).Distinct().Count(), spend = parsed.Rows.Sum(r => r.Spend),
            replacedRows = replaced.Count, problems = parsed.Problems, skippedTotals = parsed.SkippedTotals,
        };
        if (dryRun == true) return Results.Ok(summary);
        if (parsed.Problems.Count > 0)
            return Results.Problem(title: "Fix these lines first: " + string.Join(" ", parsed.Problems.Take(3)),
                statusCode: StatusCodes.Status400BadRequest, extensions: new Dictionary<string, object?> { ["problems"] = parsed.Problems });
        var now = Now(clock);
        var by = StaffName(user);
        db.Set<AdSpendDay>().RemoveRange(replaced);
        foreach (var r in parsed.Rows)
            db.Set<AdSpendDay>().Add(new AdSpendDay
            {
                Platform = p, Date = r.Date, AdCampaign = r.AdCampaign, Spend = r.Spend, Impressions = r.Impressions,
                Clicks = r.Clicks, Source = "import", CreatedBy = by, CreatedUtc = now,
            });
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Import, p, AuditStatus.Success,
            $"{parsed.Rows.Count} rows {first:yyyy-MM-dd} to {last:yyyy-MM-dd}, {replaced.Count} replaced");
        return Results.Ok(summary);
    }

    private static async Task<IResult> AddAdSpend(AdSpendInput? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = Clean(request?.Platform, 20);
        if (p is null || !AdPlatforms.All.Contains(p)) return Bad("Choose a platform: Google Ads, LinkedIn, Meta or other.");
        if (request!.Date is not { } date) return Bad("Enter the day the money was spent.");
        if (date > DateOnly.FromDateTime(Now(clock)).AddDays(1)) return Bad("The day can't be in the future.");
        var name = Clean(request.AdCampaign, 300);
        if (name is null) return Bad("Enter the ad campaign's name.");
        if (request.Spend is not { } spend || spend <= 0 || spend > 10_000_000) return Bad("Enter the amount spent in A$.");
        var now = Now(clock);
        if (request.CampaignId is { } cid)
        {
            var (link, refused) = await LinkAsync(db, gate, p, name, cid, StaffName(user), now, ct);
            if (refused is not null) return refused;
            _ = link;
        }
        var row = new AdSpendDay
        {
            Platform = p, Date = date, AdCampaign = name, Spend = Math.Round(spend, 2), Source = "manual",
            CreatedBy = StaffName(user), CreatedUtc = now,
        };
        db.Set<AdSpendDay>().Add(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Manual, $"ad spend {row.Id}", AuditStatus.Success, $"{p} {date:yyyy-MM-dd}");
        return Results.Ok(new { row.Id, row.Platform, row.Date, row.AdCampaign, row.Spend });
    }

    private static async Task<IResult> DeleteAdSpend(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var row = await db.Set<AdSpendDay>().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (row is null) return NotFound("spend");
        if (row.Source != "manual") return Problem(StatusCodes.Status409Conflict, "Imported spend changes by importing the export again.");
        db.Set<AdSpendDay>().Remove(row);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Manual, $"ad spend {row.Id}", AuditStatus.Success, "delete");
        return Results.NoContent();
    }

    private static async Task<(AdCampaignLink? Link, IResult? Refused)> LinkAsync(BackOfficeDbContext db, ICampaignGate gate,
        string platform, string adCampaign, Guid campaignId, string by, DateTime now, CancellationToken ct)
    {
        string? name = null;
        if (await GateAsync(gate, campaignId, null, n => name = n, ct) is { } refused) return (null, refused);
        var key = adCampaign.ToLower();
        var link = await db.Set<AdCampaignLink>().FirstOrDefaultAsync(l => l.Platform == platform && l.AdCampaign.ToLower() == key, ct);
        if (link is null)
        {
            link = new AdCampaignLink { Platform = platform, AdCampaign = adCampaign, CreatedUtc = now };
            db.Set<AdCampaignLink>().Add(link);
        }
        link.CampaignId = campaignId;
        link.CampaignName = name;
        link.CreatedBy = by;
        return (link, null);
    }

    private static async Task<IResult> LinkAdCampaign(AdLinkInput? request, ClaimsPrincipal user, BackOfficeDbContext db,
        ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var p = Clean(request?.Platform, 20);
        var name = Clean(request?.AdCampaign, 300);
        if (p is null || !AdPlatforms.All.Contains(p) || name is null) return Bad("Choose the ad campaign to link.");
        if (request!.CampaignId is not { } cid)
        {
            var key = name.ToLower();
            db.Set<AdCampaignLink>().RemoveRange(await db.Set<AdCampaignLink>()
                .Where(l => l.Platform == p && l.AdCampaign.ToLower() == key).ToListAsync(ct));
        }
        else
        {
            var (_, refused) = await LinkAsync(db, gate, p, name, cid, StaffName(user), Now(clock), ct);
            if (refused is not null) return refused;
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Link, $"{p} ad campaign", AuditStatus.Success,
            request.CampaignId is { } c ? $"linked to campaign {c}" : "unlinked");
        return Results.NoContent();
    }

    private static async Task<IResult> LinkLeadToCampaign(Guid id, CampaignLinkInput? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var lead = await db.Set<Lead>().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (lead is null) return NotFound("lead");
        if (await GateAsync(gate, request?.CampaignId, null, _ => { }, ct) is { } refused) return refused;
        lead.CampaignId = request?.CampaignId;
        lead.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Link, $"lead {lead.Id}", AuditStatus.Success,
            lead.CampaignId is { } c ? $"campaign {c}" : "no campaign");
        return Results.NoContent();
    }

    private static async Task<IResult> LinkContentToCampaign(Guid id, CampaignLinkInput? request, ClaimsPrincipal user,
        BackOfficeDbContext db, ICampaignGate gate, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var d = await db.Set<ContentDraft>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound("content");
        if (await GateAsync(gate, request?.CampaignId, null, _ => { }, ct) is { } refused) return refused;
        d.CampaignId = request?.CampaignId;
        d.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, ResultsAuditActions.Link, $"content {d.Id}", AuditStatus.Success,
            d.CampaignId is { } c ? $"campaign {c}" : "no campaign");
        return Results.NoContent();
    }
}
