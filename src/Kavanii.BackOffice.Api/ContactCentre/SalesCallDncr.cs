using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.ContactCentre;

/// <summary>
/// The Do Not Call Register wash service settings (Settings → Do Not Call Register). The account comes from ACMA's
/// DNCR telemarketer and fax marketer access (register at donotcall.gov.au as a telemarketer and buy a wash
/// subscription). Values are saved encrypted with the other Growth settings.
/// </summary>
public sealed record DncrSettings(string? ApiUrl, string? AccountId, string? ApiKey)
{
    public const string ApiUrlKey = "Dncr:ApiUrl";
    public const string AccountIdKey = "Dncr:AccountId";
    public const string ApiKeyKey = "Dncr:ApiKey";

    public static DncrSettings From(IConfiguration config) =>
        new(Blank(config[ApiUrlKey]), Blank(config[AccountIdKey]), Blank(config[ApiKeyKey]));

    public bool Configured => ApiUrl is not null && AccountId is not null && ApiKey is not null;

    public IReadOnlyList<string> Missing() =>
        [.. new[] { (ApiUrl, ApiUrlKey), (AccountId, AccountIdKey), (ApiKey, ApiKeyKey) }.Where(x => x.Item1 is null).Select(x => x.Item2)];

    private static string? Blank(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
}

/// <summary>One number's answer from the wash service.</summary>
public sealed record DncrAnswer(string PhoneDigits, bool Registered);

public sealed class DncrException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Washes numbers against the Do Not Call Register. Faked in tests; nothing real is called there.</summary>
public interface IDncrWashClient
{
    bool IsConfigured { get; }

    /// <summary>Washes up to 500 national numbers (digits only). Throws <see cref="DncrException"/> when the service fails.</summary>
    Task<(IReadOnlyList<DncrAnswer> Answers, string? Reference)> WashAsync(IReadOnlyList<string> phoneDigits, CancellationToken ct);

    /// <summary>Checks the account without washing anything that matters.</summary>
    Task<(bool Ok, string Message)> TestAsync(CancellationToken ct);
}

/// <summary>
/// The wash service over HTTPS. NOT VERIFIED against ACMA's live API: it posts JSON
/// <c>{"numbers":["0412345678",...]}</c> to <c>{Dncr:ApiUrl}/wash</c> with HTTP Basic auth (account ID and API key) and
/// reads <c>{"reference":"...","results":[{"number":"0412345678","registered":true}]}</c>. If the operator's format
/// differs, only this class changes.
/// </summary>
public sealed class DncrWashClient(HttpClient http, IConfiguration config) : IDncrWashClient
{
    public const int MaxBatch = 500;

    private DncrSettings Settings => DncrSettings.From(config);

    public bool IsConfigured => Settings.Configured;

    public async Task<(IReadOnlyList<DncrAnswer> Answers, string? Reference)> WashAsync(IReadOnlyList<string> phoneDigits,
        CancellationToken ct)
    {
        var s = Settings;
        if (!s.Configured) throw new DncrException("The Do Not Call Register wash service isn't set up.");
        if (phoneDigits.Count == 0) return ([], null);
        if (phoneDigits.Count > MaxBatch) throw new DncrException($"Wash at most {MaxBatch} numbers at a time.");
        using var request = Request(s, HttpMethod.Post, "/wash");
        request.Content = JsonContent.Create(new { numbers = phoneDigits });
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new DncrException((int)response.StatusCode is 401 or 403
                    ? "The wash service refused the account ID or API key."
                    : $"The wash service answered {(int)response.StatusCode}.");
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var answers = new List<DncrAnswer>();
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                foreach (var r in results.EnumerateArray())
                {
                    var number = Customers.PhoneNumbers.Normalise(r.TryGetProperty("number", out var n) ? n.GetString() : null);
                    if (number is null || !r.TryGetProperty("registered", out var reg) ||
                        reg.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
                    answers.Add(new DncrAnswer(number, reg.GetBoolean()));
                }
            var reference = doc.RootElement.TryGetProperty("reference", out var refEl) ? refEl.GetString() : null;
            return (answers, reference);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new DncrException("Couldn't reach the Do Not Call Register wash service.", e);
        }
    }

    public async Task<(bool Ok, string Message)> TestAsync(CancellationToken ct)
    {
        var s = Settings;
        if (!s.Configured) return (false, "Add " + string.Join(", ", s.Missing()) + " first.");
        using var request = Request(s, HttpMethod.Get, "/account");
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return (true, "The wash service accepted the account.");
            return (false, (int)response.StatusCode is 401 or 403
                ? "The wash service refused the account ID or API key."
                : $"The wash service answered {(int)response.StatusCode}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return (false, "Couldn't reach the wash service.");
        }
    }

    private static HttpRequestMessage Request(DncrSettings s, HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, s.ApiUrl!.TrimEnd('/') + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{s.AccountId}:{s.ApiKey}")));
        return request;
    }
}

/// <summary>Washes numbers and keeps each result for 30 days.</summary>
public static class DncrWash
{
    /// <summary>Washes the numbers that have no result under 30 days old. Returns how many were washed and how many are listed.</summary>
    public static async Task<(int Washed, int Registered)> WashStaleAsync(BackOfficeDbContext db, IDncrWashClient client,
        IEnumerable<string> phoneDigits, string by, DateTime now, CancellationToken ct)
    {
        var wanted = phoneDigits.Where(d => !string.IsNullOrEmpty(d)).Distinct().ToList();
        if (wanted.Count == 0) return (0, 0);
        var existing = await db.Set<DncrWashResult>().Where(w => wanted.Contains(w.PhoneDigits)).ToListAsync(ct);
        var stale = wanted.Where(d => existing.FirstOrDefault(w => w.PhoneDigits == d) is not { } w || w.ExpiresUtc <= now).ToList();
        int washed = 0, registered = 0;
        foreach (var batch in stale.Chunk(DncrWashClient.MaxBatch))
        {
            var (answers, reference) = await client.WashAsync(batch, ct);
            foreach (var a in answers.Where(a => batch.Contains(a.PhoneDigits)))
            {
                var row = existing.FirstOrDefault(w => w.PhoneDigits == a.PhoneDigits);
                if (row is null)
                {
                    row = new DncrWashResult { PhoneDigits = a.PhoneDigits };
                    db.Set<DncrWashResult>().Add(row);
                    existing.Add(row);
                }
                row.Registered = a.Registered;
                row.WashedUtc = now;
                row.ExpiresUtc = now.AddDays(SalesCallRules.WashValidDays);
                row.Reference = reference is null ? null : ContactCentreService.Cut(reference, 100);
                row.WashedBy = ContactCentreService.Cut(by, 200);
                washed++;
                if (a.Registered) registered++;
            }
        }
        await db.SaveChangesAsync(ct);
        return (washed, registered);
    }
}
