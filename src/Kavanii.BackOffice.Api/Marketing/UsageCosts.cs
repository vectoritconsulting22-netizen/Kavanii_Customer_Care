using System.Security.Claims;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// Usage and cost: what AI, images, SMS and email used this month, priced with the unit prices staff enter (from their
// own invoices), with monthly caps. Without a price there's no estimate: nothing is made up. SMS and email caps stop
// marketing sends; AI and image caps raise alerts (AI tokens also have the hard Ai:MonthlyTokenBudget).

public static class UsageCategories
{
    public const string Ai = "ai";
    public const string Images = "images";
    public const string Sms = "sms";
    public const string Email = "email";
    public const string SeoData = "seo-data";
    public static readonly string[] All = [Ai, Images, Sms, Email];

    public static string Label(string c) => c switch
    {
        Ai => "AI text", Images => "AI images", Sms => "SMS", Email => "Email", SeoData => "SEO data", _ => c,
    };
}

/// <summary>Unit prices (AUD, excluding GST) and monthly caps (AUD). Singleton row, Id 1.</summary>
public sealed class UsageCostSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;

    public decimal? AiInputPerMillion { get; set; }
    public decimal? AiOutputPerMillion { get; set; }
    public decimal? ImagePrice { get; set; }
    public decimal? SmsPerSegment { get; set; }
    public decimal? EmailPerThousand { get; set; }

    public decimal? AiCap { get; set; }
    public decimal? ImagesCap { get; set; }
    public decimal? SmsCap { get; set; }
    public decimal? EmailCap { get; set; }

    /// <summary>Alert at this share of a cap (percent).</summary>
    public int AlertPercent { get; set; } = 80;

    /// <summary>"category:yyyy-MM" entries already alerted, so each alert goes once a month.</summary>
    public string Alerted { get; set; } = "";

    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    public decimal? CapOf(string category) => category switch
    {
        UsageCategories.Ai => AiCap, UsageCategories.Images => ImagesCap, UsageCategories.Sms => SmsCap,
        UsageCategories.Email => EmailCap, _ => null,
    };
}

public sealed class UsageCostSettingsConfiguration : IEntityTypeConfiguration<UsageCostSettings>
{
    public void Configure(EntityTypeBuilder<UsageCostSettings> e)
    {
        e.ToTable("MarketingUsageCosts");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        foreach (var p in new[] { nameof(UsageCostSettings.AiInputPerMillion), nameof(UsageCostSettings.AiOutputPerMillion),
                     nameof(UsageCostSettings.ImagePrice), nameof(UsageCostSettings.SmsPerSegment),
                     nameof(UsageCostSettings.EmailPerThousand), nameof(UsageCostSettings.AiCap), nameof(UsageCostSettings.ImagesCap),
                     nameof(UsageCostSettings.SmsCap), nameof(UsageCostSettings.EmailCap) })
            e.Property<decimal?>(p).HasPrecision(12, 4);
        e.Property(x => x.Alerted).HasMaxLength(400).IsRequired();
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

/// <summary>One category this month: the measured units and, when priced, the estimate.</summary>
public sealed record UsageLine(string Category, string Label, string Units, long Quantity, long? Quantity2, decimal? Cost,
    decimal? Cap, int? CapPercent, bool Priced, string Basis);

public static partial class UsageCosts
{
    /// <summary>What was used since the start of the Sydney month (raw counts; never estimated).</summary>
    public sealed record Usage(long InputTokens, long OutputTokens, long Images, long SmsSegments, long Emails,
        long SeoDataCalls = 0, decimal SeoDataUsd = 0);

    public static async Task<Usage> MeasureAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var from = AiUsageLog.MonthStartUtc(now);
        var text = await db.Set<AiUsage>().AsNoTracking()
            .Where(u => u.Utc >= from && u.Purpose != AiPurposes.MarketingImage)
            .GroupBy(_ => 1).Select(g => new { In = g.Sum(u => (long)u.InputTokens), Out = g.Sum(u => (long)u.OutputTokens) })
            .FirstOrDefaultAsync(ct);
        var images = await db.Set<AiUsage>().AsNoTracking()
            .CountAsync(u => u.Utc >= from && u.Purpose == AiPurposes.MarketingImage && u.Ok, ct);
        // Only messages that really left (sent); simulated ones cost nothing.
        var sent = db.Set<MarketingMessage>().AsNoTracking()
            .Where(m => m.Status == MessageStatuses.Sent && m.SentUtc >= from);
        var segments = await sent.Where(m => m.Channel == "sms").SumAsync(m => (long)Math.Max(1, m.Segments), ct);
        var emails = await sent.CountAsync(m => m.Channel == "email", ct);
        var seo = await SeoDataUsage.MeasureAsync(db, from, ct);
        return new Usage(text?.In ?? 0, text?.Out ?? 0, images, segments, emails, seo.Calls, seo.Usd);
    }

    public static List<UsageLine> Lines(Usage u, UsageCostSettings s, decimal? audPerUsd = null)
    {
        decimal? Round(decimal? v) => v is null ? null : Math.Round(v.Value, 2);
        int? Pct(decimal? cost, decimal? cap) => cost is null || cap is not > 0 ? null : (int)Math.Floor(cost.Value * 100 / cap.Value);

        var aiPriced = s.AiInputPerMillion is not null && s.AiOutputPerMillion is not null;
        var ai = aiPriced ? Round(u.InputTokens / 1_000_000m * s.AiInputPerMillion!.Value + u.OutputTokens / 1_000_000m * s.AiOutputPerMillion!.Value) : null;
        var img = s.ImagePrice is { } ip ? Round(u.Images * ip) : null;
        var sms = s.SmsPerSegment is { } sp ? Round(u.SmsSegments * sp) : null;
        var email = s.EmailPerThousand is { } ep ? Round(u.Emails / 1000m * ep) : null;
        return
        [
            new(UsageCategories.Ai, UsageCategories.Label(UsageCategories.Ai), "tokens in / out", u.InputTokens, u.OutputTokens, ai,
                s.AiCap, Pct(ai, s.AiCap), aiPriced, "Tokens recorded for every AI call × your price per million."),
            new(UsageCategories.Images, UsageCategories.Label(UsageCategories.Images), "images", u.Images, null, img, s.ImagesCap,
                Pct(img, s.ImagesCap), s.ImagePrice is not null, "Images made × your price per image."),
            new(UsageCategories.Sms, UsageCategories.Label(UsageCategories.Sms), "segments", u.SmsSegments, null, sms, s.SmsCap,
                Pct(sms, s.SmsCap), s.SmsPerSegment is not null, "Marketing SMS parts really sent × your price per part."),
            new(UsageCategories.Email, UsageCategories.Label(UsageCategories.Email), "emails", u.Emails, null, email, s.EmailCap,
                Pct(email, s.EmailCap), s.EmailPerThousand is not null, "Marketing emails really sent × your price per thousand."),
            SeoDataUsage.Line(u, audPerUsd),
        ];
    }

    public static async Task<UsageCostSettings> LoadAsync(BackOfficeDbContext db, CancellationToken ct) =>
        await db.Set<UsageCostSettings>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == UsageCostSettings.SingletonId, ct)
        ?? new UsageCostSettings();

    /// <summary>
    /// Why a marketing send in <paramref name="category"/> (sms or email) must wait: this month's priced cost has reached
    /// its cap. Null when there's no cap or price, or it's under.
    /// </summary>
    public static async Task<string?> CapReachedAsync(BackOfficeDbContext db, string category, DateTime now, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        if (s.CapOf(category) is not > 0) return null;
        var line = Lines(await MeasureAsync(db, now, ct), s).First(l => l.Category == category);
        return line.Cost >= line.Cap
            ? $"The monthly {line.Label} cap (${line.Cap:0.00}) is reached; sends resume next month or when the cap is raised."
            : null;
    }

    /// <summary>Categories at or over the alert share of their cap.</summary>
    public static List<UsageLine> OverAlert(IEnumerable<UsageLine> lines, int alertPercent) =>
        lines.Where(l => l.CapPercent >= alertPercent).ToList();

    /// <summary>Emails the automation alert address once a month per category that passes the alert share. Daily job.</summary>
    public static async Task<int> AlertAsync(BackOfficeDbContext db, IEmailSender email, DateTime now, CancellationToken ct)
    {
        var s = await db.Set<UsageCostSettings>().FirstOrDefaultAsync(x => x.Id == UsageCostSettings.SingletonId, ct);
        if (s is null) return 0;
        var month = $"{now:yyyy-MM}";
        var over = OverAlert(Lines(await MeasureAsync(db, now, ct), s), s.AlertPercent)
            .Where(l => !s.Alerted.Split(',').Contains($"{l.Category}:{month}")).ToList();
        if (over.Count == 0) return 0;
        var to = (await Automation.LoadAsync(db, ct)).AlertEmail;
        if (to is { Length: > 0 })
            await email.SendAsync(new OutboundEmail(to, null, "Back Office usage alert",
                "These costs this month are near or over their cap:\n\n" +
                string.Join("\n", over.Select(l => $"- {l.Label}: ${l.Cost:0.00} of ${l.Cap:0.00} ({l.CapPercent}%)")) +
                "\n\nEstimates use the prices in Command centre → Usage and cost. SMS and email sends stop at 100%.",
                $"<usage-{Guid.NewGuid():N}@backoffice>", null), ct);
        // Keep only this month's markers.
        s.Alerted = string.Join(",", s.Alerted.Split(',', StringSplitOptions.RemoveEmptyEntries).Where(x => x.EndsWith(month))
            .Concat(over.Select(l => $"{l.Category}:{month}")));
        await db.SaveChangesAsync(ct);
        return over.Count;
    }

    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var s = await LoadAsync(db, ct);
        var month = $"{now:yyyy-MM}";
        return OverAlert(Lines(await MeasureAsync(db, now, ct), s), s.AlertPercent)
            .Select(l => new RecommendationCandidate(RecommendationSources.UsageCap, $"usage:{l.Category}:{month}", "operations",
                l.CapPercent >= 100 ? $"{l.Label} has reached its monthly cap" : $"{l.Label} is at {l.CapPercent}% of its monthly cap",
                l.Category is UsageCategories.Sms or UsageCategories.Email
                    ? "Marketing sends in this channel stop at the cap. Raise the cap or wait for next month."
                    : "Check what's using it, or raise the cap.",
                $"${l.Cost:0.00} of ${l.Cap:0.00} this month ({l.Quantity:N0} {l.Units}). Estimate from your unit prices.",
                l.CapPercent >= 100 ? RecommendationImpacts.High : RecommendationImpacts.Medium, "none", false, true,
                "#/marketing/usage", Urgency: l.CapPercent >= 100 ? 2 : 1))
            .ToList();
    }
}

// ---------- Endpoints ----------

public sealed record UsageSettingsRequest(decimal? AiInputPerMillion, decimal? AiOutputPerMillion, decimal? ImagePrice,
    decimal? SmsPerSegment, decimal? EmailPerThousand, decimal? AiCap, decimal? ImagesCap, decimal? SmsCap, decimal? EmailCap,
    int? AlertPercent);

public static partial class MarketingEndpoints
{
    private static void MapUsageEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/usage", GetUsage);
        manage.MapPut("/usage", PutUsage);
    }

    private static async Task<IResult> GetUsage(ClaimsPrincipal user, BackOfficeDbContext db, IConfiguration config,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var s = await UsageCosts.LoadAsync(db, ct);
        var usage = await UsageCosts.MeasureAsync(db, now, ct);
        var lines = UsageCosts.Lines(usage, s, DataForSeoSettings.From(config).AudPerUsd);
        var budget = config.GetValue<long>("Ai:MonthlyTokenBudget");
        return Results.Ok(new
        {
            monthStartUtc = AiUsageLog.MonthStartUtc(now),
            lines,
            total = lines.All(l => l.Cost is null) ? (decimal?)null : lines.Sum(l => l.Cost ?? 0),
            unpriced = lines.Where(l => !l.Priced).Select(l => l.Label),
            settings = new
            {
                s.AiInputPerMillion, s.AiOutputPerMillion, s.ImagePrice, s.SmsPerSegment, s.EmailPerThousand, s.AiCap,
                s.ImagesCap, s.SmsCap, s.EmailCap, s.AlertPercent, s.UpdatedBy, s.UpdatedUtc,
            },
            aiTokenBudget = budget > 0 ? budget : (long?)null,
            canManage = CanManage(user),
            note = "Quantities are counted from the Back Office's own records. Dollar figures are estimates: quantity × the " +
                   "unit price you enter (AUD, ex GST). Check them against your provider invoices.",
        });
    }

    private static async Task<IResult> PutUsage(UsageSettingsRequest r, ClaimsPrincipal user, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        decimal?[] money = [r.AiInputPerMillion, r.AiOutputPerMillion, r.ImagePrice, r.SmsPerSegment, r.EmailPerThousand,
            r.AiCap, r.ImagesCap, r.SmsCap, r.EmailCap];
        if (money.Any(v => v is < 0 or > 1_000_000)) return Bad("Prices and caps are 0 to 1,000,000 dollars.");
        if (r.AlertPercent is < 10 or > 100) return Bad("Alert at 10% to 100% of a cap.");
        var s = await db.Set<UsageCostSettings>().FirstOrDefaultAsync(x => x.Id == UsageCostSettings.SingletonId, ct);
        if (s is null) db.Set<UsageCostSettings>().Add(s = new UsageCostSettings());
        s.AiInputPerMillion = r.AiInputPerMillion;
        s.AiOutputPerMillion = r.AiOutputPerMillion;
        s.ImagePrice = r.ImagePrice;
        s.SmsPerSegment = r.SmsPerSegment;
        s.EmailPerThousand = r.EmailPerThousand;
        s.AiCap = r.AiCap;
        s.ImagesCap = r.ImagesCap;
        s.SmsCap = r.SmsCap;
        s.EmailCap = r.EmailCap;
        s.AlertPercent = r.AlertPercent ?? s.AlertPercent;
        s.UpdatedBy = StaffName(user);
        s.UpdatedUtc = Now(clock);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, "marketing.usage.settings", "usage and cost", AuditStatus.Success, null);
        return Results.NoContent();
    }
}
