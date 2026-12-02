using System.Globalization;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One day's spend for one ad campaign, parsed from an export.</summary>
public sealed record AdSpendRow(DateOnly Date, string AdCampaign, decimal Spend, long? Impressions, long? Clicks);

public sealed record AdSpendParse(IReadOnlyList<AdSpendRow> Rows, IReadOnlyList<string> Problems, int SkippedTotals);

/// <summary>
/// Reading ad platform exports and the results sums. Exports are by day, in A$: Google Ads (Reports, "Day" and
/// "Campaign" columns), LinkedIn Campaign Manager (Campaign performance, time breakdown daily) and Meta Ads Manager
/// (Export table, breakdown by day). Title and date-range rows above the header and total rows are skipped.
/// </summary>
public static class ResultsRules
{
    private static readonly string[] DateColumns = ["day", "date", "start date (in utc)", "start date", "reporting starts"];
    private static readonly string[] CampaignColumns = ["campaign", "campaign name", "campaign group name"];
    private static readonly string[] ImpressionColumns = ["impr.", "impressions", "impr"];
    private static readonly string[] ClickColumns = ["clicks", "link clicks", "clicks (all)"];
    private static readonly string[] CurrencyColumns = ["currency", "currency code"];

    private static bool IsSpend(string h) =>
        h is "cost" or "spend" or "total spent" or "amount spent" or "cost (aud)" or "spend (aud)" or "total spent (aud)" ||
        h.StartsWith("amount spent (") || h.StartsWith("cost (") || h.StartsWith("total spent (");

    public static AdSpendParse ParseAdSpend(string platform, string text)
    {
        var rows = EngageRules.ParseCsv(text);
        var problems = new List<string>();
        // The header is the first row with a date, a campaign and a spend column (title rows come before it).
        var headerAt = rows.FindIndex(r =>
        {
            var h = r.Select(Norm).ToList();
            return h.Any(DateColumns.Contains) && h.Any(CampaignColumns.Contains) && h.Any(IsSpend);
        });
        if (headerAt < 0)
            return new AdSpendParse([], [PlatformHint(platform)], 0);
        var header = rows[headerAt].Select(Norm).ToList();
        // Meta: "Day" when broken down by day; otherwise "Reporting starts" works only when each row is one day.
        var date = header.FindIndex(h => h is "day" or "date");
        if (date < 0) date = header.FindIndex(DateColumns.Contains);
        var ends = header.IndexOf("reporting ends");
        var campaign = header.FindIndex(CampaignColumns.Contains);
        var spend = header.FindIndex(IsSpend);
        var impressions = header.FindIndex(ImpressionColumns.Contains);
        var clicks = header.FindIndex(ClickColumns.Contains);
        var currency = header.FindIndex(CurrencyColumns.Contains);
        var spendHeader = header[spend];
        if (spendHeader.Contains('(') && !spendHeader.Contains("aud"))
            return new AdSpendParse([], ["This export isn't in Australian dollars. Export it in A$ (AUD)."], 0);
        var monthFirst = platform == AdPlatforms.LinkedIn;

        var parsed = new List<AdSpendRow>();
        var totals = 0;
        for (var r = headerAt + 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string Get(int i) => i >= 0 && i < row.Count ? row[i].Trim() : "";
            var name = Get(campaign);
            var dayText = Get(date);
            if (IsTotal(name) || IsTotal(dayText) || IsTotal(Get(0)) || (name.Length == 0 && dayText.Length == 0)) { totals++; continue; }
            if (name.Length == 0 || name == "--") { totals++; continue; }
            var day = EngageRules.ParseDay(dayText, monthFirst);
            if (day is null) { problems.Add($"Line {r + 1}: \"{dayText}\" isn't a date."); continue; }
            if (ends >= 0 && date != header.IndexOf("day") && EngageRules.ParseDay(Get(ends), monthFirst) is { } end && end != day)
            {
                problems.Add("Each row must be one day. In Ads Manager, choose Breakdown > By time > Day, then export again.");
                break;
            }
            if (currency >= 0 && Get(currency) is { Length: > 0 } cur && !cur.Equals("AUD", StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"Line {r + 1}: spend is in {cur}. Export it in A$ (AUD).");
                continue;
            }
            if (Money(Get(spend)) is not { } amount) { problems.Add($"Line {r + 1}: \"{Get(spend)}\" isn't an amount."); continue; }
            parsed.Add(new AdSpendRow(day.Value, name.Length > 300 ? name[..300] : name, amount, Count(Get(impressions)),
                Count(Get(clicks))));
        }
        if (parsed.Count == 0 && problems.Count == 0) problems.Add("There are no daily rows under the header.");
        // The same campaign and day twice (for example split by network) are added together.
        var merged = parsed.GroupBy(x => (x.Date, x.AdCampaign))
            .Select(g => new AdSpendRow(g.Key.Date, g.Key.AdCampaign, g.Sum(x => x.Spend),
                g.Any(x => x.Impressions is not null) ? g.Sum(x => x.Impressions ?? 0) : null,
                g.Any(x => x.Clicks is not null) ? g.Sum(x => x.Clicks ?? 0) : null))
            .OrderBy(x => x.Date).ThenBy(x => x.AdCampaign).ToList();
        return new AdSpendParse(merged, problems.Take(20).ToList(), totals);
    }

    private static string PlatformHint(string platform) => platform switch
    {
        AdPlatforms.GoogleAds => "Couldn't find the header. In Google Ads, open Campaigns, add the \"Day\" segment (Segment > Time > Day) and download as CSV.",
        AdPlatforms.LinkedIn => "Couldn't find the header. In Campaign Manager, export the campaign performance report with the time breakdown set to Daily.",
        AdPlatforms.Meta => "Couldn't find the header. In Ads Manager, choose Breakdown > By time > Day, then Export table data as CSV.",
        _ => "Couldn't find the header. The file needs date, campaign and cost (or amount spent) columns.",
    };

    private static string Norm(string h) => h.Trim().Trim('﻿').ToLowerInvariant();

    private static bool IsTotal(string text) => text.StartsWith("total", StringComparison.OrdinalIgnoreCase);

    /// <summary>"A$1,234.50", "$1,234.50", "1 234,50"? No: Australian exports use "." for cents. "--" and "" are 0.</summary>
    public static decimal? Money(string? text)
    {
        var t = (text ?? "").Trim();
        if (t is "" or "--" or "-" or "—") return 0m;
        t = t.Replace("AUD", "", StringComparison.OrdinalIgnoreCase).Replace("A$", "").Replace("$", "").Replace(",", "")
            .Replace(" ", "").Replace(" ", "");
        var negative = t.StartsWith('(') && t.EndsWith(')');
        if (negative) t = t[1..^1];
        if (!decimal.TryParse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v))
            return null;
        v = Math.Round(negative ? -v : v, 2);
        return v < 0 ? null : v;
    }

    private static long? Count(string text)
    {
        var t = text.Replace(",", "").Replace(" ", "").Trim();
        if (t is "" or "--") return null;
        return decimal.TryParse(t, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? (long)v : null;
    }

    /// <summary>Spend divided by a count, to the cent. Null when nothing was spent or there's nothing to divide by.</summary>
    public static decimal? CostPer(decimal spend, int count) =>
        count <= 0 || spend <= 0 ? null : Math.Round(spend / count, 2, MidpointRounding.AwayFromZero);

    /// <summary>A share as a percentage with one decimal place. Null when nothing was sent.</summary>
    public static double? Rate(int part, int whole) => whole <= 0 ? null : Math.Round(100.0 * part / whole, 1);

    /// <summary>
    /// Leads have no separate MQL stage, so "MQL or better" means the lead got past first contact: demo booked, trial
    /// or won (including leads that became customers).
    /// </summary>
    public static readonly string[] QualifiedStatuses = [LeadStatuses.DemoBooked, LeadStatuses.Trial, LeadStatuses.Won];

    /// <summary>MQL or better: the MQL/SQL stage, a later sales status, or already a customer.</summary>
    public static bool IsQualified(string? stage, string status, Guid? linkedAccountId) =>
        stage is LeadStages.Mql or LeadStages.Sql || QualifiedStatuses.Contains(status) || linkedAccountId is not null;

    public static bool IsQualified(Lead l) => QualifiedStatuses.Contains(l.Status) || l.LinkedAccountId is not null;
}
