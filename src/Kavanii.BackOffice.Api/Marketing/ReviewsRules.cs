using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

public sealed record GoogleReview(string Author, int Rating, string Text, string? When, DateTime? PublishedUtc, string? Link);

public sealed record ReviewSummary(double? Rating, int? ReviewCount, IReadOnlyList<GoogleReview> Reviews);

/// <summary>
/// Google reviews: reading Places API (New) answers, and the rules for asking for reviews. Google's policies (and the
/// ACCC) don't allow offering anything in return for a review, or "review gating": asking only happy customers, or
/// steering unhappy ones away from Google. Everyone asked gets the same request, and nobody is asked twice in 90 days.
/// </summary>
public static partial class ReviewsRules
{
    public const int AskAgainAfterDays = 90;
    public const int MaxReviews = 5;

    private static readonly (Regex Pattern, string Why)[] Banned =
    [
        (Rx(@"\b(discount|voucher|gift ?card|coupon|prize|reward|giveaway|competition|raffle|draw to win|free (month|gift|trial|upgrade)|cash ?back|credit)\b"),
            "Don't offer anything in return for a review (discounts, gifts, prizes, credit or entries in a draw)."),
        (Rx(@"\b(in (exchange|return) for|we'?ll (give|send) you|you'?ll (get|receive))\b"),
            "Don't offer anything in return for a review."),
        (Rx(@"\b\d{1,3} ?% off\b|\bwin\b"), "Don't offer anything in return for a review."),
        (Rx(@"\b(if|only if) (you('re| are| were)|you've|you have) (happy|satisfied|pleased|enjoy|enjoyed|loved?|had a (good|great|positive|excellent))"),
            "Ask everyone the same way: don't ask only people who are happy (review gating)."),
        (Rx(@"\b(5|five)[- ]?stars?\b|\b(positive|good|great|glowing) review\b"),
            "Ask for an honest review, not a 5-star or positive one."),
        (Rx(@"\b(not happy|unhappy|dissatisfied|any (problems|issues|concerns)).{0,60}\b(contact|email|call|tell) us (first|instead|directly)\b|\b(instead of|before) (leaving|posting|writing) a review\b"),
            "Don't steer unhappy people away from Google (review gating). You can still give your contact details separately."),
    ];

    private static Regex Rx(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The problems with a review request's text (empty when it's fine).</summary>
    public static List<string> CheckRequestText(string? text)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return ["Write the request first."];
        foreach (var (pattern, why) in Banned)
            if (pattern.IsMatch(text) && !problems.Contains(why)) problems.Add(why);
        return problems;
    }

    /// <summary>Google's "write a review" link for a place.</summary>
    public static string ReviewLink(string placeId) =>
        "https://search.google.com/local/writereview?placeid=" + Uri.EscapeDataString(placeId);

    /// <summary>Rating, count and the most recent reviews from a Place Details (New) answer.</summary>
    public static ReviewSummary ParsePlace(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        double? rating = root.TryGetProperty("rating", out var r) && r.ValueKind == JsonValueKind.Number ? r.GetDouble() : null;
        int? count = root.TryGetProperty("userRatingCount", out var c) && c.TryGetInt32(out var n) ? n : null;
        var reviews = new List<GoogleReview>();
        if (root.TryGetProperty("reviews", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var v in list.EnumerateArray())
            {
                var author = v.TryGetProperty("authorAttribution", out var a) && a.ValueKind == JsonValueKind.Object
                    ? Str(a, "displayName") : null;
                var text = v.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "text") : null;
                text ??= v.TryGetProperty("originalText", out var o) && o.ValueKind == JsonValueKind.Object ? Str(o, "text") : null;
                var stars = v.TryGetProperty("rating", out var s) && s.TryGetInt32(out var sv) ? sv : 0;
                DateTime? when = DateTime.TryParse(Str(v, "publishTime"), null,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                    out var p) ? p : null;
                reviews.Add(new GoogleReview(author ?? "A Google user", Math.Clamp(stars, 0, 5), text ?? "",
                    Str(v, "relativePublishTimeDescription"), when, Str(v, "googleMapsUri")));
            }
        }
        return new ReviewSummary(rating, count,
            reviews.OrderByDescending(x => x.PublishedUtc ?? DateTime.MinValue).Take(MaxReviews).ToList());
    }

    /// <summary>Shown (and labelled as a sample) until Places and the place id are configured.</summary>
    public static ReviewSummary Sample(DateTime now) => new(4.8, 37,
    [
        new GoogleReview("Sample reviewer", 5, "Moving our physio clinic to Kavanii was painless and online bookings went up straight away.",
            "a week ago", now.AddDays(-7), null),
        new GoogleReview("Sample reviewer", 5, "Support answered quickly and helped us set up Medicare claiming.", "3 weeks ago",
            now.AddDays(-21), null),
        new GoogleReview("Sample reviewer", 4, "Good value. We'd love more report options.", "a month ago", now.AddDays(-30), null),
    ]);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
