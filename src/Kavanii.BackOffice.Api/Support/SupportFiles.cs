using System.Text;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Support;

public sealed record AttachmentInput(string? FileName, string? ContentBase64, string? ContentType = null);

public sealed record CheckedFile(string FileName, string ContentType, byte[] Content);

/// <summary>
/// The Zoho-era support centre's rules: PNG, JPG or PDF up to 10 MB, checked by file signature (never the name or the
/// stated type), up to 3 per message from Kavanii.
/// </summary>
public static partial class SupportFiles
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxPerMessage = 3;
    public const int MaxFromEmail = 10;

    /// <summary>The type from the first bytes, or null when it isn't a PNG, JPG or PDF.</summary>
    public static string? Sniff(ReadOnlySpan<byte> content)
    {
        if (content.Length >= 8 && content[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            return "image/png";
        if (content.Length >= 3 && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF)
            return "image/jpeg";
        if (content.Length >= 5 && content[..5].SequenceEqual("%PDF-"u8))
            return "application/pdf";
        return null;
    }

    public static string Extension(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        _ => ".pdf",
    };

    /// <summary>The name without any folder, odd characters or a misleading extension, up to 120 characters.</summary>
    public static string SafeName(string? name, string contentType)
    {
        var bare = Path.GetFileNameWithoutExtension((name ?? "").Replace('\\', '/').Split('/').Last());
        bare = UnsafeCharacters().Replace(bare, "-").Trim('-', '.', ' ');
        if (bare.Length == 0) bare = "attachment";
        if (bare.Length > 110) bare = bare[..110];
        return bare + Extension(contentType);
    }

    /// <summary>Checks every file. Null error = all good.</summary>
    public static (List<CheckedFile> Files, string? Error) Check(IReadOnlyList<AttachmentInput>? inputs, int max = MaxPerMessage)
    {
        var files = new List<CheckedFile>();
        if (inputs is null || inputs.Count == 0) return (files, null);
        if (inputs.Count > max) return (files, $"Attach up to {max} files at a time.");
        foreach (var input in inputs)
        {
            if (TryRead(input, out var file, out var error)) files.Add(file!);
            else return ([], error);
        }
        return (files, null);
    }

    public static bool TryRead(AttachmentInput? input, out CheckedFile? file, out string? error)
    {
        file = null;
        byte[] content;
        try
        {
            content = Convert.FromBase64String(input?.ContentBase64 ?? "");
        }
        catch (FormatException)
        {
            error = "An attachment couldn't be read.";
            return false;
        }
        if (content.Length == 0)
        {
            error = "An attachment was empty.";
            return false;
        }
        if (content.Length > MaxBytes)
        {
            error = "Each attachment can be up to 10 MB.";
            return false;
        }
        var type = Sniff(content);
        if (type is null)
        {
            error = "Only PNG, JPG or PDF files can be attached.";
            return false;
        }
        file = new CheckedFile(SafeName(input?.FileName, type), type, content);
        error = null;
        return true;
    }

    [GeneratedRegex(@"[^A-Za-z0-9 _\-\.\(\)]")]
    private static partial Regex UnsafeCharacters();
}

public static partial class SupportText
{
    /// <summary>Trimmed, or null when empty; cut to the limit.</summary>
    public static string? Clean(string? value, int max)
    {
        var v = (value ?? "").Trim();
        return v.Length == 0 ? null : v.Length > max ? v[..max] : v;
    }

    /// <summary>Only this much of an email's HTML is converted (the text is cut to 20,000 characters anyway).</summary>
    public const int MaxHtmlChars = 200 * 1024;

    // Email HTML comes from anyone, so every pattern here runs in linear time (NonBacktracking: no backreferences, so
    // script and style are two alternatives instead of <(script|style)>...</\1>).
    private const RegexOptions Safe = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;

    private static readonly Regex ScriptOrStyle = new(@"<script\b[^>]*>.*?</script\s*>|<style\b[^>]*>.*?</style\s*>",
        Safe | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex LineBreakTag = new(@"<\s*(br|/p|/div|/li|/tr|/h[0-9])\s*/?>", Safe | RegexOptions.IgnoreCase);

    private static readonly Regex AnyTag = new("<[^>]+>", Safe);

    private static readonly Regex SpacesBeforeNewLine = new(@"[ \t]+\n", Safe);

    private static readonly Regex ManyNewLines = new(@"\n{3,}", Safe);

    /// <summary>
    /// A rough plain-text version of an email's HTML: tags out, line breaks kept, entities decoded. Only the first
    /// <see cref="MaxHtmlChars"/> characters are read.
    /// </summary>
    public static string FromHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        if (html.Length > MaxHtmlChars)
        {
            html = html[..MaxHtmlChars];
            // Don't leave half a tag at the cut.
            var open = html.LastIndexOf('<');
            if (open > html.LastIndexOf('>')) html = html[..open];
        }
        var text = ScriptOrStyle.Replace(html, "");
        text = LineBreakTag.Replace(text, "\n");
        text = AnyTag.Replace(text, "");
        text = System.Net.WebUtility.HtmlDecode(text);
        text = SpacesBeforeNewLine.Replace(text, "\n");
        text = ManyNewLines.Replace(text, "\n\n");
        return text.Trim();
    }

    /// <summary>The first line of a message, as a subject for a chat's ticket.</summary>
    public static string SubjectFrom(string text, string prefix)
    {
        var first = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        if (first.Length > 100) first = first[..100].TrimEnd() + "…";
        return prefix + first;
    }

    /// <summary>"Re: Fwd: [KAV-12] Subject" to "Subject".</summary>
    public static string StripReplyPrefixes(string subject)
    {
        var s = TicketReference().Replace(subject ?? "", "").Trim();
        while (true)
        {
            var next = ReplyPrefix().Replace(s, "").Trim();
            if (next == s) break;
            s = next;
        }
        return s.Length == 0 ? "(no subject)" : s;
    }

    /// <summary>The ticket reference in a subject, upper case: "[KAV-2026-000123]" or the older "[KAV-123]".</summary>
    public static string? TicketReferenceIn(string? subject)
    {
        var m = TicketReference().Match(subject ?? "");
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    public static string Normalise(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static bool LooksLikeEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= 256 && EmailShape().IsMatch(email.Trim());

    /// <summary>"a, B ,a" to ["a", "b"]: trimmed, lower case, no blanks or repeats. For tags and CC lists.</summary>
    public static List<string> SplitList(string? value) =>
        (value ?? "").Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Select(v => v.ToLowerInvariant()).Distinct().ToList();

    public static string Base64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [GeneratedRegex(@"\[\s*([A-Z]{2,10}-\d[\d-]{0,24})\s*\]", RegexOptions.IgnoreCase)]
    private static partial Regex TicketReference();

    [GeneratedRegex(@"^(re|fw|fwd|aw)\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex ReplyPrefix();

    [GeneratedRegex(@"^[^@\s<>]+@[^@\s<>]+\.[^@\s<>]+$")]
    private static partial Regex EmailShape();
}
