using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Technical;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// Removes personal and patient identifiers from everything sent to an AI provider: email addresses, phone numbers,
/// Medicare-like and IHI-like numbers, a patient's name written after "Patient" or "Pt", and the rest of any line after
/// "Patient:". Cautious on purpose: it would rather remove a harmless number than send a real one.
/// </summary>
public static partial class AiRedactor
{
    public const string PatientRemoved = "[patient details removed]";
    public const string IhiRemoved = "[IHI removed]";

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        // Anything after "Patient:" on that line goes first, so nothing of it reaches the other patterns.
        var t = PatientColon().Replace(text, m => m.Groups["prefix"].Value + PatientRemoved);
        t = Ihi().Replace(t, IhiRemoved);
        t = Sanitiser.Clean(t); // emails, Medicare, phones, "Patient John Smith"
        t = LooseMedicare().Replace(t, Sanitiser.Medicare); // Medicare-like digits spaced oddly
        return t;
    }

    public static IReadOnlyList<AiMessage> Redact(IReadOnlyList<AiMessage> messages) =>
        messages.Select(m => m with { Text = Redact(m.Text) }).ToList();

    /// <summary>"Patient: Jane Citizen, DOB 1/2/80" - the rest of the line.</summary>
    [GeneratedRegex(@"(?<prefix>\b(?i:patient|pt)\s*:)[^\r\n]*", RegexOptions.CultureInvariant)]
    private static partial Regex PatientColon();

    /// <summary>
    /// 10 or 11 digits starting 2 to 6 with any single spaces or dashes, not part of one of our references (KAV-2026-000123,
    /// ORG-000184) or a date.
    /// </summary>
    [GeneratedRegex(@"(?<![\w\-./+])[2-6](?:[\s\-]?\d){9,10}(?![\w\-])", RegexOptions.CultureInvariant)]
    private static partial Regex LooseMedicare();

    /// <summary>IHI: 16 digits starting 800360, spaces or dashes allowed.</summary>
    [GeneratedRegex(@"(?<![\d\w])8\s?0\s?0\s?3\s?6\s?0(?:[\s\-]?\d){10}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex Ihi();
}
