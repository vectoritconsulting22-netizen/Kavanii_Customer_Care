using System.Text;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Knowledge;

/// <summary>One resolved ticket, as the drafter sees it. The names and contact details are given only so they can be
/// removed from the draft.</summary>
public sealed record KnowledgeTicketSource(
    string Number,
    string Subject,
    string? Resolution,
    string? Module,
    IReadOnlyList<string> PublicReplies,
    IReadOnlyList<string> NamesToRemove);

public sealed record KnowledgeDraft(string Title, string Summary, string Body, string? Module, IReadOnlyList<string> Tags);

/// <summary>Builds a draft article from resolved tickets. A person always reviews and approves the result.</summary>
public interface IKnowledgeDrafter
{
    KnowledgeDraft Draft(IReadOnlyList<KnowledgeTicketSource> tickets);
}

/// <summary>
/// A plain, non-AI drafter: the title comes from the commonest words in the subjects, and the body is a Problem / Cause /
/// Fix outline from the tickets' resolutions and the desk's public replies. Names, email addresses, phone numbers and
/// anything that looks like a Medicare number are removed.
/// </summary>
public sealed partial class TemplateKnowledgeDrafter : IKnowledgeDrafter
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "to", "of", "in", "on", "at", "for", "with", "from", "by", "is", "are",
        "was", "were", "be", "been", "it", "its", "this", "that", "my", "our", "we", "i", "you", "your", "me", "can",
        "cant", "can't", "cannot", "not", "no", "when", "after", "before", "how", "what", "why", "do", "does", "did",
        "has", "have", "had", "re", "fw", "fwd", "please", "help", "issue", "problem", "question", "hi", "hello",
        "urgent", "still", "again", "all", "any", "some", "into", "up", "out", "about", "as", "so", "if", "then",
        "there", "their", "they", "them", "us", "he", "she", "his", "her", "will", "would", "could", "should", "just",
        "get", "getting", "got", "number", "removed",
    };

    public KnowledgeDraft Draft(IReadOnlyList<KnowledgeTicketSource> tickets)
    {
        var names = tickets.SelectMany(t => t.NamesToRemove).ToList();
        string Clean(string? text) => Scrub(text ?? "", names);

        var subjects = tickets.Select(t => Clean(t.Subject)).Where(s => s.Length > 0).ToList();
        var title = TitleFrom(subjects);

        var module = tickets.Select(t => t.Module).Where(m => !string.IsNullOrWhiteSpace(m))
            .GroupBy(m => m!.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

        var resolutions = tickets.Select(t => Clean(t.Resolution)).Where(r => r.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var causes = resolutions
            .SelectMany(r => Sentences(r))
            .Where(s => CauseWords().IsMatch(s))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        var replies = tickets.SelectMany(t => t.PublicReplies).Select(r => Clean(StripGreeting(r)))
            .Where(r => r.Length > 0).Select(r => Cut(r, 400))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();

        var body = new StringBuilder();
        body.AppendLine($"> AI draft from {tickets.Count} resolved tickets. Check every line before approving it.");
        body.AppendLine();
        body.AppendLine("## Problem");
        body.AppendLine();
        foreach (var s in subjects.Distinct(StringComparer.OrdinalIgnoreCase).Take(20)) body.AppendLine($"- {OneLine(s)}");
        body.AppendLine();
        body.AppendLine("## Cause");
        body.AppendLine();
        if (causes.Count == 0) body.AppendLine("_Not recorded on the tickets. Add the cause before approving._");
        foreach (var c in causes) body.AppendLine($"- {OneLine(c)}");
        body.AppendLine();
        body.AppendLine("## Fix");
        body.AppendLine();
        if (resolutions.Count == 0) body.AppendLine("_No resolution was recorded on these tickets. Write the steps before approving._");
        var n = 1;
        foreach (var r in resolutions.Take(20)) body.AppendLine($"{n++}. {OneLine(Cut(r, 600))}");
        if (replies.Count > 0)
        {
            body.AppendLine();
            body.AppendLine("## What we told customers");
            body.AppendLine();
            foreach (var r in replies) body.AppendLine($"- {OneLine(r)}");
        }
        body.AppendLine();
        body.AppendLine("## Source tickets");
        body.AppendLine();
        body.AppendLine(string.Join(", ", tickets.Select(t => t.Number)));

        var text = body.ToString();
        if (text.Length > KbLimits.Body) text = text[..KbLimits.Body];

        var tags = TopWords(subjects, 3);
        var summary = Cut($"Drafted from {tickets.Count} resolved tickets about {title.ToLowerInvariant()}.", KbLimits.Summary);
        return new KnowledgeDraft(title, summary, text, module, tags);
    }

    // ---------- Scrubbing ----------

    /// <summary>
    /// Removes email addresses, phone numbers, Medicare-like numbers (any run of 8 or more digits, with or without
    /// spaces, dashes or brackets) and the given names.
    /// </summary>
    public static string Scrub(string text, IEnumerable<string>? names = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = Email().Replace(text, "[email removed]");
        result = DigitRun().Replace(result, m =>
            m.Value.Count(char.IsDigit) >= 8 ? "[number removed]" : m.Value);
        foreach (var name in (names ?? []).SelectMany(NameParts).Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(x => x.Length))
        {
            result = Regex.Replace(result, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", "[name removed]",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        }
        return Whitespace().Replace(result, " ").Trim();
    }

    /// <summary>The whole name, and each part of three letters or more ("Grace Hopper" gives Grace Hopper, Grace, Hopper).</summary>
    private static IEnumerable<string> NameParts(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) yield break;
        var whole = name.Trim();
        yield return whole;
        foreach (var part in whole.Split([' ', ',', '.', '-', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
            if (part.Length >= 3 && !StopWords.Contains(part)) yield return part;
    }

    private static string StripGreeting(string text)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count > 0 && Greeting().IsMatch(lines[0])) lines.RemoveAt(0);
        var signOff = lines.FindIndex(l => SignOff().IsMatch(l));
        if (signOff > 0) lines = lines.Take(signOff).ToList();
        return string.Join(" ", lines);
    }

    // ---------- Title ----------

    private static string TitleFrom(IReadOnlyList<string> subjects)
    {
        var words = TopWords(subjects, 5);
        if (words.Count == 0) return "Common fix from resolved tickets";
        var phrase = string.Join(" ", words);
        return Cut(char.ToUpperInvariant(phrase[0]) + phrase[1..], KbLimits.Title);
    }

    /// <summary>The commonest words across the subjects (each subject counts a word once), in the order they first appear.</summary>
    private static List<string> TopWords(IReadOnlyList<string> subjects, int take)
    {
        var counts = new Dictionary<string, int>();
        var firstSeen = new Dictionary<string, int>();
        var position = 0;
        foreach (var subject in subjects)
        {
            foreach (var word in Word().Matches(subject.ToLowerInvariant()).Select(m => m.Value).Distinct())
            {
                if (word.Length < 3 || StopWords.Contains(word) || word.All(char.IsDigit)) continue;
                counts[word] = counts.GetValueOrDefault(word) + 1;
                firstSeen.TryAdd(word, position++);
            }
        }
        var shared = counts.Where(c => c.Value >= 2).ToList();
        var pool = shared.Count > 0 ? shared : counts.ToList();
        return pool.OrderByDescending(c => c.Value).ThenBy(c => firstSeen[c.Key]).Take(take)
            .OrderBy(c => firstSeen[c.Key]).Select(c => c.Key).ToList();
    }

    private static IEnumerable<string> Sentences(string text) =>
        SentenceSplit().Split(text).Select(s => s.Trim()).Where(s => s.Length > 0);

    private static string OneLine(string text) => Whitespace().Replace(text, " ").Trim();

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Email();

    [GeneratedRegex(@"\+?\(?\d[\d\s\-().]*\d", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DigitRun();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\p{L}][\p{L}\p{N}'\-]*")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplit();

    [GeneratedRegex(@"\b(because|caused|cause|due to|root cause|was set|was missing|expired)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CauseWords();

    [GeneratedRegex(@"^(hi|hello|hey|dear|good (morning|afternoon|evening))\b.{0,60}$", RegexOptions.IgnoreCase)]
    private static partial Regex Greeting();

    [GeneratedRegex(@"^(kind regards|regards|thanks|thank you|cheers|best wishes|many thanks)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SignOff();
}
