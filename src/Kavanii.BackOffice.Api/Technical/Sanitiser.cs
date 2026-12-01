using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Technical;

/// <summary>
/// Strips what technical staff must never see from text the customer (or support) wrote: email addresses, phone numbers,
/// Medicare-like numbers and a person's name written after "Patient" or "Pt". Best effort, on purpose cautious: it would
/// rather remove a harmless number than leave a real one.
/// </summary>
public static partial class Sanitiser
{
    public const string Email = "[email removed]";
    public const string Phone = "[phone removed]";
    public const string Medicare = "[Medicare number removed]";
    public const string Name = "[name removed]";

    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var t = EmailPattern().Replace(text, Email);
        // Medicare before phones: a 10 or 11 digit card number would otherwise half-match a phone pattern.
        t = MedicarePattern().Replace(t, Medicare);
        t = InternationalPhone().Replace(t, Phone);
        t = NationalPhone().Replace(t, Phone);
        t = ServicePhone().Replace(t, Phone);
        t = LocalPhone().Replace(t, Phone);
        t = PatientNamed().Replace(t, m => m.Groups["prefix"].Value + Name);
        t = PatientCapitalised().Replace(t, m => m.Groups["prefix"].Value + Name);
        return t;
    }

    public static string? CleanOrNull(string? text) => text is null ? null : Clean(text);

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailPattern();

    /// <summary>Medicare: 10 digits starting 2 to 6 (4-5-1), with an optional issue number.</summary>
    [GeneratedRegex(@"(?<![\d\w\-./])[2-6]\d{3}[\s\-]?\d{5}[\s\-]?\d(?:[\s/\-]?\d)?(?![\d\w])")]
    private static partial Regex MedicarePattern();

    /// <summary>+61 4xx xxx xxx, +61 (0)2 xxxx xxxx and similar.</summary>
    [GeneratedRegex(@"\+?\(?61\)?[\s\-]?\(?0?\)?[\s\-]?[2-478](?:[\s\-]?\d){8}(?!\d)")]
    private static partial Regex InternationalPhone();

    /// <summary>04xx xxx xxx, (02) xxxx xxxx, 03-xxxx-xxxx.</summary>
    [GeneratedRegex(@"(?<![\d\w])\(?0[2-478]\)?(?:[\s\-]?\d){8}(?!\d)")]
    private static partial Regex NationalPhone();

    /// <summary>1300 / 1800 numbers.</summary>
    [GeneratedRegex(@"(?<![\d\w])1[38]00(?:[\s\-]?\d){6}(?!\d)")]
    private static partial Regex ServicePhone();

    /// <summary>An 8 digit local number written 1234 5678 or 1234-5678.</summary>
    [GeneratedRegex(@"(?<![\d\w\-./])\d{4}[\s\-]\d{4}(?![\d\w\-./])")]
    private static partial Regex LocalPhone();

    /// <summary>"Patient name: john smith", "pt name - jane": whatever follows is a name, whatever its case.</summary>
    [GeneratedRegex(@"(?<prefix>\b(?i:patient|pt)\.?(?:'s)?\s*(?i:name)\s*(?:is\s+)?[:\-]?\s*)[A-Za-z][A-Za-z'’\-]*(?:\s+[A-Za-z][A-Za-z'’\-]*){0,2}")]
    private static partial Regex PatientNamed();

    /// <summary>
    /// "Patient John Smith", "Pt: Mrs Jones", "patient called Anna": capitalised words after the word. Kavanii's own screen
    /// names ("Patient Details", "Patient List") are left alone.
    /// </summary>
    [GeneratedRegex(@"(?<prefix>\b(?i:patient|pt)\b\.?(?:\s+(?i:named|called|is))?\s*[:\-#]?\s*)(?!(?:Name|Names|Details|Detail|History|Record|Records|List|Portal|Search|Profile|Profiles|Notes|Note|Forms|Form|File|Files|Page|Screen|Tab|Module|Summary|Recall|Recalls|Reminder|Reminders|Booking|Bookings|Import|Export|Merge|Card|Cards|Alerts|Alert|ID|Id)\b)(?:(?:Mr|Mrs|Ms|Miss|Dr|Master)\.?\s+)?[A-Z][a-zA-Z'’\-]+(?:\s+[A-Z][a-zA-Z'’\-]+){0,2}")]
    private static partial Regex PatientCapitalised();
}
