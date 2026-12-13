using System.Globalization;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

// The strategy planner: where customers come from and what they cost (attribution), against the growth target and ad
// spend, with plain rule-based suggestions for moving budget. Suggestions explain themselves and are labelled as
// suggestions; nothing moves money. Plus a month calendar of scheduled content and running campaigns.

public sealed record StrategyChannel(string Key, string Label, int Leads, int Customers, long MrrCents, decimal Spend,
    decimal? CacDollars, decimal? RoiPercent, decimal LeadShare, decimal CustomerShare, decimal SpendShare);

public sealed record StrategySuggestion(string Key, string Title, string Explanation, string Evidence, decimal? MonthlyAmount,
    string Confidence);

public sealed record StrategyCalendarEntry(DateOnly Date, string Kind, string Title, string? Channel, string Status, string? Link);

public static class StrategyRules
{
    /// <summary>Campaigns need this much spend in the period before they're compared.</summary>
    public const decimal MinSpend = 200m;

    /// <summary>The share of a costly campaign's monthly spend suggested for moving.</summary>
    public const decimal ShiftShare = 0.2m;

    public static List<StrategyChannel> Mix(AttributionReport report)
    {
        var leads = report.Channels.Sum(c => c.Leads);
        var customers = report.Channels.Sum(c => c.Customers);
        var spend = report.Channels.Sum(c => c.AdSpend);
        static decimal Share(decimal part, decimal all) => all <= 0 ? 0 : Math.Round(part * 100 / all, 1);
        return report.Channels.Select(c => new StrategyChannel(c.Key, c.Label, c.Leads, c.Customers, c.MrrCents, c.AdSpend,
                c.CacDollars, c.RoiPercent, Share(c.Leads, leads), Share(c.Customers, customers), Share(c.AdSpend, spend)))
            .ToList();
    }

    /// <summary>
    /// Rule-based suggestions. <paramref name="days"/> is the period length, to turn period spend into a month.
    /// <paramref name="neededPerMonth"/> and <paramref name="atPacePerMonth"/> come from the growth target.
    /// </summary>
    public static List<StrategySuggestion> Suggestions(AttributionReport report, int days, decimal? neededPerMonth,
        decimal? atPacePerMonth, ScorecardHold? hold = null)
    {
        var list = new List<StrategySuggestion>();

        // A failed go/no-go check holds spend: no suggestion to add budget until it's fixed (moving budget is still fine).
        if (hold is { Holding: true })
            list.Add(new("hold", "Hold spend: a go/no-go check failed", hold.Reason ?? "A strategy check failed.",
                $"Failing: {string.Join(", ", hold.Gates)}. See the Scorecard tab.", null, "high"));
        var perMonth = 30.4m / Math.Max(1, days);
        var totals = report.Totals;
        var avgMrr = totals.Customers > 0 ? totals.MrrCents / 100m / totals.Customers : (decimal?)null;

        // Attribution has to be good enough to act on.
        var allCustomers = report.Channels.Sum(c => c.Customers);
        if (allCustomers >= 3 && totals.UnattributedCustomers * 100m / allCustomers >= 40)
            list.Add(new("fix-attribution", "Fix attribution before moving budget",
                $"{totals.UnattributedCustomers} of {allCustomers} new customers have no known source, so channel costs below are " +
                "unreliable. Use tracked links (UTM tags) on every campaign and link ad campaigns on the Results tab.",
                $"{Math.Round(totals.UnattributedCustomers * 100m / allCustomers):0}% unattributed.", null, "high"));

        // Campaigns: from the most expensive per customer (or with spend and nothing to show) to the cheapest.
        var campaigns = report.Campaigns.Where(c => c.AdSpend >= MinSpend && c.CampaignId is not null).ToList();
        var best = campaigns.Where(c => c.Customers > 0).OrderBy(c => c.AdSpend / c.Customers).FirstOrDefault();
        var worst = campaigns.Where(c => c != best)
            .OrderByDescending(c => c.Customers == 0 ? decimal.MaxValue : c.AdSpend / c.Customers).ThenByDescending(c => c.AdSpend)
            .FirstOrDefault();
        if (best is not null && worst is not null &&
            (worst.Customers == 0 || worst.AdSpend / worst.Customers >= 1.5m * (best.AdSpend / best.Customers)))
        {
            var amount = Math.Round(worst.AdSpend * perMonth * ShiftShare, 0);
            var worstCost = worst.Customers == 0 ? $"${worst.AdSpend:N0} spend and no customers" : $"${worst.AdSpend / worst.Customers:N0} a customer";
            list.Add(new($"shift:{worst.Key}:{best.Key}", $"Move about ${amount:N0} a month from {worst.Label} to {best.Label}",
                $"{best.Label} wins customers at ${best.AdSpend / best.Customers:N0} each; {worst.Label} is at {worstCost}. " +
                $"Moving {ShiftShare:P0} of {worst.Label}'s spend tests whether the cheaper campaign keeps its cost as it grows. " +
                "Check again after a month.",
                $"{report.From:d MMM} to {report.To:d MMM}: {best.Label} {best.Customers} customers from ${best.AdSpend:N0}; " +
                $"{worst.Label} {worst.Customers} from ${worst.AdSpend:N0}.", amount, campaigns.Sum(c => c.Customers) >= 5 ? "medium" : "low"));
        }

        // Paid overall: does a customer pay back the ads within a year?
        var paid = report.Channels.FirstOrDefault(c => c.Key == AttributionChannels.Paid);
        if (paid is { AdSpend: > 0 } && paid.RoiPercent is < 0)
            list.Add(new("paid-negative", "Paid ads cost more than customers bring in their first year",
                $"First-year return on paid ads is {paid.RoiPercent:0}%. Trim the campaigns with the highest cost per customer " +
                "(see Ad changes) before adding budget.",
                $"${paid.AdSpend:N0} spend, {paid.Customers} customers, {MarketingEndpoints.Money(paid.MrrCents)} MRR.",
                Math.Round(paid.AdSpend * perMonth * ShiftShare, 0), "medium"));

        // The growth target: is there a gap, and what would closing it with paid ads cost at today's CAC?
        if (neededPerMonth is { } need && atPacePerMonth is { } pace && need > pace && hold is not { Holding: true })
        {
            var gap = need - pace;
            if (paid?.CacDollars is { } cac && paid.RoiPercent is >= 0)
                list.Add(new("target-gap", $"Close the target gap of {gap:0.#} customers a month",
                    $"At today's paid cost per customer (${cac:N0}), about ${gap * cac:N0} more a month in ads would close it, if the " +
                    "cost holds as spend grows (it usually rises). Increase in steps and watch cost per customer.",
                    $"Needed {need:0.#} a month; at pace {pace:0.#}. Paid ads return {paid.RoiPercent:0}% in the first year.",
                    Math.Round(gap * cac, 0), "low"));
            else
            {
                var organic = report.Channels.FirstOrDefault(c => c.Key == AttributionChannels.Organic);
                list.Add(new("target-gap", $"Close the target gap of {gap:0.#} customers a month",
                    organic is { Customers: > 0 }
                        ? $"Paid ads don't yet pay back, but organic search brought {organic.Customers} customers with no ad spend. " +
                          "Put the extra effort into content and SEO first."
                        : "There isn't a proven paid channel yet. Run a small, tracked test budget on one campaign before scaling.",
                    $"Needed {need:0.#} a month; at pace {pace:0.#}.", null, "low"));
            }
        }

        // A free channel doing most of the work deserves more effort.
        var topFree = report.Channels.Where(c => c.AdSpend == 0 && c.Key != AttributionRules.Unattributed && c.Customers > 0)
            .OrderByDescending(c => c.Customers).FirstOrDefault();
        if (topFree is not null && allCustomers > 0 && topFree.Customers * 100m / allCustomers >= 30)
            list.Add(new($"invest:{topFree.Key}", $"Keep investing in {topFree.Label}",
                $"{topFree.Label} brought {topFree.Customers} of {allCustomers} new customers without ad spend. Protect it: keep " +
                "publishing and refreshing the content that feeds it.",
                $"{Math.Round(topFree.Customers * 100m / allCustomers):0}% of customers" +
                (avgMrr is { } m ? $", about ${m:N0} MRR each." : "."), null, "medium"));
        return list;
    }
}

public static class StrategyPlanner
{
    public const int DefaultDays = 90;

    public static async Task<(AttributionReport Report, List<StrategySuggestion> Suggestions, GrowthTargetDto? Target, int Days)>
        BuildAsync(BackOfficeDbContext db, DateOnly? from, DateOnly? to, DateTime now, CancellationToken ct)
    {
        var end = to ?? DateOnly.FromDateTime(now);
        var start = from ?? end.AddDays(-(DefaultDays - 1));
        if (start > end) (start, end) = (end, start);
        var days = end.DayNumber - start.DayNumber + 1;
        var report = await MarketingEndpoints.BuildAttributionAsync(start, end, AttributionRules.FirstTouch, db, now, ct);
        GrowthTargetDto? target = null;
        try { target = await new GrowthTargetService(db).BuildAsync(now, ct); }
        catch (InvalidOperationException) { /* no forecast yet: plan without the target */ }
        var hold = await new ScorecardService(db).HoldAsync(now, ct);
        var suggestions = StrategyRules.Suggestions(report, days, target?.PerMonth.Customers, target?.NewCustomersPerMonthAtPace, hold);
        return (report, suggestions, target, days);
    }

    public static async Task<List<StrategyCalendarEntry>> CalendarAsync(BackOfficeDbContext db, int year, int month, CancellationToken ct)
    {
        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);
        var startUtc = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var endUtc = first.AddMonths(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var programs = await db.Set<MarketingProgram>().AsNoTracking()
            .Select(p => new { p.Id, p.Name, p.StartDate, p.EndDate, p.Status, p.Paused }).ToListAsync(ct);
        var names = programs.ToDictionary(p => p.Id, p => p.Name);
        var items = await db.Set<StudioItem>().AsNoTracking()
            .Where(i => (i.ScheduledUtc >= startUtc && i.ScheduledUtc < endUtc) || (i.PublishedUtc >= startUtc && i.PublishedUtc < endUtc))
            .Select(i => new { i.Id, i.ProgramId, i.Channel, i.Headline, i.PageTitle, i.Status, i.ScheduledUtc, i.PublishedUtc })
            .ToListAsync(ct);
        var list = new List<StrategyCalendarEntry>();
        foreach (var i in items)
        {
            var when = i.PublishedUtc ?? i.ScheduledUtc!.Value;
            var title = i.Headline ?? i.PageTitle ?? names.GetValueOrDefault(i.ProgramId) ?? "Content";
            list.Add(new(DateOnly.FromDateTime(when), "content", title, i.Channel,
                i.PublishedUtc is not null ? "published" : i.Status, $"#/marketing/board/{i.ProgramId}"));
        }
        foreach (var p in programs.Where(p => p.StartDate is not null && p.StartDate <= last && (p.EndDate ?? p.StartDate) >= first))
        {
            if (p.StartDate >= first) list.Add(new(p.StartDate!.Value, "campaign-start", $"{p.Name} starts", null,
                p.Paused ? "paused" : p.Status, $"#/marketing/programs/{p.Id}"));
            if (p.EndDate is { } e && e >= first && e <= last) list.Add(new(e, "campaign-end", $"{p.Name} ends", null,
                p.Paused ? "paused" : p.Status, $"#/marketing/programs/{p.Id}"));
        }
        var tests = await db.Set<AbTest>().AsNoTracking().Where(t => (t.StartedUtc >= startUtc && t.StartedUtc < endUtc) ||
            (t.EndedUtc >= startUtc && t.EndedUtc < endUtc)).Select(t => new { t.Id, t.Name, t.StartedUtc, t.EndedUtc, t.Status }).ToListAsync(ct);
        foreach (var t in tests)
        {
            if (t.StartedUtc is { } s && s >= startUtc && s < endUtc)
                list.Add(new(DateOnly.FromDateTime(s), "ab-test", $"A/B test “{t.Name}” starts", null, t.Status, $"#/marketing/ab-tests/{t.Id}"));
            if (t.EndedUtc is { } e && e >= startUtc && e < endUtc)
                list.Add(new(DateOnly.FromDateTime(e), "ab-test", $"A/B test “{t.Name}” ends", null, t.Status, $"#/marketing/ab-tests/{t.Id}"));
        }
        // The strategy roadmap's due dates and go/no-go checks.
        var roadmap = await db.Set<RoadmapItem>().AsNoTracking().Where(r => r.DueDate >= first && r.DueDate <= last)
            .Select(r => new { r.DueDate, r.Title, r.Status }).ToListAsync(ct);
        foreach (var r in roadmap)
            list.Add(new(r.DueDate!.Value, "roadmap", $"Due: {r.Title}", null, r.Status, "#/marketing/scorecard"));
        var gates = await db.Set<StrategyGate>().AsNoTracking().Where(g => g.CheckDate >= first && g.CheckDate <= last)
            .Select(g => new { g.CheckDate, g.Name, g.Decision }).ToListAsync(ct);
        foreach (var g in gates)
            list.Add(new(g.CheckDate, "gate", $"Go/no-go: {g.Name}", null, g.Decision ?? "scheduled", "#/marketing/scorecard"));
        return list.OrderBy(e => e.Date).ThenBy(e => e.Kind).ThenBy(e => e.Title).ToList();
    }

    /// <summary>Command centre: the budget-shift suggestion for this month, when there is one.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var (_, suggestions, _, _) = await BuildAsync(db, null, null, now, ct);
        var month = now.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return suggestions.Where(s => s.Key.StartsWith("shift:", StringComparison.Ordinal) || s.Key == "paid-negative")
            .Select(s => new RecommendationCandidate(AdsSources.BudgetShift, $"strategy:{s.Key}:{month}", "growth", s.Title,
                s.Explanation + " (A suggestion from the strategy planner; nothing changes on its own.)", s.Evidence,
                RecommendationImpacts.Medium, "none", false, true, "#/marketing/strategy"))
            .ToList();
    }
}

public static partial class MarketingEndpoints
{
    private static void MapStrategyEndpoints(RouteGroupBuilder view)
    {
        view.MapGet("/strategy", StrategyView);
        view.MapGet("/strategy/calendar", StrategyCalendar);
    }

    private static async Task<IResult> StrategyView(DateOnly? from, DateOnly? to, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct)
    {
        var now = Now(clock);
        var (report, suggestions, target, days) = await StrategyPlanner.BuildAsync(db, from, to, now, ct);
        var spend = await db.Set<AdSpendDay>().AsNoTracking().Where(s => s.Date >= report.From && s.Date <= report.To)
            .GroupBy(s => s.Platform).Select(g => new { platform = g.Key, spend = g.Sum(x => x.Spend) }).ToListAsync(ct);
        return Results.Ok(new
        {
            from = report.From, to = report.To, days, totals = report.Totals,
            channels = StrategyRules.Mix(report),
            campaigns = report.Campaigns.Where(c => c.AdSpend > 0 || c.Customers > 0),
            spendByPlatform = spend.OrderByDescending(s => s.spend),
            target = target is null ? null : new
            {
                target.TargetCustomers, target.TargetDate, target.ActiveCustomers, target.MonthsLeft,
                neededPerMonth = target.PerMonth.Customers, atPacePerMonth = target.NewCustomersPerMonthAtPace, target.Status,
            },
            suggestions,
            notes = new[]
            {
                "Suggestions follow fixed rules from the numbers shown (attribution, the growth target and ad spend). They're " +
                "suggestions only: nothing moves money. Dollar amounts are estimates.",
                "Channel costs use first-touch attribution. Ad spend all counts towards Paid ads; campaign costs need ad campaigns " +
                "linked on the Results tab.",
            },
        });
    }

    private static async Task<IResult> StrategyCalendar(string? month, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var (year, m) = (now.Year, now.Month);
        if (month is not null)
        {
            if (!DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                return Bad("Choose a month as YYYY-MM.");
            (year, m) = (d.Year, d.Month);
        }
        var entries = await StrategyPlanner.CalendarAsync(db, year, m, ct);
        return Results.Ok(new { month = $"{year:0000}-{m:00}", entries });
    }
}
