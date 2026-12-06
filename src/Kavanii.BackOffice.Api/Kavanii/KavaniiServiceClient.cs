using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Kavanii;

public sealed class KavaniiOptions
{
    public const string Section = "Kavanii";

    /// <summary>Kavanii's address, for example https://api.kavanii.com.au. Calls go to {BaseUrl}/service/...</summary>
    public string? BaseUrl { get; set; }

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret) &&
        Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}

// ---- Response shapes from docs/api-contract.md ----

public sealed record KavaniiPing(string Service, string? ClientId, string[] Scopes, DateTime Time);

public sealed record KavaniiPractice(Guid PracticeId, string Name, string? SubscriptionId, string? SubscriptionStatus,
    DateTime? CreatedUtc);

public sealed record KavaniiPracticePage(int Page, int PageSize, int Total, IReadOnlyList<KavaniiPractice> Items);

public sealed record KavaniiOwner(string Name, string Email);

public sealed record KavaniiSubscription(string? Id, string? Status, string? PlanCode, int? Places, DateTime? TrialEndsAt);

/// <summary>Body of PUT /service/v1/practices/{id}/subscription (contract 5.1, extended by 7.2).</summary>
public sealed record KavaniiSubscriptionUpdate(string Status, string? PlanCode, string Interval, int Places,
    DateTime? TrialEndsAt, DateTime? CurrentPeriodEnd, bool CancelAtPeriodEnd, DateTime? GraceEndsAt = null,
    string? StripeCustomerId = null);

/// <summary>Body and answer of PUT /service/v1/settings/subscription (contract 7.3).</summary>
public sealed record KavaniiSubscriptionSettings(int TrialDays, int GraceDays, int TrialAiCredits, int UnusedTrialRetentionDays);

/// <summary>Body of POST /service/v1/practices/{id}/credits/grant (contract 7.4).</summary>
public sealed record KavaniiCreditGrantRequest(int Credits, string Reason, string Reference);

public sealed record KavaniiCreditGrantResult(Guid PracticeId, int Credits, int Balance, bool Duplicate);

public sealed record KavaniiSubscriptionResult(Guid PracticeId, string? Status, int? Places, string? Provider);

/// <summary>Kavanii's answer to a ticket event (contract 6.4).</summary>
public sealed record TicketEventResult(bool Received, bool Duplicate);

public sealed record KavaniiPracticeSummary(Guid PracticeId, string Name, string? Abn, IReadOnlyList<KavaniiOwner> Owners,
    int ActivePractitioners, int ActiveStaff, int Locations, int SmsSentLast30Days, KavaniiSubscription? Subscription,
    bool? OwnerActivated = null, bool? EverPaid = null);

// ---- Practice access (docs/contract-practice-access.md, scope access.reset) ----

/// <summary>
/// A practice owner as Kavanii holds them, for the practice master password reset. <c>IsMaster</c> marks the practice
/// master (the owner who signed the practice up). Never carries a password, a reset link or an MFA secret.
/// </summary>
public sealed record KavaniiPracticeOwnerAccess(Guid UserId, string Name, string Email, bool IsMaster, bool MfaEnabled,
    DateTime? LastLoginUtc, int FailedLoginsToday, bool Locked);

public sealed record KavaniiPracticeOwners(Guid PracticeId, IReadOnlyList<KavaniiPracticeOwnerAccess> Owners);

/// <summary>Body of POST /service/v1/practices/{p}/users/{u}/password-reset. Kavanii handles each request id once.</summary>
public sealed record KavaniiPasswordResetRequest(Guid RequestId, bool SignOutAllSessions, bool ResetMfa,
    string RequestedBy, string? TicketRef, string? NewEmail = null);

/// <summary>Kavanii's answer: only when the emailed link stops working. Never the link itself.</summary>
public sealed record KavaniiPasswordResetResult(DateTime LinkExpiresUtc, bool Duplicate = false);

public sealed record KavaniiPasswordResetRevokeResult(bool Revoked);

/// <summary>A failure talking to Kavanii, with a plain message safe to show staff.</summary>
public sealed class KavaniiServiceException(string message, HttpStatusCode? status = null, Exception? inner = null,
    string? errorCode = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>The "error" from Kavanii's { error, message } answer, for example not_on_trial.</summary>
    public string? ErrorCode { get; } = errorCode;
}

/// <summary>Holds Kavanii's access token between calls (typed clients are short-lived; this is a singleton).</summary>
public sealed class KavaniiTokenCache
{
    internal readonly SemaphoreSlim Lock = new(1, 1);
    internal string? Token;
    internal string? ForClient;
    internal DateTimeOffset RefreshAfter;
}

/// <summary>
/// Typed client for Kavanii's service API (client credentials). Gets a token from {BaseUrl}/service/token, keeps it
/// until 60 seconds before it expires, and retries once with a fresh token if Kavanii answers 401.
/// </summary>
public sealed class KavaniiServiceClient(HttpClient http, IOptionsMonitor<KavaniiOptions> options,
    KavaniiTokenCache cache, TimeProvider clock)
{
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromSeconds(60);

    private KavaniiOptions Options => options.CurrentValue;

    public bool IsConfigured => Options.IsConfigured;

    public string? ClientId => Options.ClientId;

    public Task<KavaniiPing> PingAsync(CancellationToken ct = default) =>
        GetAsync<KavaniiPing>("service/v1/ping", ct)!;

    public Task<KavaniiPracticePage> GetPracticesAsync(int page = 1, int pageSize = 100, string? search = null,
        CancellationToken ct = default)
    {
        var path = $"service/v1/practices?page={page}&pageSize={pageSize}";
        if (!string.IsNullOrWhiteSpace(search)) path += "&search=" + Uri.EscapeDataString(search);
        return GetAsync<KavaniiPracticePage>(path, ct)!;
    }

    /// <summary>Null when Kavanii says the practice doesn't exist (404).</summary>
    public async Task<KavaniiPracticeSummary?> GetPracticeSummaryAsync(Guid practiceId, CancellationToken ct = default)
    {
        try
        {
            return await GetAsync<KavaniiPracticeSummary>($"service/v1/practices/{practiceId}/summary", ct);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Tells Kavanii a practice's subscription (contract 5.1, scope <c>subscriptions.write</c>). Idempotent on
    /// Kavanii's side, so a retry after a lost answer is safe.
    /// </summary>
    public Task<KavaniiSubscriptionResult> PutSubscriptionAsync(Guid practiceId, KavaniiSubscriptionUpdate update,
        CancellationToken ct = default) =>
        SendAsync<KavaniiSubscriptionResult>(HttpMethod.Put, $"service/v1/practices/{practiceId}/subscription",
            update, ct);

    /// <summary>
    /// Sends the subscription policy (contract 7.3, scope <c>subscriptions.write</c>). Kavanii answers with what it stored.
    /// </summary>
    public Task<KavaniiSubscriptionSettings> PutSubscriptionSettingsAsync(KavaniiSubscriptionSettings settings,
        CancellationToken ct = default) =>
        SendAsync<KavaniiSubscriptionSettings>(HttpMethod.Put, "service/v1/settings/subscription", settings, ct);

    /// <summary>
    /// Adds trial AI credits (contract 7.4, scope <c>subscriptions.write</c>). The same reference twice adds them once.
    /// A practice not on a trial gives a <see cref="KavaniiServiceException"/> with status 409 and code not_on_trial.
    /// </summary>
    public Task<KavaniiCreditGrantResult> GrantCreditsAsync(Guid practiceId, KavaniiCreditGrantRequest request,
        CancellationToken ct = default) =>
        SendAsync<KavaniiCreditGrantResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/credits/grant", request, ct);

    /// <summary>
    /// Tells Kavanii a ticket or chat changed (contract 6.4, scope <c>tickets.notify</c>). Kavanii handles each event id
    /// once, so a retry after a lost answer is safe. The body is the queued payload as it was saved.
    /// </summary>
    public Task<TicketEventResult> PostTicketEventAsync(Guid practiceId, System.Text.Json.JsonElement payload,
        CancellationToken ct = default) =>
        SendAsync<TicketEventResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/ticket-events", payload, ct);

    /// <summary>
    /// The practice's owners with their sign-in state (contract-practice-access 1, scope <c>access.reset</c>). Null when
    /// Kavanii says the practice doesn't exist (404).
    /// </summary>
    public async Task<KavaniiPracticeOwners?> GetPracticeOwnersAsync(Guid practiceId, CancellationToken ct = default)
    {
        try
        {
            return await GetAsync<KavaniiPracticeOwners>($"service/v1/practices/{practiceId}/owners", ct);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks Kavanii to email a one-time password reset link to the user's registered address (contract-practice-access 2,
    /// scope <c>access.reset</c>). Idempotent by <see cref="KavaniiPasswordResetRequest.RequestId"/>.
    /// </summary>
    public Task<KavaniiPasswordResetResult> PostPasswordResetAsync(Guid practiceId, Guid userId,
        KavaniiPasswordResetRequest request, CancellationToken ct = default) =>
        SendAsync<KavaniiPasswordResetResult>(HttpMethod.Post,
            $"service/v1/practices/{practiceId}/users/{userId}/password-reset", request, ct);

    /// <summary>Makes an unused reset link stop working (contract-practice-access 3, scope <c>access.reset</c>).</summary>
    public Task<KavaniiPasswordResetRevokeResult> RevokePasswordResetAsync(Guid practiceId, Guid userId, Guid requestId,
        CancellationToken ct = default) =>
        SendAsync<KavaniiPasswordResetRevokeResult>(HttpMethod.Post,
            $"service/v1/practices/{practiceId}/users/{userId}/password-reset/{requestId}/revoke", new { requestId }, ct);

    private Task<T> GetAsync<T>(string relativePath, CancellationToken ct) =>
        SendAsync<T>(HttpMethod.Get, relativePath, null, ct);

    private async Task<T> SendAsync<T>(HttpMethod method, string relativePath, object? body, CancellationToken ct)
    {
        var uri = Url(relativePath);
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(forceRefresh: attempt > 0, ct);
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType());

            using var response = await Send(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue; // token may be stale

            if (!response.IsSuccessStatusCode)
            {
                var (code, detail) = await ErrorMessage(response, ct);
                throw new KavaniiServiceException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Kavanii didn't accept the Back Office's access token.",
                    HttpStatusCode.Forbidden => "Kavanii says the Back Office isn't allowed to do this (missing scope).",
                    HttpStatusCode.NotFound => "Kavanii couldn't find that.",
                    HttpStatusCode.BadRequest or HttpStatusCode.Conflict when detail is not null => $"Kavanii refused it: {detail}",
                    _ => $"Kavanii answered with an error ({(int)response.StatusCode}).",
                }, response.StatusCode, errorCode: code);
            }

            return await response.Content.ReadFromJsonAsync<T>(ct)
                   ?? throw new KavaniiServiceException("Kavanii sent an empty answer.");
        }
    }

    /// <summary>The "error" code and "message" from Kavanii's { error, message } answer, if there is one (cut short).</summary>
    private static async Task<(string? Code, string? Message)> ErrorMessage(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(ct);
            var text = error?.message ?? error?.error;
            var code = string.IsNullOrWhiteSpace(error?.error) ? null : error.error.Length > 64 ? error.error[..64] : error.error;
            return (code, string.IsNullOrWhiteSpace(text) ? null : text.Length > 200 ? text[..200] : text);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    private async Task<string> GetTokenAsync(bool forceRefresh, CancellationToken ct)
    {
        var current = Options;
        if (!current.IsConfigured)
            throw new KavaniiServiceException("The Kavanii connection isn't set up yet.");

        await cache.Lock.WaitAsync(ct);
        try
        {
            if (!forceRefresh && cache.Token is not null && cache.ForClient == current.ClientId &&
                clock.GetUtcNow() < cache.RefreshAfter)
                return cache.Token;

            using var request = new HttpRequestMessage(HttpMethod.Post, Url("service/token"))
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = current.ClientId!,
                    ["client_secret"] = current.ClientSecret!,
                }),
            };
            using var response = await Send(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new KavaniiServiceException("Kavanii didn't accept the Back Office client id or secret.",
                    response.StatusCode);
            if (!response.IsSuccessStatusCode)
                throw new KavaniiServiceException(
                    $"Kavanii refused to give the Back Office a token ({(int)response.StatusCode}).", response.StatusCode);

            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct);
            if (string.IsNullOrEmpty(body?.access_token))
                throw new KavaniiServiceException("Kavanii's token answer was missing the token.");

            var lifetime = TimeSpan.FromSeconds(body.expires_in > 0 ? body.expires_in : 900);
            cache.Token = body.access_token;
            cache.ForClient = current.ClientId;
            cache.RefreshAfter = clock.GetUtcNow().Add(lifetime - RefreshMargin);
            return cache.Token;
        }
        finally
        {
            cache.Lock.Release();
        }
    }

    private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new KavaniiServiceException("Kavanii didn't answer in time.", inner: e);
        }
        catch (HttpRequestException e)
        {
            throw new KavaniiServiceException("Couldn't reach Kavanii at the configured address.", inner: e);
        }
    }

    private Uri Url(string relativePath) => new(new Uri(Options.BaseUrl!.TrimEnd('/') + "/"), relativePath);

    // Matches the OAuth field names on the wire.
    private sealed record ErrorBody(string? error, string? message);

    private sealed record TokenResponse(string? access_token, string? token_type, int expires_in, string? scope);
}
