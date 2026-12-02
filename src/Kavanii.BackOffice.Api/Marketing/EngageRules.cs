using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>The composed SMS: the text that goes out, its length, its parts, and why it can't go (if it can't).</summary>
public sealed record SmsComposition(string Text, int Length, int Segments, bool Unicode, string? Problem, string? Warning);

/// <summary>A rendered marketing email: subject, plain text, HTML, and the links in it (in order).</summary>
public sealed record RenderedEmail(string Subject, string Text, string Html, IReadOnlyList<string> Links);

/// <summary>
/// Plain rules for the Engage part of Marketing (audience, sequences, email and SMS), kept free of the database so
/// they're easy to test and review: consent, tags, CSV, SMS length, the email body and its Spam Act footer.
/// </summary>
public static partial class EngageRules
{
    // ---------- Addresses and tags ----------

    public static string? Email(string? value)
    {
        var e = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(e) || e.Length > 254) return null;
        return EmailPattern().IsMatch(e) ? e : null;
    }

    /// <summary>An Australian mobile as 04xxxxxxxx (from "0412 345 678", "+61 412 345 678" or "61412345678"). Null otherwise.</summary>
    public static string? Mobile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (digits.StartsWith("61") && digits.Length == 11) digits = "0" + digits[2..];
        return digits.Length == 10 && digits.StartsWith("04") ? digits : null;
    }

    /// <summary>"Expo 2026, Physio " becomes ["expo-2026", "physio"]. Letters, digits and dashes; at most 20 tags.</summary>
    public static List<string> Tags(string? text) =>
        (text ?? "").Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(Tag).OfType<string>().Distinct().Take(20).ToList();

    public static string? Tag(string? text)
    {
        var t = TagChars().Replace((text ?? "").Trim().ToLowerInvariant().Replace(' ', '-'), "");
        t = t.Trim('-');
        return t.Length == 0 ? null : t.Length > 60 ? t[..60] : t;
    }

    public static string StoreTags(IEnumerable<string> tags) => "," + string.Join(',', tags.Distinct()) + (tags.Any() ? "," : "");

    public static List<string> ReadTags(string? stored) =>
        (stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    // ---------- Consent ----------

    /// <summary>
    /// Why this subscriber can't get a marketing message on this channel, or null when they can: they need an address,
    /// express consent with a date and a source, and must not have unsubscribed.
    /// </summary>
    public static string? CannotMessage(MarketingSubscriber s, string channel, bool suppressed)
    {
        var sms = channel == "sms";
        var address = sms ? s.Mobile : s.Email;
        var (consent, when, source) = sms
            ? (s.SmsConsent, s.SmsConsentUtc, s.SmsConsentSource)
            : (s.EmailConsent, s.EmailConsentUtc, s.EmailConsentSource);
        if (address is null) return sms ? "No Australian mobile number" : "No email address";
        if (suppressed) return "Unsubscribed";
        if (!consent) return "No consent";
        if (when is null || string.IsNullOrWhiteSpace(source)) return "Consent has no date or source";
        return null;
    }

    /// <summary>Content that may be sent: approved (or published) and of the channel's type.</summary>
    public static string? CannotSendContent(ContentDraft? d, string channel)
    {
        if (d is null) return "Choose approved content to send.";
        var type = channel == "sms" ? ContentTypes.Sms : ContentTypes.Email;
        if (d.Type != type) return channel == "sms" ? "Choose SMS content." : "Choose email content.";
        if (d.Status is not (ContentStatuses.Approved or ContentStatuses.Published))
            return $"\"{d.Title}\" is {d.Status.Replace('-', ' ')}; it needs approval by a second person first.";
        if (string.IsNullOrWhiteSpace(d.Body)) return $"\"{d.Title}\" has no text.";
        return null;
    }

    // ---------- SMS ----------

    public const string OptOut = "Reply STOP to opt out";

    // The GSM 03.38 basic character set (plus the extension characters, which count as two).
    private const string Gsm = "@£$¥èéùìòÇ\nØø\rÅåΔ_ΦΓΛΩΠΨΣΘΞÆæßÉ !\"#¤%&'()*+,-./0123456789:;<=>?¡ABCDEFGHIJKLMNOPQRSTUVWXYZÄÖÑÜ§¿abcdefghijklmnopqrstuvwxyzäöñüà";
    private const string GsmExtended = "^{}\\[~]|€";

    /// <summary>
    /// The SMS as it goes out: "{sender}: {text} Reply STOP to opt out". At most 2 parts: 160 characters in one SMS,
    /// 306 in two (70 and 134 when it needs Unicode, for example emoji). Longer messages are refused.
    /// </summary>
    public static SmsComposition ComposeSms(string? senderName, string? body)
    {
        var text = Regex.Replace((body ?? "").Trim(), @"\s+", " ");
        var sender = string.IsNullOrWhiteSpace(senderName) ? "Kavanii" : senderName.Trim();
        if (text.Length == 0) return new SmsComposition("", 0, 0, false, "Write the message first.", null);
        if (text.Contains("STOP", StringComparison.Ordinal) && text.Contains("opt out", StringComparison.OrdinalIgnoreCase))
            text = text.Replace(OptOut, "", StringComparison.OrdinalIgnoreCase).Trim();
        var full = (text.StartsWith(sender + ":", StringComparison.OrdinalIgnoreCase) ? text : $"{sender}: {text}") +
                   (text.EndsWith('.') || text.EndsWith('!') || text.EndsWith('?') ? " " : ". ") + OptOut;
        var unicode = full.Any(c => !Gsm.Contains(c) && !GsmExtended.Contains(c));
        var length = unicode ? full.Length : full.Sum(c => GsmExtended.Contains(c) ? 2 : 1);
        var (one, two) = unicode ? (70, 134) : (160, 306);
        if (length > two)
            return new SmsComposition(full, length, 0, unicode,
                $"This SMS is {length} characters with the sender name and opt-out added; the most is {two}" +
                (unicode ? " (it has emoji or special characters, which halve the room)." : "."), null);
        var segments = length <= one ? 1 : 2;
        return new SmsComposition(full, length, segments, unicode, null,
            segments == 2 ? $"Over {one} characters, so it goes as 2 SMS (costs twice as much)." : null);
    }

    /// <summary>Twilio's opt-out words. A reply that is just one of these unsubscribes the number.</summary>
    public static readonly string[] StopWords = ["STOP", "STOPALL", "UNSUBSCRIBE", "CANCEL", "END", "QUIT", "OPTOUT", "OPT-OUT", "OPT OUT", "REVOKE"];

    public static bool IsStop(string? body)
    {
        var t = Regex.Replace((body ?? "").Trim().ToUpperInvariant(), @"[\s\.!]+$", "");
        return StopWords.Contains(t);
    }

    // ---------- Email ----------

    /// <summary>Random, URL safe, 22 characters (128 bits).</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// The footer every marketing email carries (Spam Act 2003): who sent it, their postal address, why they're getting
    /// it, and an unsubscribe link that works straight away.
    /// </summary>
    public static string FooterText(string senderName, string postalAddress, string unsubscribeUrl) =>
        $"You're getting this because you agreed to hear from {senderName}.\n{senderName}, {postalAddress}\n" +
        $"Unsubscribe: {unsubscribeUrl}";

    /// <summary>
    /// Renders approved Markdown content as a plain-text and simple HTML email. Links in the HTML go through
    /// <paramref name="clickUrl"/> (given the link's number); the open pixel and footer are added at the end.
    /// {{name}} and {{practice}} are replaced with the subscriber's details.
    /// </summary>
    public static RenderedEmail RenderEmail(ContentDraft d, MarketingSubscriber s, string senderName, string postalAddress,
        string unsubscribeUrl, Func<int, string> clickUrl, string? pixelUrl)
    {
        string Fill(string text) => text
            .Replace("{{name}}", FirstName(s.Name) ?? "there", StringComparison.OrdinalIgnoreCase)
            .Replace("{{practice}}", s.PracticeName ?? "your practice", StringComparison.OrdinalIgnoreCase);

        var body = Fill(d.Body.Replace("\r\n", "\n").Trim());
        var subject = Fill(d.Title).Replace('\n', ' ');
        var links = new List<string>();
        int LinkIndex(string url)
        {
            var i = links.IndexOf(url);
            if (i >= 0) return i;
            links.Add(url);
            return links.Count - 1;
        }

        // Plain text: Markdown links become "text (url)".
        var text = MarkdownLink().Replace(body, m => $"{m.Groups[1].Value} ({m.Groups[2].Value})") + "\n\n--\n" +
                   FooterText(senderName, postalAddress, unsubscribeUrl);

        // HTML: escape everything, then add back headings, bold, links and paragraphs.
        var html = new StringBuilder();
        foreach (var block in Regex.Split(body, @"\n\s*\n"))
        {
            var lines = block.Split('\n');
            var first = lines[0].TrimStart();
            if (first.StartsWith('#'))
            {
                var level = Math.Clamp(first.TakeWhile(c => c == '#').Count(), 1, 3);
                html.Append($"<h{level} style=\"font-size:{(level == 1 ? "20" : "17")}px;margin:0 0 12px\">")
                    .Append(Inline(first.TrimStart('#').Trim(), LinkIndex, clickUrl)).Append($"</h{level}>");
                lines = lines[1..];
                if (lines.Length == 0) continue;
            }
            if (lines.All(l => l.TrimStart().StartsWith("- ") || l.TrimStart().StartsWith("* ")))
            {
                html.Append("<ul style=\"margin:0 0 14px;padding-left:20px\">");
                foreach (var l in lines) html.Append("<li>").Append(Inline(l.TrimStart()[2..], LinkIndex, clickUrl)).Append("</li>");
                html.Append("</ul>");
            }
            else
                html.Append("<p style=\"margin:0 0 14px\">")
                    .Append(string.Join("<br>", lines.Select(l => Inline(l, LinkIndex, clickUrl)))).Append("</p>");
        }
        var footer = WebUtility.HtmlEncode($"You're getting this because you agreed to hear from {senderName}.") +
                     "<br>" + WebUtility.HtmlEncode($"{senderName}, {postalAddress}") +
                     $"<br><a href=\"{WebUtility.HtmlEncode(unsubscribeUrl)}\" style=\"color:#555\">Unsubscribe</a>";
        var page = "<!doctype html><html lang=\"en-AU\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" " +
                   "content=\"width=device-width,initial-scale=1\"><title>" + WebUtility.HtmlEncode(subject) + "</title></head>" +
                   "<body style=\"margin:0;padding:24px;background:#f6f7f9\"><div style=\"max-width:600px;margin:0 auto;" +
                   "background:#fff;padding:24px;border-radius:8px;font-family:Inter,Arial,sans-serif;font-size:15px;" +
                   "line-height:1.55;color:#1b2333\">" + html +
                   "<hr style=\"border:0;border-top:1px solid #e3e6eb;margin:24px 0 12px\"><p style=\"font-size:12px;" +
                   "color:#555;margin:0\">" + footer + "</p></div>" +
                   (pixelUrl is null ? "" : $"<img src=\"{WebUtility.HtmlEncode(pixelUrl)}\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block\">") +
                   "</body></html>";
        return new RenderedEmail(subject, text, page, links);
    }

    private static string Inline(string line, Func<string, int> linkIndex, Func<int, string> clickUrl)
    {
        // Pull links out first, so their text and URL are escaped on their own.
        var parts = new StringBuilder();
        var last = 0;
        foreach (Match m in AnyLink().Matches(line))
        {
            parts.Append(Bold(WebUtility.HtmlEncode(line[last..m.Index])));
            var (label, url) = m.Groups[1].Success ? (m.Groups[1].Value, m.Groups[2].Value) : (m.Value, m.Value);
            if (IsWebLink(url))
                parts.Append($"<a href=\"{WebUtility.HtmlEncode(clickUrl(linkIndex(url)))}\" style=\"color:#1f5fd6\">")
                    .Append(WebUtility.HtmlEncode(label)).Append("</a>");
            else parts.Append(WebUtility.HtmlEncode(m.Value));
            last = m.Index + m.Length;
        }
        parts.Append(Bold(WebUtility.HtmlEncode(line[last..])));
        return parts.ToString();
    }

    private static string Bold(string escaped) => BoldPattern().Replace(escaped, "<strong>$1</strong>");

    public static bool IsWebLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http";

    public static string? FirstName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

    // ---------- CSV ----------

    /// <summary>RFC 4180 CSV: quoted fields with commas, quotes ("") and line breaks. A leading BOM is ignored.</summary>
    public static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var i = text.Length > 0 && text[0] == '﻿' ? 1 : 0;
        // Tab-separated exports (Google Ads offers them) are read the same way.
        var firstLine = text.Split('\n')[0];
        var sep = firstLine.Count(c => c == '\t') > firstLine.Count(c => c == ',') ? '\t' : ',';
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows.Where(r => r.Any(x => !string.IsNullOrWhiteSpace(x))).ToList();
    }

    public sealed record ImportRow(int Line, string? Name, string? Practice, string? Email, string? Mobile,
        List<string> Tags, DateTime? ConsentUtc, string? Problem);

    /// <summary>
    /// Subscribers from a CSV with a header row. Columns (any order, case ignored): email, mobile (or phone), name (or
    /// first name + last name), practice (or company), tags, consent date (optional; when they agreed).
    /// </summary>
    public static (List<ImportRow> Rows, string? Problem) ParseSubscriberCsv(string text)
    {
        var rows = ParseCsv(text);
        if (rows.Count == 0) return ([], "The file is empty.");
        var header = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));
        var email = Col("email", "email address", "e-mail");
        var mobile = Col("mobile", "mobile number", "phone", "mobile phone", "sms");
        var name = Col("name", "full name", "contact name");
        var first = Col("first name", "firstname", "given name");
        var last = Col("last name", "lastname", "surname", "family name");
        var practice = Col("practice", "practice name", "company", "business", "organisation", "organization");
        var tags = Col("tags", "tag");
        var consent = Col("consent date", "consented", "consent", "opted in", "date agreed");
        if (email < 0 && mobile < 0) return ([], "Add a header row with an \"email\" or \"mobile\" column.");
        var result = new List<ImportRow>();
        for (var r = 1; r < rows.Count; r++)
        {
            string? Get(int i) => i >= 0 && i < rows[r].Count && !string.IsNullOrWhiteSpace(rows[r][i]) ? rows[r][i].Trim() : null;
            var rawEmail = Get(email);
            var rawMobile = Get(mobile);
            var e = Email(rawEmail);
            var m = Mobile(rawMobile);
            var joined = string.Join(' ', new[] { Get(first), Get(last) }.OfType<string>());
            var fullName = Get(name) ?? (joined.Length > 0 ? joined : null);
            DateTime? when = null;
            string? problem = null;
            if (Get(consent) is { } c)
            {
                if (ParseDay(c, monthFirst: false) is { } day) when = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
                else problem = $"The consent date \"{c}\" isn't a date.";
            }
            if (rawEmail is not null && e is null) problem ??= $"\"{rawEmail}\" isn't an email address.";
            if (rawMobile is not null && m is null) problem ??= $"\"{rawMobile}\" isn't an Australian mobile.";
            if (e is null && m is null) problem ??= "No email address or mobile.";
            result.Add(new ImportRow(r + 1, Cut(fullName, 200), Cut(Get(practice), 300), e, m, Tags(Get(tags)), when, problem));
        }
        return (result, result.Count == 0 ? "There are no rows under the header." : null);
    }

    private static readonly string[] DayFirst =
        ["yyyy-MM-dd", "d/M/yyyy", "d/M/yy", "d-M-yyyy", "d.M.yyyy", "d MMM yyyy", "d MMMM yyyy", "MMM d, yyyy",
         "MMMM d, yyyy", "ddd, MMM d, yyyy", "ddd d MMM yyyy", "yyyy/MM/dd", "yyyyMMdd"];

    private static readonly string[] MonthFirst =
        ["yyyy-MM-dd", "M/d/yyyy", "M/d/yy", "MMM d, yyyy", "MMMM d, yyyy", "ddd, MMM d, yyyy", "d MMM yyyy", "yyyy/MM/dd"];

    /// <summary>A day from the formats ad platforms and spreadsheets export. Slashes are day first unless <paramref name="monthFirst"/>.</summary>
    public static DateOnly? ParseDay(string? text, bool monthFirst)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (t.Length > 10 && t[10] == 'T') t = t[..10]; // 2026-11-01T00:00:00
        if (t.Length > 10 && char.IsDigit(t[0]) && t.Contains(' ') && t.IndexOf(' ') >= 8 && t[..t.IndexOf(' ')].Contains('/'))
            t = t[..t.IndexOf(' ')]; // "1/11/2026 0:00"
        return DateOnly.TryParseExact(t, monthFirst ? MonthFirst : DayFirst, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
    }

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    [GeneratedRegex(@"^[^@\s,;<>""]+@[^@\s,;<>""]+\.[a-z]{2,}$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"[^a-z0-9\-]")]
    private static partial Regex TagChars();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)\s]+)\)|https?://[^\s<>()""]+[^\s<>()"".,;:!?]")]
    private static partial Regex AnyLink();

    [GeneratedRegex(@"\*\*([^*]+)\*\*")]
    private static partial Regex BoldPattern();
}
