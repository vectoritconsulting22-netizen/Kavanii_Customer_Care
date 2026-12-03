using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// One Google review of Kavanii, kept once it has been seen (Places returns only the latest five), with whether the
/// team has replied on Google and an AI sentiment label.
/// </summary>
public sealed class GoogleReviewRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string PlaceId { get; set; } = "";

    /// <summary>A hash of author, publish time and text, so the same review is recognised on later checks.</summary>
    public string Key { get; set; } = "";

    public string Author { get; set; } = "";
    public int Rating { get; set; }
    public string Text { get; set; } = "";
    public string? When { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public string? Link { get; set; }
    public DateTime FirstSeenUtc { get; set; }

    /// <summary>
    /// New since the first check (worth an alert). Reviews found on the very first check are history, not news.
    /// </summary>
    public bool IsNew { get; set; }

    /// <summary>positive, neutral, negative or mixed; labelled by AI (<see cref="SentimentSource"/>).</summary>
    public string? Sentiment { get; set; }

    /// <summary>"ai" when the label came from the AI service.</summary>
    public string? SentimentSource { get; set; }

    public DateTime? SentimentUtc { get; set; }
    public bool Replied { get; set; }
    public DateTime? RepliedUtc { get; set; }
    public string? RepliedBy { get; set; }
}

public sealed class GoogleReviewRecordConfiguration : IEntityTypeConfiguration<GoogleReviewRecord>
{
    public void Configure(EntityTypeBuilder<GoogleReviewRecord> e)
    {
        e.ToTable("MarketingReviewRecord");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlaceId).HasMaxLength(300).IsRequired();
        e.Property(x => x.Key).HasMaxLength(64).IsRequired();
        e.Property(x => x.Author).HasMaxLength(200).IsRequired();
        e.Property(x => x.Text).HasMaxLength(5000).IsRequired();
        e.Property(x => x.When).HasMaxLength(100);
        e.Property(x => x.Link).HasMaxLength(1000);
        e.Property(x => x.Sentiment).HasMaxLength(20);
        e.Property(x => x.SentimentSource).HasMaxLength(20);
        e.Property(x => x.RepliedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.PlaceId, x.Key }).IsUnique();
        e.HasIndex(x => x.FirstSeenUtc);
    }
}

public sealed record ReviewRepliedRequest(bool Replied);

public static class ReviewSentiments
{
    public const string Positive = "positive";
    public const string Neutral = "neutral";
    public const string Negative = "negative";
    public const string Mixed = "mixed";
    public static readonly string[] All = [Positive, Neutral, Negative, Mixed];
    public const string AiSource = "ai";
    public const string Purpose = "review-sentiment";
}

public static class ReviewHistory
{
    /// <summary>Daily snapshots are kept this long for the trend.</summary>
    public const int KeepDays = 400;

    /// <summary>A review counts as new (and is alerted on) for this long after it is first seen.</summary>
    public const int NewForDays = 30;

    public static string KeyOf(GoogleReview r)
    {
        var text = r.Text.Length > 300 ? r.Text[..300] : r.Text;
        var raw = $"{r.Author.Trim().ToLowerInvariant()}|{r.PublishedUtc:O}|{text.Trim()}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..64];
    }

    /// <summary>
    /// Stores each review not seen before (the first check's reviews are marked as history, not new) and prunes old
    /// snapshots. Doesn't save.
    /// </summary>
    public static async Task<int> RecordAsync(BackOfficeDbContext db, string placeId, IReadOnlyList<GoogleReview> reviews,
        DateTime now, CancellationToken ct)
    {
        var firstCheck = !await db.Set<GoogleReviewRecord>().AnyAsync(x => x.PlaceId == placeId, ct);
        var keys = reviews.Select(KeyOf).ToList();
        var known = (await db.Set<GoogleReviewRecord>().Where(x => x.PlaceId == placeId && keys.Contains(x.Key))
            .Select(x => x.Key).ToListAsync(ct)).ToHashSet();
        var added = 0;
        foreach (var r in reviews)
        {
            var key = KeyOf(r);
            if (!known.Add(key)) continue;
            db.Set<GoogleReviewRecord>().Add(new GoogleReviewRecord
            {
                PlaceId = placeId, Key = key, Author = Cut(r.Author, 200), Rating = Math.Clamp(r.Rating, 0, 5), Text = Cut(r.Text, 5000),
                When = r.When is null ? null : Cut(r.When, 100), PublishedUtc = r.PublishedUtc,
                Link = r.Link is null ? null : Cut(r.Link, 1000), FirstSeenUtc = now, IsNew = !firstCheck,
            });
            added++;
        }
        var cutoff = now.AddDays(-KeepDays);
        db.Set<GoogleReviewSnapshot>().RemoveRange(await db.Set<GoogleReviewSnapshot>().Where(s => s.CheckedUtc < cutoff).ToListAsync(ct));
        return added;
    }

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>
    /// Labels reviews that have none (newest first, at most <paramref name="max"/>) through the AI router. Reviews are
    /// public posts about Kavanii, not customer records. Best effort: returns how many were labelled. Saves.
    /// </summary>
    public static async Task<int> LabelSentimentAsync(BackOfficeDbContext db, IAiClient ai, DateTime now, int max, CancellationToken ct)
    {
        if (!ai.IsConfigured) return 0;
        var todo = await db.Set<GoogleReviewRecord>().Where(x => x.Sentiment == null)
            .OrderByDescending(x => x.FirstSeenUtc).Take(max).ToListAsync(ct);
        var labelled = 0;
        foreach (var r in todo)
        {
            var result = await ai.CompleteAsync(new AiRequest(ReviewSentiments.Purpose,
                "You label the sentiment of a Google review of Kavanii, practice management software. Answer with exactly " +
                "one word: positive, neutral, negative or mixed.",
                [new AiMessage("user", $"Stars: {r.Rating}\nReview:\n{(r.Text.Length == 0 ? "(no text)" : r.Text)}")],
                MaxTokens: 20), ct);
            if (!result.Ok) break;
            var word = result.Text.Trim().Trim('.', '"', '\'').ToLowerInvariant();
            if (!ReviewSentiments.All.Contains(word)) continue;
            r.Sentiment = word;
            r.SentimentSource = ReviewSentiments.AiSource;
            r.SentimentUtc = now;
            labelled++;
        }
        await db.SaveChangesAsync(ct);
        return labelled;
    }

    /// <summary>One point a day (the day's last check) for the trend chart.</summary>
    public static List<(DateTime Day, double Rating, int Count)> Trend(IEnumerable<GoogleReviewSnapshot> snapshots) =>
        snapshots.Where(s => s.Rating is not null).GroupBy(s => s.CheckedUtc.Date).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(s => s.CheckedUtc).Last())
            .Select(s => (s.CheckedUtc.Date, s.Rating!.Value, s.ReviewCount ?? 0)).ToList();

    /// <summary>Command centre: new reviews without a reply (low ratings first), and a rating that has slipped.</summary>
    public static async Task<List<RecommendationCandidate>> CandidatesAsync(BackOfficeDbContext db, DateTime now, CancellationToken ct)
    {
        var list = new List<RecommendationCandidate>();
        var since = now.AddDays(-NewForDays);
        var fresh = await db.Set<GoogleReviewRecord>().AsNoTracking()
            .Where(r => r.IsNew && !r.Replied && r.FirstSeenUtc >= since)
            .OrderBy(r => r.Rating).ThenBy(r => r.FirstSeenUtc).Take(10).ToListAsync(ct);
        foreach (var r in fresh)
            list.Add(new(RecommendationSources.ReviewAlert, $"review:{r.Id}", "reviews",
                $"Reply to {r.Author}'s {r.Rating}-star Google review",
                r.Rating <= 3
                    ? "A low rating with no reply. A calm, helpful public reply matters to people reading it later."
                    : "A new review with no reply yet. Thank them on Google.",
                $"“{Cut(r.Text, 200)}” {(r.Sentiment is null ? "" : $"(AI label: {r.Sentiment})")}".Trim(),
                r.Rating <= 3 ? RecommendationImpacts.High : RecommendationImpacts.Medium, "none", false, true,
                "#/marketing/review-history", Urgency: Math.Min(15, (int)(now - r.FirstSeenUtc).TotalDays * 2)));

        var snaps = (await db.Set<GoogleReviewSnapshot>().AsNoTracking().Where(s => s.CheckedUtc >= now.AddDays(-35) && s.Rating != null)
            .ToListAsync(ct)).OrderBy(s => s.CheckedUtc).ToList();
        if (snaps.Count >= 2)
        {
            var monthAgo = snaps.LastOrDefault(s => s.CheckedUtc <= now.AddDays(-28)) ?? snaps[0];
            var latest = snaps[^1];
            if (latest.Rating!.Value <= monthAgo.Rating!.Value - 0.1 && latest.CheckedUtc - monthAgo.CheckedUtc >= TimeSpan.FromDays(7))
                list.Add(new(RecommendationSources.ReviewAlert, $"rating-drop:{now:yyyy-MM}", "reviews",
                    $"The Google rating fell from {monthAgo.Rating:0.0} to {latest.Rating:0.0}",
                    "Look at the recent reviews, reply to the critical ones, and ask happy customers for a review.",
                    $"{monthAgo.ReviewCount} reviews on {monthAgo.CheckedUtc:d MMM}; {latest.ReviewCount} on {latest.CheckedUtc:d MMM}.",
                    RecommendationImpacts.High, "none", false, true, "#/marketing/review-history"));
        }
        return list;
    }
}

public static partial class MarketingEndpoints
{
    private static void MapReviewHistoryEndpoints(RouteGroupBuilder view, RouteGroupBuilder manage)
    {
        view.MapGet("/reviews/history", ReviewHistoryView);
        manage.MapPost("/reviews/records/{id:guid}/replied", ReviewMarkReplied);
        manage.MapPost("/reviews/records/sentiment", ReviewLabelSentiment);
    }

    private static async Task<IResult> ReviewHistoryView(int? days, BackOfficeDbContext db, EngageSettings e, MarketingSettings m,
        TimeProvider clock, CancellationToken ct)
    {
        var now = Now(clock);
        var span = Math.Clamp(days ?? 90, 7, ReviewHistory.KeepDays);
        var connected = m.PlacesApiKey is not null && e.GooglePlaceId is not null;
        var snaps = await db.Set<GoogleReviewSnapshot>().AsNoTracking().Where(s => s.CheckedUtc >= now.AddDays(-span))
            .ToListAsync(ct);
        var records = await db.Set<GoogleReviewRecord>().AsNoTracking().OrderByDescending(r => r.PublishedUtc ?? r.FirstSeenUtc)
            .Take(200).ToListAsync(ct);
        var trend = ReviewHistory.Trend(snaps);
        return Results.Ok(new
        {
            connected,
            trend = trend.Select(t => new { day = t.Day, rating = t.Rating, count = t.Count }),
            latest = trend.Count == 0 ? null : new { rating = trend[^1].Rating, count = trend[^1].Count, day = trend[^1].Day },
            first = trend.Count == 0 ? null : new { rating = trend[0].Rating, count = trend[0].Count, day = trend[0].Day },
            unreplied = records.Count(r => r.IsNew && !r.Replied),
            reviews = records.Select(r => new
            {
                r.Id, r.Author, r.Rating, r.Text, r.When, r.PublishedUtc, r.Link, r.FirstSeenUtc, r.IsNew, r.Sentiment,
                r.SentimentSource, r.Replied, r.RepliedUtc, r.RepliedBy,
            }),
            note = "Google returns at most the five newest reviews on each daily check, so older reviews appear only if they were seen then. Sentiment labels are AI-generated.",
        });
    }

    private static async Task<IResult> ReviewMarkReplied(Guid id, ReviewRepliedRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var r = await db.Set<GoogleReviewRecord>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return NotFound("review");
        var replied = request?.Replied ?? true;
        r.Replied = replied;
        r.RepliedUtc = replied ? Now(clock) : null;
        r.RepliedBy = replied ? StaffName(user) : null;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, "marketing.reviews.replied", $"review {r.Id}", AuditStatus.Success, replied ? "Marked replied" : "Marked not replied");
        return Results.NoContent();
    }

    private static async Task<IResult> ReviewLabelSentiment(BackOfficeDbContext db, IAiClient ai, TimeProvider clock, CancellationToken ct)
    {
        if (!ai.IsConfigured) return AiUnavailable(AiResult.NotConnected);
        var labelled = await ReviewHistory.LabelSentimentAsync(db, ai, Now(clock), 20, ct);
        var left = await db.Set<GoogleReviewRecord>().CountAsync(x => x.Sentiment == null, ct);
        return Results.Ok(new { labelled, left });
    }
}
