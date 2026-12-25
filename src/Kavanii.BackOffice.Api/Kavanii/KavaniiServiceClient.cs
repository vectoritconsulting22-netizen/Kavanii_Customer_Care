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

/// <summary>
/// A website trial sign-up for Kavanii to create (contract 11.2). The Back Office chooses the practice id. MobileNumber and
/// MobileVerificationId (contract 11.3): the owner's verified mobile, already used for this practice; Kavanii saves it as the
/// practice's mobile.
/// </summary>
public sealed record KavaniiCreatePracticeRequest(Guid PracticeId, string FirstName, string LastName, string PracticeName,
    string Email, DateTime? TrialEndsAt, string? MobileNumber = null, Guid? MobileVerificationId = null);

/// <summary>Kavanii's answer to a contract 11.3 call, passed on as it came: the status and the JSON body.</summary>
public sealed record KavaniiRelayResult(HttpStatusCode Status, System.Text.Json.JsonElement Body);

public sealed record KavaniiCreatePracticeResult(Guid PracticeId, Guid OwnerUserId, bool Created);

public sealed record KavaniiEmailCheckResult(bool Registered);

public sealed record KavaniiOwnerInviteResult(bool Sent, bool AlreadyActive);

public sealed record KavaniiSubscription(string? Id, string? Status, string? PlanCode, int? Places, DateTime? TrialEndsAt);

/// <summary>
/// Body of PUT /service/v1/practices/{id}/subscription (contract 5.1, extended by 7.2). TrialEndsAt is the exact moment
/// the trial ends (Stripe's first charge waits for it). PaymentSetUp: the practice has a Stripe subscription, so Kavanii
/// doesn't pause it when the trial ends; Stripe takes the first payment then (contract 7.2).
/// </summary>
public sealed record KavaniiSubscriptionUpdate(string Status, string? PlanCode, string Interval, int Places,
    DateTime? TrialEndsAt, DateTime? CurrentPeriodEnd, bool CancelAtPeriodEnd, DateTime? GraceEndsAt = null,
    string? StripeCustomerId = null, bool PaymentSetUp = false);

/// <summary>Body and answer of PUT /service/v1/settings/subscription (contract 7.3).</summary>
public sealed record KavaniiSubscriptionSettings(int TrialDays, int GraceDays, int TrialAiCredits, int UnusedTrialRetentionDays);

/// <summary>Body of POST /service/v1/practices/{id}/credits/grant (contract 7.4).</summary>
public sealed record KavaniiCreditGrantRequest(int Credits, string Reason, string Reference);

public sealed record KavaniiCreditGrantResult(Guid PracticeId, int Credits, int Balance, bool Duplicate);

/// <summary>
/// Body of POST /service/v1/practices/{id}/credits/adjust (contract 7.6): add (positive) or take away (negative) AI or
/// SMS credits. Reference is unique per adjustment (bo-adj-&lt;request id&gt;); approvedBy is null when no second person
/// was needed, and never the same as requestedBy.
/// </summary>
public sealed record KavaniiCreditAdjustRequest(string CreditType, long Credits, string Reason, string Reference,
    string RequestedBy, string? ApprovedBy);

public sealed record KavaniiCreditAdjustResult(Guid PracticeId, string CreditType, long Credits, long Balance, bool Duplicate);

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

// ---- Usage and credits (contract 10, scope practices.read) ----

/// <summary>One credit type on one day (contract 10.1). Refunded is the credits taken back by refunds and disputes, net.</summary>
public sealed record KavaniiCreditDay(long Used, long Purchased, long AutoTopUp, long Promotion, long Adjustment, long Refunded,
    long ClosingBalance);

/// <summary>AI credits used by feature (contract 10.1).</summary>
public sealed record KavaniiAiByFeature(long Notes, long Dictation, long Receptionist, long TelehealthVideo, long Copilot, long Other);

/// <summary>Credit purchases paid that day, both credit types (contract 10.1). Cents; refunds include GST.</summary>
public sealed record KavaniiUsageMoney(int Purchases, long SubtotalCents, long GstCents, long TotalCents, long RefundedCents);

/// <summary>A practice's (or the platform's) usage on one Sydney calendar day (contract 10.1). Totals have no date.</summary>
public sealed record KavaniiUsageDay(DateOnly? Date, int SmsSent, decimal PhoneMinutes, decimal VideoMinutes,
    KavaniiCreditDay? Sms, KavaniiCreditDay? Ai, KavaniiAiByFeature? AiByFeature, KavaniiUsageMoney? Money);

public sealed record KavaniiBalances(long Sms, long Ai, DateTime? AsOfUtc);

/// <summary>GET /service/v1/practices/{id}/usage (contract 10.1).</summary>
public sealed record KavaniiPracticeUsage(Guid PracticeId, DateOnly From, DateOnly To, string? TimeZone,
    IReadOnlyList<KavaniiUsageDay> Days, KavaniiUsageDay? Totals, KavaniiBalances? Balances);

public sealed record KavaniiUsagePlatform(IReadOnlyList<KavaniiUsageDay> Days, KavaniiUsageDay? Totals);

public sealed record KavaniiUsagePractice(Guid PracticeId, string? Name, IReadOnlyList<KavaniiUsageDay> Days);

/// <summary>GET /service/v1/usage (contract 10.2): every practice with activity in the range, paged, and the platform total.</summary>
public sealed record KavaniiUsagePage(DateOnly From, DateOnly To, string? TimeZone, int Page, int PageSize, int Total,
    KavaniiUsagePlatform? Platform, IReadOnlyList<KavaniiUsagePractice> Practices);

/// <summary>
/// One wallet's balance and its current cycle (contract 10.3): the cycle starts at the last credit addition, and
/// <c>CycleStartBalance</c> is the balance right after it.
/// </summary>
public sealed record KavaniiCreditBalance(Guid PracticeId, string CreditType, long Balance, DateTime? CycleStartUtc,
    long CycleStartBalance, string? CycleReference);

public sealed record KavaniiCreditBalancePage(int Page, int PageSize, int Total, DateTime? AsOfUtc,
    IReadOnlyList<KavaniiCreditBalance> Items);

// ---- Billing notices (contract 9, scope subscriptions.write) ----

/// <summary>
/// Body of POST /service/v1/practices/{id}/notices. NoticeId (up to 80) is unique per notice: posting it again only retries
/// failed deliveries. Severity info, warning or critical; SMS is refused unless critical. Link is a Kavanii path.
/// </summary>
public sealed record KavaniiNoticeRequest(string NoticeId, string Kind, string Severity, string Title, string Message,
    string Link, IReadOnlyList<string> Channels);

/// <summary>One delivery: channel bell, email or sms to one Kavanii user; status sent, failed or skipped.</summary>
public sealed record KavaniiNoticeDelivery(string Channel, string? UserId, string Status, string? Detail, int Attempts,
    DateTime? UpdatedUtc);

public sealed record KavaniiNoticeResult(string NoticeId, IReadOnlyList<KavaniiNoticeDelivery>? Deliveries);

/// <summary>A failure talking to Kavanii, with a plain message safe to show staff.</summary>
public sealed class KavaniiServiceException(string message, HttpStatusCode? status = null, Exception? inner = null,
    string? errorCode = null, long? balance = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;

    /// <summary>The "error" from Kavanii's { error, message } answer, for example not_on_trial.</summary>
    public string? ErrorCode { get; } = errorCode;

    /// <summary>The "balance" Kavanii sends with insufficient_balance.</summary>
    public long? Balance { get; } = balance;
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
    /// Adds or takes away AI or SMS credits (contract 7.6, scope <c>subscriptions.write</c>). The same reference twice
    /// changes the balance once (duplicate: true). Taking away more than the balance gives a
    /// <see cref="KavaniiServiceException"/> with status 409, code insufficient_balance and the balance.
    /// </summary>
    public Task<KavaniiCreditAdjustResult> AdjustCreditsAsync(Guid practiceId, KavaniiCreditAdjustRequest request,
        CancellationToken ct = default) =>
        SendAsync<KavaniiCreditAdjustResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/credits/adjust", request, ct);

    /// <summary>
    /// Tells Kavanii a ticket or chat changed (contract 6.4, scope <c>tickets.notify</c>). Kavanii handles each event id
    /// once, so a retry after a lost answer is safe. The body is the queued payload as it was saved.
    /// </summary>
    public Task<TicketEventResult> PostTicketEventAsync(Guid practiceId, System.Text.Json.JsonElement payload,
        CancellationToken ct = default) =>
        SendAsync<TicketEventResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/ticket-events", payload, ct);

    /// <summary>
    /// Sends a billing notice for Kavanii to deliver by bell, email and (critical only) SMS (contract 9, scope
    /// <c>subscriptions.write</c>). The same notice id again only retries failed deliveries, so a retry is safe.
    /// </summary>
    public Task<KavaniiNoticeResult> PostNoticeAsync(Guid practiceId, KavaniiNoticeRequest notice, CancellationToken ct = default) =>
        SendAsync<KavaniiNoticeResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/notices", notice, ct);

    /// <summary>A notice's deliveries as they are now. Null when Kavanii doesn't know it (404).</summary>
    public async Task<KavaniiNoticeResult?> GetNoticeAsync(Guid practiceId, string noticeId, CancellationToken ct = default)
    {
        try
        {
            return await GetAsync<KavaniiNoticeResult>(
                $"service/v1/practices/{practiceId}/notices/{Uri.EscapeDataString(noticeId)}", ct);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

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

    /// <summary>
    /// One practice's daily usage (contract 10.1, scope <c>practices.read</c>). Null when Kavanii says the practice doesn't
    /// exist (404).
    /// </summary>
    public async Task<KavaniiPracticeUsage?> GetPracticeUsageAsync(Guid practiceId, DateOnly from, DateOnly to,
        CancellationToken ct = default)
    {
        try
        {
            return await GetAsync<KavaniiPracticeUsage>(
                $"service/v1/practices/{practiceId}/usage?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", ct);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Every practice's daily usage with any activity, paged, plus the platform total (contract 10.2). At most 31 days.</summary>
    public Task<KavaniiUsagePage> GetUsageAsync(DateOnly from, DateOnly to, int page = 1, int pageSize = 100,
        CancellationToken ct = default) =>
        GetAsync<KavaniiUsagePage>(
            $"service/v1/usage?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&page={page}&pageSize={pageSize}", ct);

    /// <summary>Every wallet's balance and current cycle (contract 10.3), paged.</summary>
    public Task<KavaniiCreditBalancePage> GetCreditBalancesAsync(int page = 1, int pageSize = 500, CancellationToken ct = default) =>
        GetAsync<KavaniiCreditBalancePage>($"service/v1/credits/balances?page={page}&pageSize={pageSize}", ct);

    private Task<T> GetAsync<T>(string relativePath, CancellationToken ct) =>
        SendAsync<T>(HttpMethod.Get, relativePath, null, ct);

    /// <summary>
    /// Creates a website trial practice and its owner with the id the Back Office chose (contract 11.2, scope
    /// <c>practices.write</c>). The same id again answers created: false, so a retry after a lost answer is safe. An email
    /// another account already uses gives a <see cref="KavaniiServiceException"/> with status 409 and code email_registered.
    /// </summary>
    public Task<KavaniiCreatePracticeResult> CreatePracticeAsync(KavaniiCreatePracticeRequest request, CancellationToken ct = default) =>
        SendAsync<KavaniiCreatePracticeResult>(HttpMethod.Post, "service/v1/practices", request, ct);

    /// <summary>Whether a Kavanii account already uses this email (contract 11.2, scope <c>practices.read</c>).</summary>
    public Task<KavaniiEmailCheckResult> CheckOwnerEmailAsync(string email, CancellationToken ct = default) =>
        SendAsync<KavaniiEmailCheckResult>(HttpMethod.Post, "service/v1/owners/email-check", new { email }, ct);

    /// <summary>
    /// Sends the owner's "confirm your email" message again (contract 11.2, scope <c>practices.write</c>). Null when Kavanii
    /// can't find the practice; alreadyActive when the owner has confirmed (nothing is sent).
    /// </summary>
    public async Task<KavaniiOwnerInviteResult?> ResendOwnerInviteAsync(Guid practiceId, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<KavaniiOwnerInviteResult>(HttpMethod.Post, $"service/v1/practices/{practiceId}/owner-invite", new { }, ct);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <summary>Texts a sign-up code to a mobile (contract 11.3, scope <c>practices.write</c>). Kavanii's answer as it came.</summary>
    public Task<KavaniiRelayResult> SendRegistrationOtpAsync(string? mobileNumber, string? clientIp, CancellationToken ct = default) =>
        RelayAsync("service/v1/registration/send-otp", new { mobileNumber, clientIp }, ct);

    /// <summary>Checks a sign-up code (contract 11.3, scope <c>practices.write</c>). Kavanii's answer as it came.</summary>
    public Task<KavaniiRelayResult> VerifyRegistrationOtpAsync(Guid verificationId, string? mobileNumber, string? otp, CancellationToken ct = default) =>
        RelayAsync("service/v1/registration/verify-otp", new { verificationId, mobileNumber, otp }, ct);

    /// <summary>
    /// Uses a verified sign-up mobile for the practice, once (contract 11.3, scope <c>practices.write</c>). Answers the number in
    /// +61 form; a refusal is a <see cref="KavaniiServiceException"/> with Kavanii's code (mobile_not_verified,
    /// verification_used, verification_expired, invalid_mobile, mobile_already_used).
    /// </summary>
    public async Task<string> ConsumeRegistrationOtpAsync(Guid verificationId, string mobileNumber, Guid practiceId, CancellationToken ct = default) =>
        (await SendAsync<ConsumeAnswer>(HttpMethod.Post, "service/v1/registration/consume", new { verificationId, mobileNumber, practiceId }, ct))
        .MobileNumber ?? throw new KavaniiServiceException("Kavanii's answer was missing the mobile number.");

    private sealed record ConsumeAnswer(bool Consumed, string? MobileNumber);

    /// <summary>A POST whose answer, error or not, is handed back whole (with the same token handling as every call).</summary>
    private async Task<KavaniiRelayResult> RelayAsync(string relativePath, object body, CancellationToken ct)
    {
        var uri = Url(relativePath);
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(forceRefresh: attempt > 0, ct);
            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Content = JsonContent.Create(body, body.GetType());
            using var response = await Send(request, ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) continue; // token may be stale
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new KavaniiServiceException("Kavanii didn't let the Back Office send sign-up codes (token or scope).", response.StatusCode);
            System.Text.Json.JsonElement json;
            try
            {
                using var doc = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                json = doc.RootElement.Clone();
            }
            catch (System.Text.Json.JsonException e)
            {
                throw new KavaniiServiceException($"Kavanii answered with an error ({(int)response.StatusCode}).", response.StatusCode, e);
            }
            return new KavaniiRelayResult(response.StatusCode, json);
        }
    }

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
                var (code, detail, balance) = await ErrorMessage(response, ct);
                throw new KavaniiServiceException(response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => "Kavanii didn't accept the Back Office's access token.",
                    HttpStatusCode.Forbidden => "Kavanii says the Back Office isn't allowed to do this (missing scope).",
                    HttpStatusCode.NotFound => "Kavanii couldn't find that.",
                    HttpStatusCode.BadRequest or HttpStatusCode.Conflict when detail is not null => $"Kavanii refused it: {detail}",
                    _ => $"Kavanii answered with an error ({(int)response.StatusCode}).",
                }, response.StatusCode, errorCode: code, balance: balance);
            }

            return await response.Content.ReadFromJsonAsync<T>(ct)
                   ?? throw new KavaniiServiceException("Kavanii sent an empty answer.");
        }
    }

    /// <summary>The "error" code and "message" from Kavanii's { error, message } answer, if there is one (cut short).</summary>
    private static async Task<(string? Code, string? Message, long? Balance)> ErrorMessage(HttpResponseMessage response,
        CancellationToken ct)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorBody>(ct);
            var text = error?.message ?? error?.error;
            var code = string.IsNullOrWhiteSpace(error?.error) ? null : error.error.Length > 64 ? error.error[..64] : error.error;
            return (code, string.IsNullOrWhiteSpace(text) ? null : text.Length > 200 ? text[..200] : text, error?.balance);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return (null, null, null);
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
    private sealed record ErrorBody(string? error, string? message, long? balance = null);

    private sealed record TokenResponse(string? access_token, string? token_type, int expires_in, string? scope);
}
