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

    /// <summary>True: GET .../owners answers 403, as Kavanii does when the client lacks the access.reset scope.</summary>
    public bool OwnersForbidden { get; set; }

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

    /// <summary>Whether Kavanii has POST .../credits/adjust (false = 404).</summary>
    public bool SupportsAdjust { get; set; } = true;

    /// <summary>POST .../credits/grant calls received (path, body).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> Grants { get; } = new();

    /// <summary>Practices Kavanii says aren't on a trial (credits/grant answers 409 not_on_trial).</summary>
    public ConcurrentDictionary<Guid, bool> NotOnTrial { get; } = new();

    /// <summary>Statuses for the next grant calls in order (empty = normal handling).</summary>
    public ConcurrentQueue<HttpStatusCode> GrantResults { get; } = new();

    /// <summary>POST .../credits/adjust calls received (path, body), and statuses for the next ones (empty = normal).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> Adjusts { get; } = new();

    public ConcurrentQueue<HttpStatusCode> AdjustResults { get; } = new();

    /// <summary>Credit balances by (practice, ai|sms). Missing = 1000.</summary>
    public ConcurrentDictionary<(Guid, string), long> CreditBalances { get; } = new();

    // ---- Contract 9 (v7): billing notices ----

    /// <summary>Owners in the practice summary by practice id (name, email). Missing = no owners (direct email fallback).</summary>
    public ConcurrentDictionary<Guid, List<(string Name, string Email)>> SummaryOwners { get; } = new();

    /// <summary>Every POST .../notices received (practice id, body).</summary>
    public ConcurrentQueue<(Guid PracticeId, JsonElement Body)> NoticePosts { get; } = new();

    /// <summary>Statuses for the next notice POSTs in order (empty = normal handling).</summary>
    public ConcurrentQueue<HttpStatusCode> NoticeResults { get; } = new();

    /// <summary>Channels that fail on the next delivery attempt, once each (for example "email").</summary>
    public ConcurrentQueue<string> FailChannelOnce { get; } = new();

    /// <summary>Practices Kavanii treats as test practices: every delivery is skipped.</summary>
    public ConcurrentDictionary<Guid, bool> TestPractices { get; } = new();

    public sealed class StoredNotice
    {
        public required Guid PracticeId { get; init; }
        public required string NoticeId { get; init; }
        public List<(string Channel, string UserId, string Status, string? Detail, int Attempts)> Deliveries { get; } = [];
    }

    /// <summary>Notices Kavanii holds, by notice id. Re-posting the same id retries only the failed deliveries.</summary>
    public ConcurrentDictionary<string, StoredNotice> Notices { get; } = new();

    private object NoticeBody(StoredNotice n) => new
    {
        noticeId = n.NoticeId,
        deliveries = n.Deliveries.Select(d => new { channel = d.Channel, userId = d.UserId, status = d.Status, detail = d.Detail,
            attempts = d.Attempts, updatedUtc = DateTime.UtcNow }),
    };

    private readonly ConcurrentDictionary<string, long> _adjustReferences = new();

    private readonly ConcurrentDictionary<string, int> _grantedReferences = new();
    private readonly ConcurrentDictionary<Guid, int> _balances = new();

    // ---- Usage and credits (contract 8) ----

    /// <summary>One practice's figures for one day. Anything not given is 0.</summary>
    public sealed record UsageEntry(Guid PracticeId, DateOnly Date, int SmsSent = 0, decimal PhoneMinutes = 0, decimal VideoMinutes = 0,
        long SmsUsed = 0, long AiUsed = 0, long AiNotes = 0, long AiReceptionist = 0, long AiTelehealthVideo = 0, long SmsPurchased = 0,
        long AiPromotion = 0, long AiAdjustment = 0, int Purchases = 0, long SubtotalCents = 0, long TotalCents = 0,
        long RefundedCents = 0, long SmsClosing = 0, long AiClosing = 0, string Name = "Usage Physio");

    public List<UsageEntry> UsageEntries { get; } = [];

    /// <summary>Page size for GET /service/v1/usage (the caller's own is used when 0).</summary>
    public int UsagePageSize { get; set; }

    public sealed record Balance(Guid PracticeId, string CreditType, long Amount, long CycleStartBalance, string CycleReference);

    public List<Balance> Balances { get; } = [];

    /// <summary>Every POST .../notices received with its path (the credit notice tests check the path).</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> NoticeCalls { get; } = new();

    /// <summary>The status each new or retried delivery reports (default sent; "failed" fails them all).</summary>
    public string NoticeDeliveryStatus { get; set; } = "sent";

    private static object Day(DateOnly date, IReadOnlyCollection<UsageEntry> e) => new
    {
        date = date.ToString("yyyy-MM-dd"), smsSent = e.Sum(x => x.SmsSent), phoneMinutes = e.Sum(x => x.PhoneMinutes),
        videoMinutes = e.Sum(x => x.VideoMinutes),
        sms = new { used = e.Sum(x => x.SmsUsed), purchased = e.Sum(x => x.SmsPurchased), autoTopUp = 0, promotion = 0, adjustment = 0,
            refunded = 0, closingBalance = e.Sum(x => x.SmsClosing) },
        ai = new { used = e.Sum(x => x.AiUsed), purchased = 0, autoTopUp = 0, promotion = e.Sum(x => x.AiPromotion),
            adjustment = e.Sum(x => x.AiAdjustment), refunded = 0, closingBalance = e.Sum(x => x.AiClosing) },
        aiByFeature = new { notes = e.Sum(x => x.AiNotes), dictation = 0, receptionist = e.Sum(x => x.AiReceptionist),
            telehealthVideo = e.Sum(x => x.AiTelehealthVideo), copilot = 0, other = 0 },
        money = new { purchases = e.Sum(x => x.Purchases), subtotalCents = e.Sum(x => x.SubtotalCents),
            gstCents = e.Sum(x => x.TotalCents - x.SubtotalCents), totalCents = e.Sum(x => x.TotalCents), refundedCents = e.Sum(x => x.RefundedCents) },
    };

    private static IEnumerable<DateOnly> Range(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1)) yield return d;
    }

    private object UsageDays(Guid practiceId, DateOnly from, DateOnly to) =>
        Range(from, to).Select(d => Day(d, UsageEntries.Where(e => e.PracticeId == practiceId && e.Date == d).ToList())).ToList();

    // ---- Contract 11: website trial sign-ups ----

    /// <summary>Emails Kavanii accounts already use (lower case). Practices made by POST /service/v1/practices are added.</summary>
    public ConcurrentDictionary<string, bool> RegisteredEmails { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Every POST /service/v1/practices body received.</summary>
    public ConcurrentQueue<JsonElement> CreatePracticeCalls { get; } = new();

    /// <summary>Statuses for the next POST /service/v1/practices calls in order (empty = normal handling).</summary>
    public ConcurrentQueue<HttpStatusCode> CreatePracticeResults { get; } = new();

    /// <summary>Practice ids an owner invite was sent again for.</summary>
    public ConcurrentQueue<Guid> OwnerInvites { get; } = new();

    // ---- Contract 11.3: sign-up mobile codes ----

    /// <summary>The code every stub text carries.</summary>
    public const string StubOtp = "123456";

    public sealed class MobileVerification
    {
        public required string Mobile { get; init; }
        public bool Verified { get; set; }
        public Guid? ConsumedBy { get; set; }
    }

    public ConcurrentDictionary<Guid, MobileVerification> MobileVerifications { get; } = new();

    /// <summary>Every send-otp, verify-otp and consume body received, with its path.</summary>
    public ConcurrentQueue<(string Path, JsonElement Body)> OtpCalls { get; } = new();

    /// <summary>A number already verified (as if the visitor had entered the code), ready for a sign-up.</summary>
    public Guid VerifiedMobile(string mobile = "+61412345678")
    {
        var id = Guid.NewGuid();
        MobileVerifications[id] = new MobileVerification { Mobile = mobile, Verified = true };
        return id;
    }

    private static string? Plus61(string? value)
    {
        var d = new string((value ?? "").Where(char.IsDigit).ToArray());
        if (d.StartsWith('4') && d.Length == 9) d = "61" + d;
        if (d.StartsWith("04") && d.Length == 10) d = "61" + d[1..];
        return d.StartsWith("614") && d.Length == 11 ? "+" + d : null;
    }

    private static HttpResponseMessage Refuse(HttpStatusCode status, string error) =>
        new(status) { Content = JsonContent.Create(new { error, message = error }) };

    private async Task<HttpResponseMessage?> Otp(HttpRequestMessage request, string path, CancellationToken ct)
    {
        if (request.Method != HttpMethod.Post || !path.StartsWith("/service/v1/registration/")) return null;
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        OtpCalls.Enqueue((path, body));
        var mobile = Plus61(body.TryGetProperty("mobileNumber", out var m) ? m.GetString() : null);
        if (mobile is null) return Refuse(HttpStatusCode.BadRequest, "invalid_mobile");
        Guid Id() => body.TryGetProperty("verificationId", out var v) && v.TryGetGuid(out var g) ? g : Guid.Empty;
        switch (path)
        {
            case "/service/v1/registration/send-otp":
                var id = Guid.NewGuid();
                MobileVerifications[id] = new MobileVerification { Mobile = mobile };
                return Json(new { verificationId = id, mobileNumber = mobile, maskedMobile = "•••• ••• " + mobile[^3..], expiresInSeconds = 300, resendAfterSeconds = 60 });
            case "/service/v1/registration/verify-otp":
                if (!MobileVerifications.TryGetValue(Id(), out var row) || row.Mobile != mobile) return Refuse(HttpStatusCode.BadRequest, "otp_invalid");
                if (body.GetProperty("otp").GetString() != StubOtp)
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "otp_invalid", message = "That code isn't right.", attemptsLeft = 4 }) };
                row.Verified = true;
                return Json(new { verified = true, verificationId = Id(), mobileNumber = mobile });
            case "/service/v1/registration/consume":
                var practiceId = body.GetProperty("practiceId").GetGuid();
                if (!MobileVerifications.TryGetValue(Id(), out var v) || v.Mobile != mobile || !v.Verified)
                    return Refuse(HttpStatusCode.BadRequest, "mobile_not_verified");
                lock (v)
                {
                    if (v.ConsumedBy is { } used && used != practiceId) return Refuse(HttpStatusCode.Conflict, "verification_used");
                    v.ConsumedBy = practiceId;
                }
                return Json(new { consumed = true, mobileNumber = mobile });
            default:
                return null;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        Requests.Enqueue($"{request.Method} {request.RequestUri.PathAndQuery}");

        if (path == "/service/token")
            return Json(new { access_token = "kavanii-token", token_type = "Bearer", expires_in = 900, scope = "practices.read subscriptions.write" });

        if (await Otp(request, path, ct) is { } otpAnswer)
            return otpAnswer;

        if (request.Method == HttpMethod.Post && path == "/service/v1/practices")
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            CreatePracticeCalls.Enqueue(body);
            if (CreatePracticeResults.TryDequeue(out var forced))
                return new HttpResponseMessage(forced) { Content = JsonContent.Create(new { error = "forced" }) };
            var id = body.GetProperty("practiceId").GetGuid();
            var email = body.GetProperty("email").GetString()!;
            if (Practices.Any(x => x.PracticeId == id))
                return Json(new { practiceId = id, ownerUserId = Guid.NewGuid(), created = false });
            if (RegisteredEmails.ContainsKey(email))
                return new HttpResponseMessage(HttpStatusCode.Conflict)
                {
                    Content = JsonContent.Create(new { error = "email_registered", message = "A Kavanii account already uses this email." }),
                };
            DateTime? ends = body.TryGetProperty("trialEndsAt", out var t) && t.ValueKind == JsonValueKind.String ? t.GetDateTime() : null;
            Practices.Add(new Practice(id, body.GetProperty("practiceName").GetString()!, "trial", ends));
            RegisteredEmails[email] = true;
            OwnerActivated[id] = false;
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = JsonContent.Create(new { practiceId = id, ownerUserId = Guid.NewGuid(), created = true }),
            };
        }

        if (request.Method == HttpMethod.Post && path == "/service/v1/owners/email-check")
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            return Json(new { registered = RegisteredEmails.ContainsKey(body.GetProperty("email").GetString() ?? "") });
        }

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.EndsWith("/owner-invite"))
        {
            var id = Guid.Parse(path.Split('/')[4]);
            if (Practices.All(x => x.PracticeId != id))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) };
            if (OwnerActivated.TryGetValue(id, out var active) && active) return Json(new { sent = false, alreadyActive = true });
            OwnerInvites.Enqueue(id);
            return Json(new { sent = true, alreadyActive = false });
        }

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
                practiceId = p.PracticeId, name = p.Name, abn = Abns.TryGetValue(p.PracticeId, out var abn) ? abn : null,
                owners = SummaryOwners.TryGetValue(p.PracticeId, out var so) ? so.Select(o => (object)new { name = o.Name, email = o.Email }).ToArray() : Array.Empty<object>(),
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
            if (OwnersForbidden)
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { error = "insufficient_scope" }) };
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

        if (request.Method == HttpMethod.Post && path.StartsWith("/service/v1/practices/") && path.EndsWith("/credits/adjust"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Adjusts.Enqueue((path, body));
            if (!SupportsAdjust) return new HttpResponseMessage(HttpStatusCode.NotFound);
            var id = Guid.Parse(path.Split('/')[4]);
            if (AdjustResults.TryDequeue(out var forced)) return new HttpResponseMessage(forced) { Content = JsonContent.Create(new { error = "unavailable" }) };
            var type = body.GetProperty("creditType").GetString()!;
            var credits = body.GetProperty("credits").GetInt64();
            var reference = body.GetProperty("reference").GetString()!;
            var requestedBy = body.GetProperty("requestedBy").GetString();
            var approvedBy = body.TryGetProperty("approvedBy", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            if (type is not ("ai" or "sms") || credits == 0 || Math.Abs(credits) > 1_000_000 || reference.Length > 80 ||
                approvedBy is not null && approvedBy == requestedBy)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_request", message = "The adjustment isn't valid." }) };
            var key = (id, type);
            var current = CreditBalances.GetOrAdd(key, 1000);
            if (_adjustReferences.ContainsKey(reference))
                return Json(new { practiceId = id, creditType = type, credits, balance = current, duplicate = true });
            if (current + credits < 0)
                return new HttpResponseMessage(HttpStatusCode.Conflict) { Content = JsonContent.Create(new { error = "insufficient_balance", balance = current }) };
            _adjustReferences[reference] = credits;
            var balance = CreditBalances.AddOrUpdate(key, 1000 + credits, (_, b) => b + credits);
            return Json(new { practiceId = id, creditType = type, credits, balance, duplicate = false });
        }

        if (path.StartsWith("/service/v1/practices/") && path.Contains("/notices"))
        {
            var practiceId = Guid.Parse(path.Split('/')[4]);
            if (request.Method == HttpMethod.Get)
            {
                var id = Uri.UnescapeDataString(path.Split('/')[6]);
                return Notices.TryGetValue(id, out var found) && found.PracticeId == practiceId
                    ? Json(NoticeBody(found))
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) };
            }
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            NoticePosts.Enqueue((practiceId, body));
            NoticeCalls.Enqueue((path, body));
            if (NoticeResults.TryDequeue(out var forced))
                return new HttpResponseMessage(forced) { Content = JsonContent.Create(new { error = "refused", message = "Kavanii refused the notice." }) };
            var channels = body.GetProperty("channels").EnumerateArray().Select(c => c.GetString()!).ToList();
            var severity = body.GetProperty("severity").GetString();
            if (channels.Contains("sms") && severity != "critical")
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new { error = "invalid_request", message = "SMS is only for critical notices." }) };
            var noticeId = body.GetProperty("noticeId").GetString()!;
            // No owners listed (the credit notice tests): Kavanii still has one owner to tell.
            var users = SummaryOwners.TryGetValue(practiceId, out var owners) && owners.Count > 0 ? owners : [("Owner", "owner@example.test")];
            var notice = Notices.GetOrAdd(noticeId, _ => new StoredNotice { PracticeId = practiceId, NoticeId = noticeId });
            lock (notice)
            {
                var test = TestPractices.ContainsKey(practiceId);
                foreach (var channel in channels)
                    for (var u = 0; u < users.Count; u++)
                    {
                        var userId = $"user-{u + 1}";
                        var at = notice.Deliveries.FindIndex(d => d.Channel == channel && d.UserId == userId);
                        if (at >= 0 && notice.Deliveries[at].Status != "failed") continue; // already done: never twice
                        var attempts = at >= 0 ? notice.Deliveries[at].Attempts + 1 : 1;
                        var failChannel = FailChannelOnce.TryPeek(out var fc) && fc == channel && FailChannelOnce.TryDequeue(out _);
                        var row = test ? (channel, userId, "skipped", (string?)"Test practice: held back", attempts)
                            : failChannel || NoticeDeliveryStatus == "failed" ? (channel, userId, "failed", "Mail server said no", attempts)
                            : (channel, userId, "sent", (string?)null, attempts);
                        if (at >= 0) notice.Deliveries[at] = row; else notice.Deliveries.Add(row);
                    }
            }
            return Json(NoticeBody(notice));
        }

        if (request.Method == HttpMethod.Put && path.EndsWith("/subscription"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            Puts.Enqueue((path, body, request.Headers.Authorization?.Parameter));
            var status = PutResults.TryDequeue(out var s) ? s : HttpStatusCode.OK;
            if (status != HttpStatusCode.OK) return new HttpResponseMessage(status);
            return Json(new { practiceId = Guid.Parse(path.Split('/')[4]), status = body.GetProperty("status").GetString(), places = body.GetProperty("places").GetInt32(), provider = "backoffice" });
        }

        if (request.Method == HttpMethod.Get && path == "/service/v1/usage")
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var from = DateOnly.Parse(query["from"]!);
            var to = DateOnly.Parse(query["to"]!);
            var page = int.Parse(query["page"] ?? "1");
            var size = UsagePageSize > 0 ? UsagePageSize : int.Parse(query["pageSize"] ?? "100");
            var active = UsageEntries.Where(e => e.Date >= from && e.Date <= to).GroupBy(e => e.PracticeId).ToList();
            var inRange = UsageEntries.Where(e => e.Date >= from && e.Date <= to).ToList();
            return Json(new
            {
                from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), timeZone = "Australia/Sydney", page, pageSize = size,
                total = active.Count,
                platform = new { days = Range(from, to).Select(d => Day(d, inRange.Where(e => e.Date == d).ToList())).ToList(), totals = (object?)null },
                practices = active.Skip((page - 1) * size).Take(size)
                    .Select(g => new { practiceId = g.Key, name = g.First().Name, days = UsageDays(g.Key, from, to) }).ToList(),
            });
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/service/v1/practices/") && path.EndsWith("/usage"))
        {
            var id = Guid.Parse(path.Split('/')[4]);
            if (Practices.All(p => p.PracticeId != id) && UsageEntries.All(e => e.PracticeId != id))
                return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { error = "not_found" }) };
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var from = DateOnly.Parse(query["from"]!);
            var to = DateOnly.Parse(query["to"]!);
            return Json(new
            {
                practiceId = id, from = from.ToString("yyyy-MM-dd"), to = to.ToString("yyyy-MM-dd"), timeZone = "Australia/Sydney",
                days = UsageDays(id, from, to), totals = (object?)null, balances = new { sms = 0, ai = 0, asOfUtc = DateTime.UtcNow },
            });
        }

        if (request.Method == HttpMethod.Get && path == "/service/v1/credits/balances")
        {
            var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
            var page = int.Parse(query["page"] ?? "1");
            var size = int.Parse(query["pageSize"] ?? "500");
            return Json(new
            {
                page, pageSize = size, total = Balances.Count, asOfUtc = DateTime.UtcNow,
                items = Balances.Skip((page - 1) * size).Take(size).Select(b => new
                {
                    practiceId = b.PracticeId, creditType = b.CreditType, balance = b.Amount, cycleStartUtc = DateTime.UtcNow.AddDays(-3),
                    cycleStartBalance = b.CycleStartBalance, cycleReference = b.CycleReference,
                }),
            });
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
}
