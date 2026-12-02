using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// X-Twilio-Signature, as Twilio documents it for form-encoded webhooks
/// (https://www.twilio.com/docs/usage/webhooks/webhooks-security): take the full URL Twilio requested (with its query
/// string, exactly as configured), append every POST parameter sorted by name as name immediately followed by value (no
/// separators), HMAC-SHA1 that with the account's auth token, and Base64 the result. Twilio's SDKs also try the URL with
/// and without the default port, so this does the same.
/// </summary>
public static class TwilioSignature
{
    public const string Header = "X-Twilio-Signature";

    public static string Compute(string authToken, string url, IEnumerable<KeyValuePair<string, string>> form)
    {
        var data = new StringBuilder(url);
        foreach (var (key, value) in form.OrderBy(p => p.Key, StringComparer.Ordinal).ThenBy(p => p.Value, StringComparer.Ordinal))
            data.Append(key).Append(value);
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(authToken));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(data.ToString())));
    }

    public static bool IsValid(string? authToken, string url, IEnumerable<KeyValuePair<string, string>> form, string? signature)
    {
        if (string.IsNullOrEmpty(authToken) || string.IsNullOrEmpty(signature)) return false;
        var pairs = form.ToList();
        foreach (var candidate in UrlVariants(url))
        {
            var expected = Compute(authToken, candidate, pairs);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature)))
                return true;
        }
        return false;
    }

    /// <summary>The URL as given, and with the default port added or removed (Twilio may sign either).</summary>
    private static IEnumerable<string> UrlVariants(string url)
    {
        yield return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) yield break;
        var defaultPort = uri.Scheme == Uri.UriSchemeHttps ? 443 : 80;
        var withPort = $"{uri.Scheme}://{uri.Host}:{defaultPort}{uri.PathAndQuery}";
        var withoutPort = $"{uri.Scheme}://{uri.Host}{uri.PathAndQuery}";
        if (uri.IsDefaultPort)
        {
            if (withPort != url) yield return withPort;
            if (withoutPort != url) yield return withoutPort;
        }
    }
}

/// <summary>
/// Twilio Voice access tokens (https://www.twilio.com/docs/iam/access-tokens): a JWT signed HS256 with the API key
/// secret, header <c>{"typ":"JWT","alg":"HS256","cty":"twilio-fpa;v=1"}</c>, claims jti (API key SID plus a random
/// part), iss (API key SID), sub (account SID), iat, nbf, exp (at most 24 hours), and
/// <c>grants: { identity, voice: { incoming: { allow }, outgoing: { application_sid } } }</c>. Identities may only hold
/// letters, digits and underscores.
/// </summary>
public static class TwilioAccessToken
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromHours(1);

    public static string Identity(Guid staffId) => "staff_" + staffId.ToString("N");

    public static Guid? StaffOf(string? identity)
    {
        var id = (identity ?? "").StartsWith("client:", StringComparison.Ordinal) ? identity![7..] : identity ?? "";
        return id.StartsWith("staff_", StringComparison.Ordinal) && Guid.TryParseExact(id[6..], "N", out var g) ? g : null;
    }

    public static string CreateVoiceToken(TwilioOptions o, string identity, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        var ttl = lifetime ?? DefaultLifetime;
        if (ttl > TimeSpan.FromHours(24)) ttl = TimeSpan.FromHours(24);
        var iat = now.ToUnixTimeSeconds();
        var header = new Dictionary<string, object> { ["typ"] = "JWT", ["alg"] = "HS256", ["cty"] = "twilio-fpa;v=1" };
        var payload = new Dictionary<string, object>
        {
            ["jti"] = $"{o.ApiKeySid}-{iat}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant()}",
            ["iss"] = o.ApiKeySid!,
            ["sub"] = o.AccountSid!,
            ["iat"] = iat,
            ["nbf"] = iat,
            ["exp"] = iat + (long)ttl.TotalSeconds,
            ["grants"] = new Dictionary<string, object>
            {
                ["identity"] = identity,
                ["voice"] = new Dictionary<string, object>
                {
                    ["incoming"] = new Dictionary<string, object> { ["allow"] = true },
                    ["outgoing"] = new Dictionary<string, object> { ["application_sid"] = o.TwimlAppSid! },
                },
            },
        };
        var unsigned = B64(JsonSerializer.SerializeToUtf8Bytes(header)) + "." + B64(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(o.ApiKeySecret!), Encoding.ASCII.GetBytes(unsigned));
        return unsigned + "." + B64(signature);
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Builds TwiML. Spoken text is in Australian English (voice "Polly.Olivia-Neural", language en-AU).</summary>
public sealed class Twiml
{
    public const string Voice = "Polly.Olivia-Neural";
    public const string Language = "en-AU";

    private readonly XElement _root = new("Response");

    public Twiml Say(string text)
    {
        _root.Add(SayElement(text));
        return this;
    }

    public static XElement SayElement(string text) =>
        new("Say", new XAttribute("voice", Voice), new XAttribute("language", Language), text);

    public Twiml Add(XElement element)
    {
        _root.Add(element);
        return this;
    }

    public Twiml Pause(int seconds)
    {
        _root.Add(new XElement("Pause", new XAttribute("length", seconds)));
        return this;
    }

    public Twiml Hangup()
    {
        _root.Add(new XElement("Hangup"));
        return this;
    }

    public Twiml Redirect(string url)
    {
        _root.Add(new XElement("Redirect", new XAttribute("method", "POST"), url));
        return this;
    }

    public Twiml Leave()
    {
        _root.Add(new XElement("Leave"));
        return this;
    }

    public Twiml Enqueue(string queue, string action, string waitUrl)
    {
        _root.Add(new XElement("Enqueue", new XAttribute("action", action), new XAttribute("method", "POST"),
            new XAttribute("waitUrl", waitUrl), new XAttribute("waitUrlMethod", "POST"), queue));
        return this;
    }

    public override string ToString() => "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + _root.ToString(SaveOptions.DisableFormatting);

    public IResult ToResult() => Results.Content(ToString(), "application/xml");
}

/// <summary>Phone numbers in E.164 (+61...). Australian national numbers (0412 345 678) become +61412345678.</summary>
public static class E164
{
    public static string? From(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var trimmed = phone.Trim();
        var digits = new string(trimmed.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 0) return null;
        if (trimmed.StartsWith('+')) return digits.Length is >= 8 and <= 15 ? "+" + digits : null;
        if (digits.StartsWith("0011")) digits = digits[4..];
        else if (digits.StartsWith("00")) digits = digits[2..];
        else if (digits.Length == 10 && digits.StartsWith('0')) return "+61" + digits[1..];
        else if (digits.Length == 11 && digits.StartsWith("61")) return "+" + digits;
        else return null;
        return digits.Length is >= 8 and <= 15 ? "+" + digits : null;
    }

    /// <summary>"+61412345678" to "0412 345 678" style text for staff screens.</summary>
    public static string Display(string? e164)
    {
        if (string.IsNullOrEmpty(e164)) return "Unknown";
        if (e164.StartsWith("client:", StringComparison.Ordinal)) return "Browser";
        if (e164.StartsWith("+61") && e164.Length == 12)
        {
            var n = "0" + e164[3..];
            return n[1] == '4' ? $"{n[..4]} {n[4..7]} {n[7..]}" : $"({n[..2]}) {n[2..6]} {n[6..]}";
        }
        return e164;
    }
}

/// <summary>The few Twilio REST calls the contact centre makes. Tests swap in a fake.</summary>
public interface ITwilioGateway
{
    /// <summary>Sends an SMS from the support number. Returns the message SID.</summary>
    Task<string> SendSmsAsync(string to, string body, CancellationToken ct);

    /// <summary>Replaces what a live call is doing with new TwiML (hold, transfer, hand to the AI agent).</summary>
    Task UpdateCallAsync(string callSid, string twiml, CancellationToken ct);

    /// <summary>Starts an outbound call whose TwiML comes from <paramref name="url"/>. Returns the call SID.</summary>
    Task<string> CreateCallAsync(string to, string from, string url, string statusCallback, CancellationToken ct);
}

public sealed class TwilioException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Twilio's REST API over HttpClient (no Twilio SDK). Authenticates with the API key; never logs it.</summary>
public sealed class TwilioGateway(HttpClient http, IOptionsMonitor<TwilioOptions> options, ILogger<TwilioGateway> logger)
    : ITwilioGateway
{
    private TwilioOptions O => options.CurrentValue;

    private string Base => (string.IsNullOrWhiteSpace(O.ApiBaseUrl) ? "https://api.twilio.com" : O.ApiBaseUrl!.TrimEnd('/')) +
                           $"/2010-04-01/Accounts/{Uri.EscapeDataString(O.AccountSid ?? "")}";

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, Dictionary<string, string>? form,
        CancellationToken ct)
    {
        if (!O.IsConfigured) throw new TwilioException("Twilio isn't connected on this server.");
        using var request = new HttpRequestMessage(method, Base + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{O.ApiKeySid}:{O.ApiKeySecret}")));
        if (form is not null) request.Content = new FormUrlEncodedContent(form);
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new TwilioException("Twilio couldn't be reached. Try again in a minute.", e);
        }
        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                // Twilio's error body has a code and message; never the request (it may hold phone numbers).
                logger.LogWarning("Twilio {Method} {Path} answered {Status}", method, path.Split('?')[0], (int)response.StatusCode);
                var message = "Twilio refused the request.";
                try
                {
                    using var doc = JsonDocument.Parse(text);
                    if (doc.RootElement.TryGetProperty("message", out var m) && m.GetString() is { } s) message = "Twilio: " + s;
                }
                catch (JsonException) { }
                throw new TwilioException(message);
            }
            return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
    }

    public async Task<string> SendSmsAsync(string to, string body, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "/Messages.json",
            new() { ["To"] = to, ["From"] = O.SupportNumber!, ["Body"] = body }, ct);
        return r.TryGetProperty("sid", out var sid) ? sid.GetString() ?? "" : "";
    }

    public Task UpdateCallAsync(string callSid, string twiml, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"/Calls/{Uri.EscapeDataString(callSid)}.json", new() { ["Twiml"] = twiml }, ct);

    public async Task<string> CreateCallAsync(string to, string from, string url, string statusCallback, CancellationToken ct)
    {
        var r = await SendAsync(HttpMethod.Post, "/Calls.json", new()
        {
            ["To"] = to, ["From"] = from, ["Url"] = url, ["Method"] = "POST", ["StatusCallback"] = statusCallback,
            ["StatusCallbackMethod"] = "POST",
        }, ct);
        return r.TryGetProperty("sid", out var sid) ? sid.GetString() ?? "" : "";
    }
}
