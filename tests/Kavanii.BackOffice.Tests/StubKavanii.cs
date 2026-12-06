using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Kavanii.BackOffice.Tests;

/// <summary>Plays Kavanii's service API (token, practices list and summary, PUT subscription) with no network.</summary>
public sealed class StubKavanii : HttpMessageHandler
{
    public sealed record Practice(Guid PracticeId, string Name, string? SubscriptionStatus, DateTime? TrialEndsAt = null,
        string? PlanCode = null, int? Places = null, string? SubscriptionId = null);

    public List<Practice> Practices { get; } = [];

    /// <summary>Statuses for the next PUTs, in order; empty = 200.</summary>
    public ConcurrentQueue<HttpStatusCode> PutResults { get; } = new();

    public ConcurrentQueue<(string Path, JsonElement Body, string? Bearer)> Puts { get; } = new();

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>Ticket events received (contract 6.4), and statuses for the next ones in order (empty = 200).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> TicketEvents { get; } = new();

    public ConcurrentQueue<HttpStatusCode> EventResults { get; } = new();

    public int PageSize { get; set; } = 100;

    // ---- Practice access (docs/contract-practice-access.md) ----

    public sealed record Owner(Guid UserId, string Name, string Email, bool IsMaster = true, bool MfaEnabled = true,
        DateTime? LastLoginUtc = null, int FailedLoginsToday = 0, bool Locked = false);

    /// <summary>Owners by practice id, for GET .../owners. A practice in <see cref="Practices"/> with none here has no owners.</summary>
    public ConcurrentDictionary<Guid, List<Owner>> Owners { get; } = new();

    /// <summary>ABNs by practice id, returned in the summary (null when not set, as before).</summary>
    public ConcurrentDictionary<Guid, string> Abns { get; } = new();

    public sealed record Usage(int Practitioners, int Staff, int Locations, int Sms);

    /// <summary>Counts returned in the summary by practice id (default 1 practitioner, 2 staff, 1 location, 0 SMS).</summary>
    public ConcurrentDictionary<Guid, Usage> Activity { get; } = new();

    /// <summary>Password reset and revoke calls received, and statuses for the next reset calls in order (empty = 200).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> PasswordResets { get; } = new();

    public ConcurrentQueue<(string Path, JsonElement Body)> ResetRevokes { get; } = new();

    public ConcurrentQueue<HttpStatusCode> ResetResults { get; } = new();

    // ---- Contract 7 (v4) ----

    /// <summary>Whether the owner has confirmed their email, by practice id (summary ownerActivated; missing = not sent).</summary>
    public ConcurrentDictionary<Guid, bool> OwnerActivated { get; } = new();

    /// <summary>PUT /service/v1/settings/subscription bodies, and statuses for the next ones in order (empty = 200).</summary>
    public ConcurrentQueue<JsonElement> SettingsPuts { get; } = new();

    public ConcurrentQueue<HttpStatusCode> SettingsResults { get; } = new();

    /// <summary>POST .../credits/grant calls received (path, body).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> Grants { get; } = new();

    /// <summary>Practices Kavanii says aren't on a trial (credits/grant answers 409 not_on_trial).</summary>
    public ConcurrentDictionary<Guid, bool> NotOnTrial { get; } = new();

    /// <summary>Statuses for the next grant calls in order (empty = normal handling).</summary>
    public ConcurrentQueue<HttpStatusCode> GrantResults { get; } = new();

    private readonly ConcurrentDictionary<string, int> _grantedReferences = new();
    private readonly ConcurrentDictionary<Guid, int> _balances = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Enqueue($"{request.Method} {request.RequestUri.PathAndQuery}");

        if (path == "/service/token")
            return Json(new { access_token = "kavanii-token", token_type = "Bearer", expires_in = 900, scope = "practices.read subscriptions.write" });

        if (request.Method == HttpMethod.Get && path == "/service/v1/practices")
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var page = int.Parse(query["page"] ?? "1");
            var items = Practices.Skip((page - 1) * PageSize).Take(PageSize).Select((p, i) => (p, i))
                .Select(x => new { practiceId = x.p.PracticeId, name = x.p.Name, subscriptionId = x.p.SubscriptionId,
                    subscriptionStatus = x.p.SubscriptionStatus,
                    // Older practices in Kavanii have no created date.
                    createdUtc = x.i % 2 == 0 ? "2026-01-01T00:00:00Z" : null });
            return Json(new { page, pageSize = PageSize, total = Practices.Count, items });
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/service/v1/practices/") && path.EndsWith("/summary"))
        {
            var id = Guid.Parse(path.Split('/')[4]);
            var p = Practices.FirstOrDefault(x => x.PracticeId == id);
            if (p is null) return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) };
            return Json(new
            {
                practiceId = p.PracticeId, name = p.Name, abn = Abns.TryGetValue(p.PracticeId, out var abn) ? abn : null, owners = Array.Empty<object>(),
                activePractitioners = Activity.TryGetValue(p.PracticeId, out var act) ? act.Practitioners : 1,
                activeStaff = act?.Staff ?? 2, locations = act?.Locations ?? 1, smsSentLast30Days = act?.Sms ?? 0,
                subscription = new { id = p.SubscriptionId, status = p.SubscriptionStatus, planCode = p.PlanCode, places = p.Places, trialEndsAt = p.TrialEndsAt },
                ownerActivated = OwnerActivated.TryGetValue(p.PracticeId, out var activated) ? activated : (bool?)null,
            });
        }

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.EndsWith("/ticket-events"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            TicketEvents.Enqueue((path, body));
            var status = EventResults.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status) { Content = JsonContent.Create(new { error = "not_found" }) };
            return Json(new { received = true, duplicate = false });
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/service/v1/practices/") && path.EndsWith("/owners"))
        {
            var id = Guid.Parse(path.Split('/')[4]);
            if (!Owners.TryGetValue(id, out var owners) && Practices.All(x => x.PracticeId != id))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) };
            return Json(new { practiceId = id, owners = (owners ?? []).Select(o => new { userId = o.UserId, name = o.Name,
                email = o.Email, isMaster = o.IsMaster, mfaEnabled = o.MfaEnabled, lastLoginUtc = o.LastLoginUtc,
                failedLoginsToday = o.FailedLoginsToday, locked = o.Locked }) });
        }

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.EndsWith("/password-reset"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            PasswordResets.Enqueue((path, body));
            var status = ResetResults.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status) { Content = JsonContent.Create(new { error = "unavailable", message = "Kavanii is busy." }) };
            return Json(new { requestId = body.GetProperty("requestId").GetGuid(), linkExpiresUtc = DateTime.UtcNow.AddMinutes(60), duplicate = false });
        }

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.Contains("/password-reset/") && path.EndsWith("/revoke"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            ResetRevokes.Enqueue((path, body));
            return Json(new { revoked = true });
        }

        if (request.Method == HttpMethod.Put && path == "/service/v1/settings/subscription")
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            SettingsPuts.Enqueue(body);
            var status = SettingsResults.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status) { Content = JsonContent.Create(new { error = "unavailable" }) };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body.GetRawText(), System.Text.Encoding.UTF8, "application/json") };
        }

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.EndsWith("/credits/grant"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Grants.Enqueue((path, body));
            var id = Guid.Parse(path.Split('/')[4]);
            if (GrantResults.TryDequeue(out var forced)) return new HttpResponseMessage(forced) { Content = JsonContent.Create(new { error = "unavailable" }) };
            if (NotOnTrial.ContainsKey(id))
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new { error = "not_on_trial", message = "The practice isn't on a trial." }),
                };
            var credits = body.GetProperty("credits").GetInt32();
            var reference = body.GetProperty("reference").GetString()!;
            var duplicate = !_grantedReferences.TryAdd(reference, credits);
            var balance = duplicate ? _balances.GetValueOrDefault(id) : _balances.AddOrUpdate(id, 1000 + credits, (_, b) => b + credits);
            return Json(new { practiceId = id, credits, balance, duplicate });
        }

        if (request.Method == HttpMethod.Put && path.EndsWith("/subscription"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Puts.Enqueue((path, body, request.Headers.Authorization?.Parameter));
            var status = PutResults.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status);
            return Json(new { practiceId = Guid.Parse(path.Split('/')[4]), status = body.GetProperty("status").GetString(), places = body.GetProperty("places").GetInt32(), provider = "backoffice" });
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
