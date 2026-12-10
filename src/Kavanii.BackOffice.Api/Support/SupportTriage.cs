using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// A triage suggestion for a ticket. Confidence is 0 to 1. <see cref="Source"/> is ai or rules (<see cref="PrioritySources"/>).
/// <see cref="Junk"/> is set (marketing, spam or automated, see <see cref="JunkKinds"/>) when the AI reads it as not a
/// support request, with how sure it is.
/// </summary>
public sealed record TriageSuggestion(string Category, string CategoryName, string Severity, string Priority,
    double Confidence, IReadOnlyList<string> Reasons, string Source = PrioritySources.Rules, string? Junk = null,
    double JunkConfidence = 0, string? JunkReason = null);

/// <summary>What kind of junk a ticket is.</summary>
public static class JunkKinds
{
    public const string Marketing = "marketing";
    public const string Spam = "spam";
    public const string Automated = "automated";
    public static readonly string[] All = [Marketing, Spam, Automated];

    public static string Label(string? kind) => kind switch
    {
        Marketing => "marketing email",
        Spam => "spam",
        Automated => "automated email",
        _ => "junk",
    };
}

/// <summary>What the ticket screen shows: the suggestion and who the rules would give it to.</summary>
public sealed record TriageSuggestionDto(string Category, string CategoryName, string Severity, string Priority,
    double Confidence, IReadOnlyList<string> Reasons, Guid? AssigneeId, string? AssigneeName, string? Team);

/// <summary>
/// Suggests a category, severity and priority for a ticket. Today's implementation reads keywords; an AI model can
/// stand in later behind the same interface. Nothing here calls out of the Back Office.
/// </summary>
public interface ITicketTriage
{
    TriageSuggestion Suggest(string subject, string? text, string? kavaniiImpact, IReadOnlyList<SupportCategory> categories);

    /// <summary>
    /// The same, without holding a thread while the AI answers. Never throws for an AI problem: the keyword rules answer
    /// instead (<see cref="TriageSuggestion.Source"/> says which).
    /// </summary>
    Task<TriageSuggestion> TriageAsync(string subject, string? text, string? kavaniiImpact, IReadOnlyList<SupportCategory> categories,
        CancellationToken ct) => Task.FromResult(Suggest(subject, text, kavaniiImpact, categories));

    /// <summary>The AI is switched on for triage. When it's off, new tickets keep the keyword rules' priority as before.</summary>
    bool AiOn => false;
}

/// <summary>
/// Deterministic keyword triage: the category whose keywords (kept with each category) appear most, and a severity
/// from words about scale and urgency. The same text always gives the same suggestion.
/// </summary>
public sealed partial class KeywordTicketTriage : ITicketTriage
{
    private static readonly string[] S1Words =
    [
        "outage", "is down", "system down", "everyone", "all users", "all staff", "nobody can", "no one can", "data loss",
        "lost data", "security", "breach", "can't access anything", "cannot access anything", "whole practice",
    ];

    private static readonly string[] S2Words =
    [
        "not working", "doesn't work", "does not work", "error", "failed", "failing", "can't", "cannot", "unable",
        "broken", "stuck", "urgent", "crash", "crashes", "wrong", "not sending", "not receiving", "stopped", "missing",
    ];

    private static readonly string[] S4Words =
    [
        "how do i", "how to", "question", "feature", "suggestion", "suggest", "would like", "wondering", "is it possible",
        "request", "feedback", "nice to have",
    ];

    public TriageSuggestion Suggest(string subject, string? text, string? kavaniiImpact,
        IReadOnlyList<SupportCategory> categories)
    {
        var body = " " + Normalise(subject + " " + subject + " " + (text ?? "")) + " "; // the subject counts twice
        var reasons = new List<string>();

        // Category: most keyword hits wins; ties go to the earlier category in the list.
        SupportCategory? best = null;
        var bestHits = 0;
        List<string> bestWords = [];
        foreach (var c in categories.Where(c => c.IsActive).OrderBy(c => c.Order).ThenBy(c => c.Name))
        {
            var words = SupportText.SplitList(c.Keywords).Where(w => Has(body, w)).ToList();
            var hits = words.Sum(w => Count(body, w));
            if (hits > bestHits)
            {
                best = c;
                bestHits = hits;
                bestWords = words;
            }
        }
        var fallback = categories.FirstOrDefault(c => c.Key == "other" && c.IsActive) ??
                       categories.Where(c => c.IsActive).OrderBy(c => c.Order).LastOrDefault();
        var category = best ?? fallback;
        if (best is not null) reasons.Add($"Mentions {string.Join(", ", bestWords.Take(3).Select(w => $"\"{w}\""))}.");
        else reasons.Add("No category's keywords appear.");

        // Severity: the strongest signal wins; Kavanii's own impact is the starting point.
        var severity = kavaniiImpact is null ? TicketSeverities.S3 : TicketSeverities.FromImpact(kavaniiImpact);
        if (kavaniiImpact is not null) reasons.Add($"Raised in Kavanii with {kavaniiImpact} impact.");
        var s1 = S1Words.Where(w => Has(body, w)).ToList();
        var s2 = S2Words.Where(w => Has(body, w)).ToList();
        var s4 = S4Words.Where(w => Has(body, w)).ToList();
        if (s1.Count > 0)
        {
            severity = TicketSeverities.S1;
            reasons.Add($"Sounds widespread or critical (\"{s1[0]}\").");
        }
        else if (s2.Count > 0 && string.CompareOrdinal(severity, TicketSeverities.S2) > 0)
        {
            severity = TicketSeverities.S2;
            reasons.Add($"Something is failing (\"{s2[0]}\").");
        }
        else if (s4.Count > 0 && s2.Count == 0 && kavaniiImpact is null or "low" or "medium")
        {
            severity = TicketSeverities.S4;
            reasons.Add($"Reads as a question or request (\"{s4[0]}\").");
        }

        var confidence = Math.Round(Math.Min(0.95,
            0.35 + Math.Min(bestHits, 4) * 0.1 + (s1.Count + s2.Count + s4.Count > 0 ? 0.1 : 0) +
            (kavaniiImpact is not null ? 0.05 : 0)), 2);
        return new TriageSuggestion(category?.Key ?? "other", category?.Name ?? "Other", severity,
            TicketSeverities.Priority(severity), confidence, reasons);
    }

    private static string Normalise(string text) => Spaces().Replace(text.ToLowerInvariant().Replace('’', '\''), " ");

    private static bool Has(string body, string word) => Count(body, word) > 0;

    /// <summary>Whole-word matches (so "plan" doesn't match "explain").</summary>
    private static int Count(string body, string word)
    {
        var count = 0;
        for (var i = body.IndexOf(word, StringComparison.Ordinal); i >= 0; i = body.IndexOf(word, i + 1, StringComparison.Ordinal))
        {
            var before = i == 0 ? ' ' : body[i - 1];
            var after = i + word.Length >= body.Length ? ' ' : body[i + word.Length];
            if (!char.IsLetterOrDigit(before) && !char.IsLetterOrDigit(after)) count++;
        }
        return count;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
