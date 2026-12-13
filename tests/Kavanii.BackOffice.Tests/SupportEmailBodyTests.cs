using System.Text;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Support;

namespace Kavanii.BackOffice.Tests;

public class SupportEmailBodyTests
{
    [Theory]
    [InlineData(MessageFrom.Support, "Sam Lee", "Sam")]
    [InlineData(MessageFrom.Support, "Kavanii Admin", null)] // a staff account named after Kavanii signs as the team
    [InlineData(MessageFrom.System, "Kavanii support", null)]
    [InlineData(MessageFrom.System, "Kavanii's assistant (automated)", "Kavanii's assistant (automated)")]
    public void Signs_with_the_first_name_the_team_or_the_assistant(string from, string author, string? expected) =>
        Assert.Equal(expected, SupportEmailBody.Signer(from, author));

    [Fact]
    public void Plain_text_has_the_message_signature_and_a_clear_ticket_block()
    {
        var text = SupportEmailBody.Text("Hi Pat,\r\n\r\nTry this.  \n", "Sam", "KAV-2026-000043", "Can't print");

        Assert.StartsWith("Hi Pat,\n\nTry this.\n\nSam\nKavanii Support\n\n", text);
        Assert.Contains("Ticket:  KAV-2026-000043\nSubject: Can't print\n", text);
        Assert.Contains(SupportEmailBody.ReplyHint, text);
        Assert.Contains(SupportEmailBody.InKavanii, text);
        Assert.Contains(SupportEmailBody.Privacy, text);
        Assert.DoesNotContain("Kavanii, Kavanii", text);
    }

    [Fact]
    public void Html_is_escaped_branded_and_links_web_addresses()
    {
        var html = SupportEmailBody.Html("Hi <b>Pat</b>,\n\nSee https://kavanii.com.au/help/print.\nThanks",
            null, "KAV-2026-000043", "Printer <script>alert(1)</script>");

        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<b>Pat</b>", html);
        Assert.Contains("Hi &lt;b&gt;Pat&lt;/b&gt;,", html);
        Assert.Contains("Printer &lt;script&gt;", html);
        Assert.Contains("<a href=\"https://kavanii.com.au/help/print\"", html);
        Assert.Contains("print</a>.<br>Thanks", html); // the full stop stays outside the link
        Assert.Contains("KAV-2026-000043", html);
        Assert.Contains("Need to reply?", html);
        Assert.Contains("mailto:support@kavanii.com.au", html);
        Assert.Equal(2, Regex.Matches(html, "<p style=\"margin:0 0 14px;\">").Count); // two paragraphs
    }

    [Fact]
    public void Mime_with_html_is_multipart_alternative_with_text_first()
    {
        var email = new OutboundEmail("pat@clinic.test", "Pat", "[KAV-2026-000001] Can't print", "Plain ✓", "<m-1@kavanii.test>",
            null, null, "<p>Rich ✓</p>");
        var mime = MimeText.Build("support@kavanii.com.au", "Kavanii Support", email, DateTimeOffset.UnixEpoch);

        var boundary = Regex.Match(mime, "multipart/alternative; boundary=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(boundary);
        var parts = mime.Split("--" + boundary).Skip(1).ToList();
        Assert.Equal(3, parts.Count); // text, html, closing "--"
        Assert.StartsWith("--", parts[2]);
        Assert.Equal("Plain ✓", Decode(parts[0], "text/plain"));
        Assert.Equal("<p>Rich ✓</p>", Decode(parts[1], "text/html"));
    }

    [Fact]
    public void Both_versions_carry_the_contact_footer_and_the_html_shows_the_logo()
    {
        var text = SupportEmailBody.Text("Hi", "Sam", "KAV-2026-000043", "Printing");
        var html = SupportEmailBody.Html("Hi", "Sam", "KAV-2026-000043", "Printing");
        foreach (var body in new[] { text, html })
        {
            Assert.Contains(SupportEmailBody.Phone, body);
            Assert.Contains(SupportEmailBody.SupportAddress, body);
            Assert.Contains(SupportEmailBody.WeekdayHours, body);
            Assert.Contains(SupportEmailBody.WeekendHours, body);
            Assert.Contains(SupportEmailBody.Office, body);
        }
        Assert.Contains("tel:+61291586559", html);
        Assert.True(SupportEmailBody.UsesLogo(html));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], SupportEmailBody.Logo[..4]);
    }

    [Fact]
    public void Mime_with_the_logo_sends_it_inline_with_its_content_id()
    {
        var html = SupportEmailBody.Html("Hi Pat", "Sam", "KAV-2026-000001", "Printing");
        var email = new OutboundEmail("pat@clinic.test", "Pat", "[KAV-2026-000001] Printing", "Hi Pat", "<m-2@kavanii.test>",
            null, null, html);
        var mime = MimeText.Build("support@kavanii.com.au", "Kavanii Support", email, DateTimeOffset.UnixEpoch);

        var related = Regex.Match(mime, "multipart/related; type=\"multipart/alternative\"; boundary=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(related);
        var parts = mime.Split("--" + related).Skip(1).ToList();
        Assert.Equal(3, parts.Count); // the alternatives, the logo, closing "--"
        Assert.Contains("multipart/alternative", parts[0]);
        Assert.Contains("Content-ID: <" + SupportEmailBody.LogoCid + ">", parts[1]);
        Assert.Contains("Content-Disposition: inline", parts[1]);
        var logo = Convert.FromBase64String(parts[1].Split("\r\n\r\n", 2)[1].Replace("\r\n", ""));
        Assert.Equal(SupportEmailBody.Logo, logo);
    }

    private static string Decode(string part, string type)
    {
        Assert.Contains($"Content-Type: {type}; charset=utf-8", part);
        var body = part.Split("\r\n\r\n", 2)[1].Replace("\r\n", "");
        return Encoding.UTF8.GetString(Convert.FromBase64String(body));
    }
}
