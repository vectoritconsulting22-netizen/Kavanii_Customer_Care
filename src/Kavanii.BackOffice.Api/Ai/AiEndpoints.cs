using System.Globalization;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Ai;

public sealed record AiProviderStatusDto(string Name, string Location, bool AustralianHosted, bool Configured, string Model);

/// <param name="CustomerSensitive">True for every feature that must stay in Australia (D15).</param>
/// <param name="DataClass"><see cref="AiDataClasses"/>: australia-only or public-marketing.</param>
public sealed record AiFeatureStatusDto(string Purpose, bool On, bool CustomerSensitive, long MonthlyTokenBudget,
    long UsedThisMonth, string DataClass = AiDataClasses.AustraliaOnly, string? Sends = null);

/// <param name="SensitiveProvider">Where customer-sensitive requests go; null = nowhere (those features are off).</param>
public sealed record AiStatusDto(bool Configured, string Model, string? DefaultProvider, string? SensitiveProvider,
    string? DefaultRoute, IReadOnlyList<AiProviderStatusDto> Providers, IReadOnlyList<AiFeatureStatusDto> Features,
    DateTime MonthStartUtc, string Note, string? GrowthRoute = null, string? GrowthProvider = null,
    IReadOnlyList<string>? AllowedRegions = null, IReadOnlyList<string>? IgnoredRegions = null);

public sealed record AiUsageRowDto(string Purpose, string Provider, int Calls, int Failed, long InputTokens,
    long OutputTokens);

public sealed record AiUsageDto(string Month, DateTime FromUtc, DateTime ToUtc, long TotalTokens,
    IReadOnlyList<AiUsageRowDto> Rows);

/// <summary>AI settings and usage for Admins and Platform Owners. Settings are read-only here (they live in configuration).</summary>
public static class AiEndpoints
{
    /// <summary>
    /// Features this server treats as customer-sensitive (Australian-hosted only). Since D15 that's every feature except
    /// the ones marked as public marketing information; this list names the support and insights ones for older callers.
    /// </summary>
    public static readonly HashSet<string> SensitivePurposes =
    [
        AiPurposes.Triage, AiPurposes.KnowledgeDraft, AiPurposes.ChatAgent, AiPurposes.TicketAnswer, AiPurposes.InsightsAsk,
        AiPurposes.CustomerHealth, AiPurposes.SalesFollowUp, AiPurposes.BackofficeHelp,
    ];

    public static void MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai").WithTags("AI").RequireAuthorization(Perms.Policy(Perms.AiAdminView));
        group.MapGet("/status", Status);
        group.MapGet("/usage", Usage);
    }

    private static async Task<IResult> Status(AiRouter router, AiOptions options, AiUsageLog usage,
        BackOfficeDbContext db, CancellationToken ct)
    {
        var from = AiUsageLog.MonthStartUtc(usage.Now);
        var used = await db.Set<AiUsage>().AsNoTracking().Where(u => u.Utc >= from)
            .GroupBy(u => u.Purpose)
            .Select(g => new { g.Key, Tokens = g.Sum(u => (long)u.InputTokens + u.OutputTokens) })
            .ToDictionaryAsync(x => x.Key, x => x.Tokens, ct);
        var features = options.Features()
            .Select(f => new AiFeatureStatusDto(f.Key, f.Value, router.MustStayInAustralia(false, f.Key),
                options.MonthlyTokenBudget(f.Key), used.GetValueOrDefault(f.Key),
                router.MustStayInAustralia(false, f.Key) ? AiDataClasses.AustraliaOnly
                : options.WebsiteChatOffshore(f.Key) ? AiDataClasses.WebsiteVisitor : AiDataClasses.PublicMarketing,
                AiPurposeCatalogue.Find(f.Key)?.Sends))
            .ToList();
        var sensitive = router.Choose(customerSensitive: true);
        var normal = router.Choose(customerSensitive: false);
        var growth = router.Choose(customerSensitive: false, AiPurposes.MarketingStudio);
        var note = sensitive is null
            ? "Features that use customer, financial or support information stay off until Amazon Bedrock in an " +
              "allowed Australian region is set up (Ai:Bedrock:*, Ai:AllowedRegions). They are never sent outside Australia."
            : $"Customer, financial and support information goes only to {sensitive.Location}. Only public marketing " +
              "features and the website chat may use AI outside Australia. Everything sent is redacted first.";
        return Results.Ok(new AiStatusDto(router.IsConfigured, options.Model, options.DefaultProvider, sensitive?.Name,
            normal?.Name,
            router.Providers.Select(p => new AiProviderStatusDto(p.Name, p.Location, p.AustralianHosted, p.IsConfigured,
                p.Model)).ToList(),
            features, from, note, growth?.Name, options.GrowthProvider, options.AllowedRegions, options.IgnoredRegions));
    }

    /// <summary>Token use by feature and provider for a month (<c>?month=2026-12</c>, Sydney months; default this month).</summary>
    private static async Task<IResult> Usage(string? month, AiUsageLog usage, BackOfficeDbContext db,
        CancellationToken ct)
    {
        var from = AiUsageLog.MonthStartUtc(usage.Now);
        if (!string.IsNullOrWhiteSpace(month))
        {
            if (!DateTime.TryParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["month"] = ["Use the form 2026-12."] });
            from = AiUsageLog.MonthStartUtc(new DateTime(m.Year, m.Month, 15, 0, 0, 0, DateTimeKind.Utc));
        }
        var to = AiUsageLog.MonthStartUtc(from.AddDays(40));
        var rows = await db.Set<AiUsage>().AsNoTracking().Where(u => u.Utc >= from && u.Utc < to)
            .GroupBy(u => new { u.Purpose, u.Provider })
            .Select(g => new AiUsageRowDto(g.Key.Purpose, g.Key.Provider, g.Count(), g.Count(u => !u.Ok),
                g.Sum(u => (long)u.InputTokens), g.Sum(u => (long)u.OutputTokens)))
            .ToListAsync(ct);
        rows = rows.OrderBy(r => r.Purpose).ThenBy(r => r.Provider).ToList();
        var label = Support.SupportHours.FindZone("Australia/Sydney") is { } tz
            ? TimeZoneInfo.ConvertTimeFromUtc(from.AddHours(12), tz).ToString("yyyy-MM", CultureInfo.InvariantCulture)
            : from.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        return Results.Ok(new AiUsageDto(label, from, to, rows.Sum(r => r.InputTokens + r.OutputTokens), rows));
    }
}
