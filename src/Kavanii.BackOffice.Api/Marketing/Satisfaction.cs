using System.Globalization;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// The NPS link (contract v12, section 13): Kavanii sends each practice's in-app satisfaction rating (0–10). Promoters
// (9–10) become "ask for a referral and a review" actions; detractors (0–6) become "call them" actions for customer
// success. The scorecard shows the net promoter score. Business feedback only: no patient data.

public sealed class SatisfactionRating
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AccountId { get; set; }
    public Guid PracticeId { get; set; }

    /// <summary>0 to 10.</summary>
    public int Score { get; set; }

    /// <summary>What the person wrote with the rating, if anything (up to 1,000 characters).</summary>
    public string? Comment { get; set; }

    /// <summary>Kavanii's id for the rating, so a resend doesn't count twice.</summary>
    public string? ExternalId { get; set; }

    /// <summary>The rater's role in the practice (owner, practice manager, practitioner, reception), when Kavanii knows it.</summary>
    public string? RaterRole { get; set; }

    public DateTime RatedUtc { get; set; }
    public DateTime ReceivedUtc { get; set; }
}

public sealed class SatisfactionRatingConfiguration : IEntityTypeConfiguration<SatisfactionRating>
{
    public void Configure(EntityTypeBuilder<SatisfactionRating> e)
    {
        e.ToTable("SatisfactionRatings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Comment).HasMaxLength(1000);
        e.Property(x => x.ExternalId).HasMaxLength(100);
        e.Property(x => x.RaterRole).HasMaxLength(40);
        e.HasIndex(x => new { x.PracticeId, x.ExternalId }).IsUnique().HasFilter("\"ExternalId\" IS NOT NULL");
        e.HasIndex(x => x.RatedUtc);
        e.HasIndex(x => x.AccountId);
    }
}

public sealed record SatisfactionRequest(int? Score, string? Comment, DateTime? RatedUtc, string? RatingId, string? Role);

public sealed record NpsResult(int Responses, int Promoters, int Passives, int Detractors, decimal? Score);

public static class SatisfactionRules
{
    public const int PromoterFrom = 9, DetractorTo = 6;

    /// <summary>How long a promoter or detractor stays an action in the command centre.</summary>
    public const int ActionDays = 30;

    public static string Band(int score) => score >= PromoterFrom ? "promoter" : score <= DetractorTo ? "detractor" : "passive";

    /// <summary>NPS from each practice's latest rating: % promoters − % detractors, −100 to 100.</summary>
    public static NpsResult Nps(IEnumerable<int> scores)
    {
        var list = scores.ToList();
        if (list.Count == 0) return new NpsResult(0, 0, 0, 0, null);
        int p = list.Count(s => s >= PromoterFrom), d = list.Count(s => s <= DetractorTo);
        return new NpsResult(list.Count, p, list.Count - p - d, d, Math.Round((p - d) * 100m / list.Count, 0));
    }

    /// <summary>NPS over ratings since a time, counting each practice's latest rating once.</summary>
    public static async Task<NpsResult> NpsAsync(BackOfficeDbContext db, DateTime since, CancellationToken ct)
    {
        var rows = await db.Set<SatisfactionRating>().AsNoTracking().Where(r => r.RatedUtc >= since)
            .Select(r => new { r.AccountId, r.Score, r.RatedUtc }).ToListAsync(ct);
        return Nps(rows.GroupBy(r => r.AccountId).Select(g => g.OrderByDescending(r => r.RatedUtc).First().Score));
    }

    /// <summary>Command centre: ask recent promoters for a referral and a review; call recent detractors.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-ActionDays);
        var rows = await db.Set<SatisfactionRating>().AsNoTracking().Where(r => r.RatedUtc >= since).ToListAsync(ct);
        if (rows.Count == 0) return [];
        var latest = rows.GroupBy(r => r.AccountId).Select(g => g.OrderByDescending(r => r.RatedUtc).First()).ToList();
        var ids = latest.Select(r => r.AccountId).ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.PracticeName, a.Status }).ToDictionaryAsync(a => a.Id, ct);
        var referralsOn = (await Referrals.ReferralSettings.ReadAsync(db, ct)).Enabled;
        var list = new List<RecommendationCandidate>();
        foreach (var r in latest.OrderByDescending(r => r.RatedUtc).Take(CommandCentre.MaxPerSource))
        {
            if (!accounts.TryGetValue(r.AccountId, out var a)) continue;
            var comment = string.IsNullOrWhiteSpace(r.Comment) ? "" : $" They wrote: “{(r.Comment.Length <= 300 ? r.Comment : r.Comment[..300] + "…")}”";
            if (r.Score >= PromoterFrom && BillingStatuses.PayingStatuses.Contains(a.Status))
                list.Add(new(RecommendationSources.PromoterAsk, $"promoter-ask:{r.Id}", "growth",
                    $"Ask {a.PracticeName} for {(referralsOn ? "a referral and " : "")}a Google review",
                    $"They rated Kavanii {r.Score}/10 on {r.RatedUtc:d MMM yyyy}, the best moment to ask." +
                    (referralsOn ? " Their referral code is on their customer page." : ""),
                    (r.RaterRole is null ? "" : $"Rated by the {r.RaterRole.Replace('-', ' ')}.") + comment,
                    RecommendationImpacts.Medium, "none", false, false, $"#/customers/{a.Id}",
                    Urgency: Math.Max(0, 10 - (int)(now - r.RatedUtc).TotalDays / 3)));
            else if (r.Score <= DetractorTo)
                list.Add(new(RecommendationSources.PromoterAsk, $"detractor-call:{r.Id}", "retention",
                    $"Call {a.PracticeName}: they rated Kavanii {r.Score}/10",
                    "A low rating is an early churn warning. Find out what went wrong and fix it.",
                    (r.RaterRole is null ? "" : $"Rated by the {r.RaterRole.Replace('-', ' ')}.") + comment,
                    RecommendationImpacts.High, "low", false, false, $"#/customers/{a.Id}",
                    Urgency: Math.Max(0, 15 - (int)(now - r.RatedUtc).TotalDays)));
        }
        return list;
    }
}

public static partial class MarketingEndpoints
{
    private static void MapSatisfactionEndpoints(IEndpointRouteBuilder app, RouteGroupBuilder view)
    {
        // Kavanii sends the in-app rating (contract 13.1).
        app.MapPost("/api/v1/practices/{practiceId:guid}/satisfaction", ReceiveSatisfaction)
            .WithTags("Service API: satisfaction").RequireAuthorization(Policies.SubscriptionsWrite);
        view.MapGet("/satisfaction", SatisfactionView);
    }

    private static async Task<IResult> ReceiveSatisfaction(Guid practiceId, SatisfactionRequest? r, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (r?.Score is not { } score || score is < 0 or > 10)
            return BillingServiceEndpoints.Error(StatusCodes.Status400BadRequest, "invalid_request");
        var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId, ct);
        if (account is null) return BillingServiceEndpoints.Error(StatusCodes.Status404NotFound, "not_found");
        var externalId = string.IsNullOrWhiteSpace(r.RatingId) ? null : r.RatingId.Trim();
        if (externalId is { Length: > 100 }) return BillingServiceEndpoints.Error(StatusCodes.Status400BadRequest, "invalid_request");
        if (externalId is not null)
        {
            var existing = await db.Set<SatisfactionRating>().AsNoTracking()
                .FirstOrDefaultAsync(x => x.PracticeId == practiceId && x.ExternalId == externalId, ct);
            if (existing is not null)
                return Results.Ok(new { recorded = true, duplicate = true, band = SatisfactionRules.Band(existing.Score) });
        }
        var now = Now(clock);
        var rated = r.RatedUtc is { } at ? DateTime.SpecifyKind(at.ToUniversalTime(), DateTimeKind.Utc) : now;
        if (rated > now.AddMinutes(10) || rated < now.AddYears(-1)) rated = now;
        var comment = string.IsNullOrWhiteSpace(r.Comment) ? null : r.Comment.Trim();
        var role = string.IsNullOrWhiteSpace(r.Role) ? null : r.Role.Trim().ToLowerInvariant();
        db.Set<SatisfactionRating>().Add(new SatisfactionRating
        {
            AccountId = account.Id, PracticeId = practiceId, Score = score,
            Comment = comment is { Length: > 1000 } ? comment[..1000] : comment, ExternalId = externalId,
            RaterRole = role is { Length: > 40 } ? role[..40] : role, RatedUtc = rated, ReceivedUtc = now,
        });
        await db.SaveChangesAsync(ct);
        return Results.Ok(new { recorded = true, duplicate = false, band = SatisfactionRules.Band(score) });
    }

    private static async Task<IResult> SatisfactionView(int? days, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var span = Math.Clamp(days ?? 90, 7, 730);
        var since = now.AddDays(-span);
        var rows = await db.Set<SatisfactionRating>().AsNoTracking().Where(r => r.RatedUtc >= now.AddMonths(-12)).ToListAsync(ct);
        var ids = rows.Select(r => r.AccountId).Distinct().ToList();
        var names = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.PracticeName, ct);
        var inPeriod = rows.Where(r => r.RatedUtc >= since).ToList();
        var nps = SatisfactionRules.Nps(inPeriod.GroupBy(r => r.AccountId).Select(g => g.OrderByDescending(r => r.RatedUtc).First().Score));
        var months = rows.GroupBy(r => new DateTime(r.RatedUtc.Year, r.RatedUtc.Month, 1)).OrderBy(g => g.Key)
            .Select(g => new
            {
                month = g.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                nps = SatisfactionRules.Nps(g.GroupBy(r => r.AccountId).Select(x => x.OrderByDescending(r => r.RatedUtc).First().Score)),
            }).ToList();
        return Results.Ok(new
        {
            days = span, nps, months,
            recent = inPeriod.OrderByDescending(r => r.RatedUtc).Take(100).Select(r => new
            {
                r.Id, r.AccountId, practiceName = names.GetValueOrDefault(r.AccountId) ?? "Unknown practice", r.Score,
                band = SatisfactionRules.Band(r.Score), r.Comment, role = r.RaterRole, r.RatedUtc,
            }),
            notes = new[]
            {
                "Ratings come from Kavanii's in-app satisfaction question (0–10). Each practice's latest rating in the period counts once.",
                "Promoters (9–10) get a referral and review ask in the command centre; detractors (0–6) get a call.",
            },
        });
    }
}
