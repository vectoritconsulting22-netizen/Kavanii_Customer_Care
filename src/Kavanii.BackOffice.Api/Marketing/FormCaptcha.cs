using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Captcha for website forms: Cloudflare Turnstile. Captcha:TurnstileSiteKey is public (it goes into the page);
/// Captcha:TurnstileSecretKey never leaves the server. Both are read on every use, so keys saved in Settings apply at once.
/// </summary>
public sealed class CaptchaSettings
{
    public const string SiteKeyKey = "Captcha:TurnstileSiteKey";
    public const string SecretKeyKey = "Captcha:TurnstileSecretKey";
    public const string Provider = "turnstile";

    public string? SiteKey { get; init; }
    public string? SecretKey { get; init; }
    public bool Configured => SiteKey is not null && SecretKey is not null;

    public IReadOnlyList<string> Missing() =>
        [.. new[] { (SiteKeyKey, SiteKey), (SecretKeyKey, SecretKey) }.Where(x => x.Item2 is null).Select(x => x.Item1)];

    public static CaptchaSettings From(IConfiguration c) => new()
    {
        SiteKey = string.IsNullOrWhiteSpace(c[SiteKeyKey]) ? null : c[SiteKeyKey]!.Trim(),
        SecretKey = string.IsNullOrWhiteSpace(c[SecretKeyKey]) ? null : c[SecretKeyKey]!.Trim(),
    };
}

public enum CaptchaResult { Passed, Failed, Unavailable }

/// <summary>Checks a captcha token from a form. Tests swap this for a fake.</summary>
public interface ICaptchaVerifier
{
    Task<CaptchaResult> VerifyAsync(string secret, string? token, CancellationToken ct);
}

/// <summary>Cloudflare Turnstile's siteverify. Each token can be checked once and lasts five minutes.</summary>
public sealed class TurnstileVerifier(IHttpClientFactory http, ILogger<TurnstileVerifier> log) : ICaptchaVerifier
{
    public const string HttpClientName = "captcha-turnstile";
    private const string VerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    private sealed record Reply(bool Success, [property: JsonPropertyName("error-codes")] string[]? ErrorCodes);

    public async Task<CaptchaResult> VerifyAsync(string secret, string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return CaptchaResult.Failed;
        try
        {
            using var client = http.CreateClient(HttpClientName);
            using var body = new FormUrlEncodedContent(new Dictionary<string, string> { ["secret"] = secret, ["response"] = token });
            using var response = await client.PostAsync(VerifyUrl, body, ct);
            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Turnstile answered {Status}.", (int)response.StatusCode);
                return CaptchaResult.Unavailable;
            }
            var reply = await response.Content.ReadFromJsonAsync<Reply>(LeadForms.Json, ct);
            if (reply?.Success == true) return CaptchaResult.Passed;
            // A wrong secret is our problem, not the visitor's.
            if (reply?.ErrorCodes?.Any(c => c is "missing-input-secret" or "invalid-input-secret") == true)
            {
                log.LogWarning("Turnstile refused the secret key. Check {Key}.", CaptchaSettings.SecretKeyKey);
                return CaptchaResult.Unavailable;
            }
            return CaptchaResult.Failed;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            log.LogWarning("Turnstile couldn't be reached: {Error}", e.GetType().Name);
            return CaptchaResult.Unavailable;
        }
    }
}
