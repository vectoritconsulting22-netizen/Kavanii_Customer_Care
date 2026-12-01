using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Kavanii.BackOffice.Api.Security;

/// <summary>Time-based one-time passwords, RFC 6238 (HMAC-SHA1, 30-second steps), built on RFC 4226 HOTP.</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    public const int Digits = 6;
    public const int SecretBytes = 20;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

    /// <summary>RFC 4226 HOTP value for a counter.</summary>
    public static string Compute(byte[] key, long counter, int digits = Digits)
    {
        Span<byte> message = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(message, counter);
        var hash = HMACSHA1.HashData(key, message);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
                     | (hash[offset + 1] << 16)
                     | (hash[offset + 2] << 8)
                     | hash[offset + 3];

        var modulo = 1;
        for (var i = 0; i < digits; i++) modulo *= 10;
        return (binary % modulo).ToString(new string('0', digits));
    }

    public static long CounterAt(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    public static string ComputeAt(byte[] key, DateTimeOffset time, int digits = Digits) =>
        Compute(key, CounterAt(time), digits);

    /// <summary>Checks a 6-digit code for the current step and one step either side (clock drift).</summary>
    public static bool Verify(byte[] key, string? code, DateTimeOffset now, int window = 1) =>
        MatchStep(key, code, now, window) is not null;

    /// <summary>
    /// The step a 6-digit code belongs to (current step and one either side), or null when it matches none. When
    /// <paramref name="lastAcceptedStep"/> is given, a code from that step or earlier is refused, so a code can't be
    /// used twice.
    /// </summary>
    public static long? MatchStep(byte[] key, string? code, DateTimeOffset now, int window = 1, long? lastAcceptedStep = null)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var cleaned = code.Replace(" ", "").Replace("-", "");
        if (cleaned.Length != Digits || !cleaned.All(char.IsAsciiDigit)) return null;

        var given = Encoding.ASCII.GetBytes(cleaned);
        var counter = CounterAt(now);
        long? matched = null;
        for (var i = -window; i <= window; i++)
        {
            var expected = Encoding.ASCII.GetBytes(Compute(key, counter + i));
            // Check every step (no early exit) so timing doesn't reveal which step matched.
            if (CryptographicOperations.FixedTimeEquals(expected, given)) matched = counter + i;
        }
        if (matched is null) return null;
        return lastAcceptedStep is { } last && matched <= last ? null : matched;
    }

    /// <summary>The URI authenticator apps read from a QR code.</summary>
    public static string OtpAuthUri(string issuer, string account, string base32Secret)
    {
        var label = Uri.EscapeDataString($"{issuer}:{account}");
        return $"otpauth://totp/{label}?secret={base32Secret}&issuer={Uri.EscapeDataString(issuer)}" +
               $"&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
    }
}

/// <summary>RFC 4648 base32 without padding, as authenticator apps expect.</summary>
public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string Encode(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) sb.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] Decode(string text)
    {
        var cleaned = text.Trim().TrimEnd('=').Replace(" ", "").ToUpperInvariant();
        var output = new List<byte>(cleaned.Length * 5 / 8);
        int buffer = 0, bits = 0;
        foreach (var c in cleaned)
        {
            var value = Alphabet.IndexOf(c);
            if (value < 0) throw new FormatException("Not a base32 string.");
            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((buffer >> (bits - 8)) & 0xFF));
                bits -= 8;
            }
        }
        return output.ToArray();
    }
}
