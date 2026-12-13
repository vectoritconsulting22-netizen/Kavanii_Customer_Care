using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// The body of a support email to a customer: the message, who sent it, then a block with the ticket number and
/// subject, how to reply and the privacy reminder. Made twice: plain text (always) and HTML in Kavanii's colours. The
/// HTML uses tables and inline styles only, so it looks the same in Outlook, Gmail and Apple Mail. Mail servers may add
/// their own disclaimer below it.
/// </summary>
public static partial class SupportEmailBody
{
    public const string Team = "Kavanii Support";
    public const string ReplyHint = "Just reply to this email and we'll add it to your ticket.";
    public const string InKavanii = "You can also see your ticket in Kavanii: Support > My support tickets.";
    public const string Privacy = "For privacy, please don't include patient names or health details.";

    // Contact details in every email's footer.
    public const string Phone = "+61 2 9158 6559";
    public const string PhoneLink = "+61291586559";
    public const string SupportAddress = "support@kavanii.com.au";
    public const string WeekdayHours = "9:00 am to 9:00 pm Sydney time";
    public const string WeekendHours = "By prior appointment, subject to support team availability";
    public const string Office = "526/368 Sussex St, Sydney NSW 2000, Australia";

    /// <summary>Content-ID of the logo, sent inside the email (<see cref="Logo"/>) and shown with <c>cid:</c>.</summary>
    public const string LogoCid = "kavanii-logo@kavanii.com.au";

    private static readonly Lazy<byte[]> LogoBytes = new(() =>
    {
        using var stream = typeof(SupportEmailBody).Assembly.GetManifestResourceStream("Email.kavanii-logo-white.png")
                           ?? throw new InvalidOperationException("The email logo isn't embedded in the build.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    });

    /// <summary>The white Kavanii logo (PNG, 654 × 165) for the navy header.</summary>
    public static byte[] Logo => LogoBytes.Value;

    /// <summary>True when the HTML shows the inline logo, so the sender must attach it.</summary>
    public static bool UsesLogo(string? html) => html?.Contains("cid:" + LogoCid, StringComparison.Ordinal) == true;

    private const string Navy = "#191e57";
    private const string Violet = "#5b47b8";
    private const string Lavender = "#efeafa";
    private const string Ink = "#1c1b1b";
    private const string Muted = "#5c5b63";
    private const string Line = "#e4e1ea";
    private const string Page = "#f3f2f4";
    private const string Font = "Arial, Helvetica, sans-serif";

    /// <summary>
    /// The name to sign with: support staff by first name; the desk itself (or a staff account named after Kavanii)
    /// as the team; anyone else (the automated assistant) by their name. Null when the team signs.
    /// </summary>
    public static string? Signer(string from, string? authorName)
    {
        var name = (authorName ?? "").Trim();
        if (from == MessageFrom.Support)
        {
            var first = SupportDesk.FirstName(name);
            return first.StartsWith("Kavanii", StringComparison.OrdinalIgnoreCase) ? null : first;
        }
        return name.Length == 0 || name.StartsWith("Kavanii support", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    public static string Text(string message, string? signer, string ticketNumber, string subject)
    {
        var rule = new string('-', 48);
        var sb = new StringBuilder();
        sb.Append(Normalise(message)).Append("\n\n");
        if (signer is not null) sb.Append(signer).Append('\n');
        sb.Append(Team).Append("\n\n");
        sb.Append(rule).Append('\n');
        sb.Append("Ticket:  ").Append(ticketNumber).Append('\n');
        sb.Append("Subject: ").Append(OneLine(subject)).Append("\n\n");
        sb.Append(ReplyHint).Append('\n');
        sb.Append(InKavanii).Append("\n\n");
        sb.Append(Privacy).Append('\n');
        sb.Append(rule).Append("\n\n");
        sb.Append("Customer support\n").Append(Phone).Append('\n').Append(SupportAddress).Append("\n\n");
        sb.Append("Support hours\n");
        sb.Append("Monday – Friday: ").Append(WeekdayHours).Append('\n');
        sb.Append("Saturday – Sunday: ").Append(WeekendHours).Append("\n\n");
        sb.Append("Office\n").Append(Office);
        return sb.ToString();
    }

    public static string Html(string message, string? signer, string ticketNumber, string subject)
    {
        var e = (string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">")
          .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
          .Append("<meta name=\"color-scheme\" content=\"light\"><title>").Append(e($"{ticketNumber} {OneLine(subject)}"))
          .Append("</title></head>");
        sb.Append($"<body style=\"margin:0;padding:0;background:{Page};\">");
        // Preview text in the inbox list: the start of the message, not the header.
        sb.Append("<div style=\"display:none;max-height:0;overflow:hidden;mso-hide:all;\">")
          .Append(e(Preview(message))).Append("</div>");
        sb.Append($"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"background:{Page};\">")
          .Append("<tr><td align=\"center\" style=\"padding:24px 12px;\">");
        sb.Append($"<table role=\"presentation\" width=\"600\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"width:100%;max-width:600px;background:#ffffff;border:1px solid {Line};border-radius:8px;\">");

        // Header: the Kavanii logo and "Support".
        sb.Append($"<tr><td style=\"background:{Navy};padding:20px 28px;border-radius:8px 8px 0 0;font-family:{Font};\">")
          .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\"><tr>")
          .Append($"<td style=\"vertical-align:middle;\"><img src=\"cid:{LogoCid}\" width=\"128\" height=\"32\" alt=\"Kavanii\" ")
          .Append($"style=\"display:block;width:128px;height:32px;border:0;outline:none;color:#ffffff;font-family:{Font};font-size:22px;font-weight:bold;\"></td>")
          .Append($"<td style=\"vertical-align:middle;padding-left:12px;font-family:{Font};font-size:15px;color:#d9cff3;\">Support</td>")
          .Append("</tr></table></td></tr>");

        // The message.
        sb.Append($"<tr><td style=\"padding:24px 28px 4px;font-family:{Font};font-size:15px;line-height:1.55;color:{Ink};\">");
        foreach (var paragraph in Paragraphs(message))
            sb.Append("<p style=\"margin:0 0 14px;\">").Append(Inline(paragraph)).Append("</p>");
        sb.Append("</td></tr>");

        // Signature.
        sb.Append($"<tr><td style=\"padding:2px 28px 22px;font-family:{Font};font-size:15px;line-height:1.45;color:{Ink};\">");
        if (signer is not null) sb.Append("<strong>").Append(e(signer)).Append("</strong><br>");
        sb.Append($"<span style=\"color:{Muted};\">").Append(Team).Append("</span></td></tr>");

        // Ticket details, how to reply, privacy.
        sb.Append("<tr><td style=\"padding:0 28px 24px;\">")
          .Append($"<table role=\"presentation\" width=\"100%\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\" style=\"background:{Lavender};border-radius:6px;\">")
          .Append($"<tr><td style=\"padding:16px 18px;font-family:{Font};font-size:14px;line-height:1.5;color:{Ink};\">")
          .Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\">")
          .Append($"<tr><td style=\"padding:0 14px 4px 0;font-family:{Font};font-size:13px;color:{Muted};\">Ticket</td>")
          .Append($"<td style=\"padding:0 0 4px;font-family:{Font};font-size:14px;font-weight:bold;color:{Ink};\">").Append(e(ticketNumber)).Append("</td></tr>")
          .Append($"<tr><td style=\"padding:0 14px 0 0;font-family:{Font};font-size:13px;color:{Muted};vertical-align:top;\">Subject</td>")
          .Append($"<td style=\"font-family:{Font};font-size:14px;color:{Ink};\">").Append(e(OneLine(subject))).Append("</td></tr>")
          .Append("</table>")
          .Append($"<p style=\"margin:12px 0 0;\"><strong>Need to reply?</strong> ").Append(e(ReplyHint)).Append("<br>")
          .Append(e("You can also see your ticket in Kavanii under ")).Append("<strong>Support &rsaquo; My support tickets</strong>.</p>")
          .Append($"<p style=\"margin:10px 0 0;padding-top:10px;border-top:1px solid #d9cff3;font-size:13px;color:{Muted};\">")
          .Append(e(Privacy)).Append("</p>")
          .Append("</td></tr></table></td></tr>");

        // Footer: how to reach support, the hours and the office.
        var heading = $"margin:0 0 4px;font-family:{Font};font-size:12px;font-weight:bold;color:{Ink};text-transform:uppercase;letter-spacing:0.4px;";
        var line = $"margin:0;font-family:{Font};font-size:13px;line-height:1.55;color:{Muted};";
        var link = $"color:{Violet};text-decoration:none;";
        sb.Append($"<tr><td style=\"padding:20px 28px 24px;border-top:1px solid {Line};background:#faf9fb;border-radius:0 0 8px 8px;\">")
          .Append($"<p style=\"{heading}\">Customer support</p>")
          .Append($"<p style=\"{line}\"><a href=\"tel:{PhoneLink}\" style=\"{link}\">{Phone}</a><br>")
          .Append($"<a href=\"mailto:{SupportAddress}\" style=\"{link}\">{SupportAddress}</a></p>")
          .Append($"<p style=\"{heading}padding-top:14px;\">Support hours</p>")
          .Append($"<p style=\"{line}\"><strong style=\"color:{Ink};\">Monday &ndash; Friday:</strong> {e(WeekdayHours)}<br>")
          .Append($"<strong style=\"color:{Ink};\">Saturday &ndash; Sunday:</strong> {e(WeekendHours)}</p>")
          .Append($"<p style=\"{heading}padding-top:14px;\">Office</p>")
          .Append($"<p style=\"{line}\">{e(Office)}</p>")
          .Append("</td></tr>");

        sb.Append("</table></td></tr></table></body></html>");
        return sb.ToString();
    }

    private static string Normalise(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();

    private static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static IEnumerable<string> Paragraphs(string message) =>
        BlankLines().Split(Normalise(message)).Select(p => p.Trim('\n')).Where(p => p.Trim().Length > 0);

    /// <summary>One paragraph as HTML: encoded, web links made clickable, single line breaks kept.</summary>
    private static string Inline(string paragraph)
    {
        var encoded = WebUtility.HtmlEncode(paragraph);
        var linked = Links().Replace(encoded, m =>
        {
            var url = m.Value;
            var trail = "";
            while (url.Length > 0 && ".,;:!?)".Contains(url[^1])) { trail = url[^1] + trail; url = url[..^1]; }
            return $"<a href=\"{url}\" style=\"color:{Violet};\">{url}</a>{trail}";
        });
        return linked.Replace("\n", "<br>");
    }

    private static string Preview(string message)
    {
        var flat = Spaces().Replace(Normalise(message), " ").Trim();
        return flat.Length <= 140 ? flat : flat[..140].TrimEnd() + "…";
    }

    [GeneratedRegex(@"\n[ \t]*\n+")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"https?://[^\s<>""']+")]
    private static partial Regex Links();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
