using System.Text;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// A plain-text email as MIME (RFC 5322), for sending through Microsoft Graph with the desk's own threading headers.
/// Header values never carry line breaks (a subject typed by a customer can't add headers); anything outside plain
/// ASCII is sent as UTF-8 encoded words, and the body as base64.
/// </summary>
public static class MimeText
{
    public static string Build(string fromAddress, string? fromName, OutboundEmail email, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        void Header(string name, string value) => sb.Append(name).Append(": ").Append(value).Append("\r\n");

        Header("From", Address(fromName, fromAddress));
        Header("To", Address(email.ToName, email.To));
        if (email.Cc is { Count: > 0 } cc) Header("Cc", string.Join(", ", cc.Select(c => Bare(c))));
        Header("Subject", Text(email.Subject));
        Header("Date", now.ToUniversalTime().ToString("r"));
        Header("Message-ID", Bare(email.MessageId));
        if (!string.IsNullOrWhiteSpace(email.InReplyTo))
        {
            Header("In-Reply-To", Bare(email.InReplyTo));
            Header("References", Bare(email.InReplyTo));
        }
        Header("MIME-Version", "1.0");
        Header("Content-Type", "text/plain; charset=utf-8");
        Header("Content-Transfer-Encoding", "base64");
        sb.Append("\r\n");

        var body = email.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(body));
        for (var i = 0; i < encoded.Length; i += 76)
            sb.Append(encoded, i, Math.Min(76, encoded.Length - i)).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>"Name" &lt;address&gt;, or just the address.</summary>
    private static string Address(string? name, string address)
    {
        var clean = OneLine(name).Trim();
        return clean.Length == 0 ? Bare(address) : $"{Phrase(clean)} <{Bare(address)}>";
    }

    /// <summary>An address or Message-ID: no line breaks, spaces or angle-bracket tricks beyond its own.</summary>
    private static string Bare(string value) => new(OneLine(value).Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static string OneLine(string? value) => (value ?? "").Replace('\r', ' ').Replace('\n', ' ');

    private static bool PlainAscii(string value) => value.All(c => c is >= ' ' and <= '~');

    /// <summary>A display name: quoted when plain ASCII, otherwise encoded words.</summary>
    private static string Phrase(string value) =>
        PlainAscii(value) ? "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : Encoded(value);

    /// <summary>Unstructured text (the subject): as is when plain ASCII, otherwise encoded words.</summary>
    private static string Text(string value)
    {
        var clean = OneLine(value).Trim();
        return PlainAscii(clean) ? clean : Encoded(clean);
    }

    /// <summary>UTF-8 "B" encoded words of at most 45 bytes each (75 characters encoded), never splitting a character.</summary>
    private static string Encoded(string value)
    {
        var words = new List<string>();
        var chunk = new List<byte>();
        foreach (var rune in value.EnumerateRunes())
        {
            Span<byte> buffer = stackalloc byte[4];
            var n = rune.EncodeToUtf8(buffer);
            if (chunk.Count + n > 45)
            {
                words.Add(Word(chunk));
                chunk.Clear();
            }
            chunk.AddRange(buffer[..n].ToArray());
        }
        if (chunk.Count > 0) words.Add(Word(chunk));
        return string.Join("\r\n ", words);
    }

    private static string Word(List<byte> bytes) => "=?utf-8?B?" + Convert.ToBase64String(bytes.ToArray()) + "?=";
}
