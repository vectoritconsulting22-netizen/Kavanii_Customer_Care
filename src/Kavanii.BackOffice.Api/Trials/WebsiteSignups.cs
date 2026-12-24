using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Trials;

/// <summary>
/// A free trial started on the public website (contract 11). The Back Office keeps it until Kavanii has made the practice
/// (with the id chosen here), then sends the owner's "confirm your email" message again after 2 and 5 days if they
/// haven't confirmed (decision D5).
/// </summary>
public sealed class WebsiteSignup
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The website's Idempotency-Key: the same key again answers with this sign-up.</summary>
    public string IdempotencyKey { get; set; } = "";

    /// <summary>The <see cref="BillingAccount"/> made for it.</summary>
    public Guid AccountId { get; set; }

    /// <summary>The practice id the Back Office chose; Kavanii makes the practice with it.</summary>
    public Guid PracticeId { get; set; }

    public Guid? LeadId { get; set; }

    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string PracticeName { get; set; } = "";

    /// <summary>Lower case.</summary>
    public string Email { get; set; } = "";

    /// <summary>The plan chosen on the website (not binding, decision D2).</summary>
    public string? PlanCode { get; set; }

    /// <summary>
    /// The owner's Australian mobile in +61 form, verified by code on the website (contract 11.3). Kavanii confirmed the
    /// verification and it was used for this sign-up's practice before the sign-up was saved. Null for older sign-ups.
    /// </summary>
    public string? Mobile { get; set; }

    /// <summary>Kavanii's id for that mobile verification, sent again when Kavanii makes the practice.</summary>
    public Guid? MobileVerificationId { get; set; }

    /// <summary>One of <see cref="WebsiteSignupStatuses"/>.</summary>
    public string Status { get; set; } = WebsiteSignupStatuses.Queued;

    public int Attempts { get; set; }
    public DateTime? NextAttemptUtc { get; set; }

    /// <summary>The last problem, in plain words, for staff.</summary>
    public string? LastError { get; set; }

    public DateTime? CreatedInKavaniiUtc { get; set; }
    public DateTime? FirstReminderUtc { get; set; }
    public DateTime? SecondReminderUtc { get; set; }

    /// <summary>When the Back Office saw that the owner had confirmed their email.</summary>
    public DateTime? ActivatedUtc { get; set; }

    public string? LandingPage { get; set; }
    public string? UtmSource { get; set; }
    public string? UtmMedium { get; set; }
    public string? UtmCampaign { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class WebsiteSignupStatuses
{
    /// <summary>Waiting for Kavanii to make the practice (retried with a growing wait).</summary>
    public const string Queued = "queued";

    /// <summary>Kavanii made the practice and emailed the owner.</summary>
    public const string Created = "created";

    /// <summary>The owner confirmed their email.</summary>
    public const string Activated = "activated";

    /// <summary>A Kavanii account already uses the email; nothing was made in Kavanii.</summary>
    public const string EmailRegistered = "email_registered";

    /// <summary>Kavanii kept refusing or couldn't be reached; staff can try again.</summary>
    public const string Failed = "failed";

    public static readonly string[] All = [Queued, Created, Activated, EmailRegistered, Failed];

    public static string Label(string status) => status switch
    {
        Queued => "Setting up in Kavanii",
        Created => "Waiting for email confirmation",
        Activated => "Confirmed",
        EmailRegistered => "Email already has a Kavanii account",
        Failed => "Couldn't set up in Kavanii",
        _ => status,
    };
}

public sealed class WebsiteSignupConfiguration : IEntityTypeConfiguration<WebsiteSignup>
{
    public void Configure(EntityTypeBuilder<WebsiteSignup> e)
    {
        e.ToTable("WebsiteSignup");
        e.HasKey(x => x.Id);
        e.Property(x => x.IdempotencyKey).HasMaxLength(100).IsRequired();
        e.HasIndex(x => x.IdempotencyKey).IsUnique();
        e.HasIndex(x => x.Email);
        e.HasIndex(x => new { x.Status, x.NextAttemptUtc });
        e.HasIndex(x => x.AccountId);
        e.Property(x => x.FirstName).HasMaxLength(100).IsRequired();
        e.Property(x => x.LastName).HasMaxLength(100).IsRequired();
        e.Property(x => x.PracticeName).HasMaxLength(200).IsRequired();
        e.Property(x => x.Email).HasMaxLength(254).IsRequired();
        e.Property(x => x.PlanCode).HasMaxLength(20);
        e.Property(x => x.Mobile).HasMaxLength(20);
        e.HasIndex(x => x.MobileVerificationId).IsUnique().HasFilter("\"MobileVerificationId\" IS NOT NULL");
        e.Property(x => x.Status).HasMaxLength(30).IsRequired();
        e.Property(x => x.LastError).HasMaxLength(500);
        e.Property(x => x.LandingPage).HasMaxLength(500);
        e.Property(x => x.UtmSource).HasMaxLength(100);
        e.Property(x => x.UtmMedium).HasMaxLength(100);
        e.Property(x => x.UtmCampaign).HasMaxLength(200);
    }
}

public sealed record TrialSignupAttribution(string? LandingPage, string? Referrer, string? UtmSource, string? UtmMedium,
    string? UtmCampaign, string? UtmTerm, string? UtmContent);

/// <summary>
/// ReferralCode (optional): the ?ref= code the visitor arrived with. A code that can't be used is ignored. MobileNumber and
/// MobileVerificationId (required, contract 11.3): the owner's mobile and the id Kavanii gave when its code was verified.
/// </summary>
public sealed record TrialSignupRequest(string? FirstName, string? LastName, string? PracticeName, string? Email,
    string? PlanCode, bool? EmailConsent, TrialSignupAttribution? Attribution, string? ReferralCode = null,
    string? MobileNumber = null, Guid? MobileVerificationId = null);

public sealed record TrialEmailCheckRequest(string? Email);

/// <summary>Contract 11.3. ClientIp: the visitor's address as the website saw it, for Kavanii's per-address limits.</summary>
public sealed record TrialMobileSendRequest(string? MobileNumber, string? ClientIp);

public sealed record TrialMobileVerifyRequest(Guid? VerificationId, string? MobileNumber, string? Otp);

public sealed record TrialSignupAnswer(Guid SignupId, string Status, string Email, int TrialDays);

public sealed record WebsiteSignupRow(Guid Id, DateTime CreatedUtc, string PracticeName, string Name, string Email,
    string? PlanCode, string? PlanName, string Status, string StatusLabel, int Attempts, string? LastError,
    DateTime? CreatedInKavaniiUtc, DateTime? FirstReminderUtc, DateTime? SecondReminderUtc, DateTime? ActivatedUtc,
    Guid AccountId, string? AccountStatus, Guid? LeadId, string? UtmSource, string? UtmCampaign, string? Mobile = null);

public sealed record WebsiteSignupResult(int Sent, int Created, int Failed, int Reminded);

/// <summary>
/// Contract 11.1: what the public website calls (with its own client credentials, scope trials.create) and the staff
/// "New sign-ups" list.
/// </summary>
public static partial class WebsiteSignupEndpoints
{
    /// <summary>Kavanii keeps a user's email in 50 characters in some databases, so sign-ups stay within it.</summary>
    public const int MaxEmailLength = 50;

    public const string IdempotencyHeader = "Idempotency-Key";

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{8,100}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdempotencyKeyShape();

    public static void MapWebsiteSignupEndpoints(this IEndpointRouteBuilder app)
    {
        // Prices aren't secret: the website's pricing page reads them without signing in.
        app.MapGet("/api/v1/public/plans", PublicPlans).AllowAnonymous()
            .RequireRateLimiting(EngageSetup.PublicPolicy).WithTags("Service API: website");

        var website = app.MapGroup("/api/v1/trials").WithTags("Service API: website")
            .RequireAuthorization(Policies.TrialsCreate);
        website.MapPost("/email-check", EmailCheck);
        website.MapPost("/mobile/send-otp", SendMobileOtp);
        website.MapPost("/mobile/verify-otp", VerifyMobileOtp);
        website.MapPost("", StartTrial);

        var view = app.MapGroup("/api/trials/signups").WithTags("Trials").RequireAuthorization(Perms.Policy(Perms.TrialsView));
        view.MapGet("", List);
        var act = app.MapGroup("/api/trials/signups").WithTags("Trials").RequireAuthorization(Policies.Trials);
        act.MapPost("/{id:guid}/retry", Retry);
    }

    private static IResult Error(int status, string error, string message) =>
        Results.Json(new Dictionary<string, string> { ["error"] = error, ["message"] = message }, statusCode: status);

    private static string? Clean(string? value, int max)
    {
        var v = (value ?? "").Trim();
        v = Regex.Replace(v, @"[\u0000-\u001F\u007F]", "");
        return v.Length == 0 ? null : v.Length > max ? null : v;
    }

    private static string? Cut(string? value, int max)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length <= max ? v : v[..max];
    }

    private static async Task<IResult> PublicPlans(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(new { plans = await BillingServiceEndpoints.ActivePlans(db, ct), trialDays = await TrialRules.TrialDaysAsync(db, ct) });

    /// <summary>Whether the email can start a trial: false when a Kavanii account or a trial in progress already uses it.</summary>
    private static async Task<IResult> EmailCheck(TrialEmailCheckRequest? r, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, ILoggerFactory logs, CancellationToken ct)
    {
        var email = (r?.Email ?? "").Trim().ToLowerInvariant();
        if (!SupportText.LooksLikeEmail(email) || email.Length > 254)
            return Error(400, "invalid_email", "Enter a valid email address.");
        if (await InProgressAsync(db, email, ct))
            return Results.Ok(new { registered = true, startedHere = true, verified = true });
        if (!kavanii.IsConfigured) return Results.Ok(new { registered = false, startedHere = false, verified = false });
        try
        {
            var answer = await kavanii.CheckOwnerEmailAsync(email, ct);
            return Results.Ok(new { registered = answer.Registered, startedHere = false, verified = true });
        }
        catch (KavaniiServiceException e)
        {
            // The sign-up itself checks again, so the website can carry on.
            logs.CreateLogger("Kavanii.WebsiteSignup").LogInformation("Couldn't check an email with Kavanii: {Error}", e.Message);
            return Results.Ok(new { registered = false, startedHere = false, verified = false });
        }
    }

    /// <summary>Contract 11.3: has Kavanii text a code to the mobile (through its Burst SMS account). Kavanii's answer, passed on.</summary>
    private static Task<IResult> SendMobileOtp(TrialMobileSendRequest? r, KavaniiServiceClient kavanii, ILoggerFactory logs, CancellationToken ct) =>
        Relay(kavanii, logs, () => kavanii.SendRegistrationOtpAsync(Cut(r?.MobileNumber, 40), Cut(r?.ClientIp, 45), ct));

    /// <summary>Contract 11.3: has Kavanii check the code. Kavanii's answer, passed on.</summary>
    private static Task<IResult> VerifyMobileOtp(TrialMobileVerifyRequest? r, KavaniiServiceClient kavanii, ILoggerFactory logs, CancellationToken ct) =>
        Relay(kavanii, logs, () => kavanii.VerifyRegistrationOtpAsync(r?.VerificationId ?? Guid.Empty, Cut(r?.MobileNumber, 40), Cut(r?.Otp, 12), ct));

    private static async Task<IResult> Relay(KavaniiServiceClient kavanii, ILoggerFactory logs, Func<Task<KavaniiRelayResult>> call)
    {
        if (!kavanii.IsConfigured)
            return Error(503, "otp_unavailable", "We can't send a code right now. Please try again later.");
        try
        {
            var answer = await call();
            return Results.Json(answer.Body, statusCode: (int)answer.Status);
        }
        catch (KavaniiServiceException e)
        {
            logs.CreateLogger("Kavanii.WebsiteSignup").LogWarning("Mobile code call to Kavanii failed: {Error}", e.Message);
            return Error(503, "otp_unavailable", "We can't send a code right now. Please try again later.");
        }
    }

    private static Task<bool> InProgressAsync(BackOfficeDbContext db, string email, CancellationToken ct) =>
        db.Set<WebsiteSignup>().AnyAsync(s => s.Email == email &&
            (s.Status == WebsiteSignupStatuses.Queued || s.Status == WebsiteSignupStatuses.Created ||
             s.Status == WebsiteSignupStatuses.Activated), ct);

    /// <summary>
    /// Starts a trial: the account (waiting for email confirmation), the owner as its first contact, a website lead at
    /// the Trial stage, and the request for Kavanii to make the practice. The same Idempotency-Key answers the same.
    /// </summary>
    private static async Task<IResult> StartTrial(HttpRequest http, TrialSignupRequest? r, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, WebsiteSignupSender sender, AuditLog audit, Referrals.ReferralService referrals, TimeProvider clock,
        ILoggerFactory logs, CancellationToken ct)
    {
        var key = http.Headers[IdempotencyHeader].ToString().Trim();
        if (!IdempotencyKeyShape().IsMatch(key))
            return Error(400, "idempotency_key_required", "Send an Idempotency-Key header of 8 to 100 letters, digits, - or _.");
        if (r is null) return Error(400, "invalid_request", "Enter your details.");
        var first = Clean(r.FirstName, 100);
        var last = Clean(r.LastName, 100);
        var practice = Clean(r.PracticeName, 200);
        var email = (r.Email ?? "").Trim().ToLowerInvariant();
        if (first is null) return Error(400, "invalid_request", "Enter your first name (up to 100 characters).");
        if (last is null) return Error(400, "invalid_request", "Enter your last name (up to 100 characters).");
        if (practice is null) return Error(400, "invalid_request", "Enter your practice or company name (up to 200 characters).");
        if (!SupportText.LooksLikeEmail(email)) return Error(400, "invalid_email", "Enter a valid email address.");
        if (email.Length > MaxEmailLength)
            return Error(400, "email_too_long", $"Use an email address of up to {MaxEmailLength} characters.");
        // Contract 11.3: a verified mobile is required. What the website says about it isn't trusted: Kavanii checks the
        // verification record itself when it is used below.
        var mobileSent = Clean(r.MobileNumber, 40);
        if (mobileSent is null || r.MobileVerificationId is not Guid verificationId || verificationId == Guid.Empty)
            return Error(400, "mobile_not_verified", "Please verify your mobile number before starting your trial.");

        var trialDays = await TrialRules.TrialDaysAsync(db, ct);
        var same = await db.Set<WebsiteSignup>().AsNoTracking().FirstOrDefaultAsync(s => s.IdempotencyKey == key, ct);
        if (same is not null)
            return same.Email == email
                ? Results.Json(new TrialSignupAnswer(same.Id, same.Status, same.Email, trialDays), statusCode: 202)
                : Error(409, "idempotency_key_reused", "That Idempotency-Key was used for another sign-up.");
        if (await InProgressAsync(db, email, ct))
            return Error(409, "already_started", "A free trial has already been started with this email. Check your inbox for the link, or sign in.");
        if (kavanii.IsConfigured)
        {
            try
            {
                if ((await kavanii.CheckOwnerEmailAsync(email, ct)).Registered)
                    return Error(409, "email_registered", "A Kavanii account already uses this email. Sign in instead.");
            }
            catch (KavaniiServiceException e)
            {
                logs.CreateLogger("Kavanii.WebsiteSignup").LogInformation("Couldn't check an email with Kavanii: {Error}", e.Message);
            }
        }

        var planCode = Cut(r.PlanCode, 20);
        if (planCode is not null && !await db.Plans.AsNoTracking().AnyAsync(p => p.Code == planCode && p.Active, ct)) planCode = null;

        // Uses the verification for this sign-up's practice, atomically and once, before anything is saved: the same code
        // can't start a second trial, and an unverified, expired or someone else's verification stops here.
        var practiceId = Guid.NewGuid();
        if (!kavanii.IsConfigured)
            return Error(503, "mobile_verification_unavailable", "We couldn't confirm your mobile number right now. Please try again shortly.");
        string mobile;
        try
        {
            mobile = await kavanii.ConsumeRegistrationOtpAsync(verificationId, mobileSent, practiceId, ct);
        }
        catch (KavaniiServiceException e) when (e.ErrorCode is "mobile_not_verified" or "invalid_mobile" or "verification_expired" or "verification_used"
                                                    or "mobile_already_used")
        {
            // The same request twice at once: the other one used the verification and saved the sign-up.
            var other = await db.Set<WebsiteSignup>().AsNoTracking().FirstOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (other is not null && other.Email == email)
                return Results.Json(new TrialSignupAnswer(other.Id, other.Status, other.Email, trialDays), statusCode: 202);
            return e.ErrorCode switch
            {
                "invalid_mobile" => Error(400, "invalid_mobile", "Enter a valid Australian mobile number, for example 0412 345 678."),
                "verification_used" => Error(409, "verification_used", "This mobile verification has already been used. Please verify your mobile again."),
                // One trial per mobile, as one account per email: another practice took the number since the code was sent.
                "mobile_already_used" => Error(409, "mobile_already_used", "This mobile number is already used by a Kavanii practice. Sign in instead, or use a different mobile."),
                "verification_expired" => Error(400, "verification_expired", "Your mobile verification has expired. Please verify your mobile again."),
                _ => Error(400, "mobile_not_verified", "Please verify your mobile number before starting your trial."),
            };
        }
        catch (KavaniiServiceException e)
        {
            logs.CreateLogger("Kavanii.WebsiteSignup").LogWarning("Couldn't confirm a sign-up's mobile with Kavanii: {Error}", e.Message);
            return Error(503, "mobile_verification_unavailable", "We couldn't confirm your mobile number right now. Please try again shortly.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var name = $"{first} {last}";
        var account = new BillingAccount
        {
            PracticeId = practiceId,
            PracticeName = practice,
            Status = BillingStatuses.PendingActivation,
            Places = 1,
            Interval = BillingIntervals.Month,
            TrialStartedUtc = now,
            TrialEndsUtc = now.AddDays(trialDays),
            RegisteredUtc = now,
            StatusChangedUtc = now,
            InterestedPlanCode = planCode,
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        var a = r.Attribution;
        var signup = new WebsiteSignup
        {
            IdempotencyKey = key,
            AccountId = account.Id,
            PracticeId = account.PracticeId,
            FirstName = first,
            LastName = last,
            PracticeName = practice,
            Email = email,
            PlanCode = planCode,
            Mobile = mobile,
            MobileVerificationId = verificationId,
            NextAttemptUtc = now,
            LandingPage = Cut(a?.LandingPage, 500),
            UtmSource = Cut(a?.UtmSource, 100),
            UtmMedium = Cut(a?.UtmMedium, 100),
            UtmCampaign = Cut(a?.UtmCampaign, 200),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.System, "Website sign-up", "Free trial started on the website.");
        db.BillingAccounts.Add(account);
        db.Set<CustomerContact>().Add(new CustomerContact
        {
            AccountId = account.Id, Name = name, Email = email, Role = ContactRoles.Owner, IsPrimary = true,
            Phone = mobile, PhoneDigits = PhoneNumbers.Normalise(mobile),
            Notes = "From the website trial sign-up (mobile verified by SMS code).", CreatedUtc = now, UpdatedUtc = now,
        });
        db.Set<WebsiteSignup>().Add(signup);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same request twice at once: the other one saved it.
            db.ChangeTracker.Clear();
            var other = await db.Set<WebsiteSignup>().AsNoTracking().FirstOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (other is null) throw;
            return Results.Json(new TrialSignupAnswer(other.Id, other.Status, other.Email, trialDays), statusCode: 202);
        }

        try
        {
            var touch = a is null ? null : new LeadTouchRequest(Cut(a.LandingPage, 500), Cut(a.Referrer, 500),
                Cut(a.UtmSource, 100), Cut(a.UtmMedium, 100), Cut(a.UtmCampaign, 200), Cut(a.UtmTerm, 200), Cut(a.UtmContent, 200), null);
            signup.LeadId = await MarketingEndpoints.RecordWebsiteTrialLeadAsync(db, audit, account.Id, practice, name, email,
                r.EmailConsent == true, touch, now, ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The trial matters more than the pipeline card; staff can add the lead by hand.
            logs.CreateLogger("Kavanii.WebsiteSignup").LogWarning(e, "Couldn't record the pipeline lead for website sign-up {SignupId}.", signup.Id);
        }
        await audit.WriteAsync(AuditActorTypes.System, "website", "Website sign-up", WebsiteSignupAuditActions.Start,
            $"account {account.Id}", AuditStatus.Success, planCode is null ? "No plan chosen." : $"Plan chosen: {planCode}.");

        // Joined with a referral code (D8): linked to the referrer, with the welcome discount for the first checkout.
        if (!string.IsNullOrWhiteSpace(r.ReferralCode))
        {
            try
            {
                var outcome = await referrals.LinkAsync(account, r.ReferralCode, Referrals.ReferralSources.Website, null, ct);
                if (outcome.Referral is null)
                    logs.CreateLogger("Kavanii.WebsiteSignup").LogInformation("Referral code on sign-up {SignupId} not used: {Problem}",
                        signup.Id, outcome.Problem);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The trial matters more than the referral; staff can link it by hand.
                logs.CreateLogger("Kavanii.WebsiteSignup").LogWarning(e, "Couldn't link the referral for website sign-up {SignupId}.", signup.Id);
            }
        }

        // Asked straight away so the owner's email arrives in seconds; the job retries anything that doesn't work.
        if (kavanii.IsConfigured) await sender.SendAsync(signup, ct);
        return Results.Json(new TrialSignupAnswer(signup.Id, signup.Status, signup.Email, trialDays), statusCode: 202);
    }

    private static async Task<IResult> List(string? status, BackOfficeDbContext db, CancellationToken ct)
    {
        var q = db.Set<WebsiteSignup>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(status) && WebsiteSignupStatuses.All.Contains(status)) q = q.Where(s => s.Status == status);
        var rows = await q.OrderByDescending(s => s.CreatedUtc).Take(500).ToListAsync(ct);
        var accountIds = rows.Select(s => s.AccountId).Distinct().ToList();
        var accounts = await db.BillingAccounts.AsNoTracking().Where(x => accountIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Status }).ToDictionaryAsync(x => x.Id, x => x.Status, ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, ct);
        return Results.Ok(new
        {
            items = rows.Select(s => new WebsiteSignupRow(s.Id, s.CreatedUtc, s.PracticeName, $"{s.FirstName} {s.LastName}", s.Email,
                s.PlanCode, s.PlanCode is { } c ? plans.GetValueOrDefault(c) : null, s.Status, WebsiteSignupStatuses.Label(s.Status),
                s.Attempts, s.LastError, s.CreatedInKavaniiUtc, s.FirstReminderUtc, s.SecondReminderUtc, s.ActivatedUtc,
                s.AccountId, accounts.GetValueOrDefault(s.AccountId), s.LeadId, s.UtmSource, s.UtmCampaign, s.Mobile)).ToList(),
        });
    }

    /// <summary>Tries a stuck or failed sign-up again now.</summary>
    private static async Task<IResult> Retry(Guid id, ClaimsPrincipal user, BackOfficeDbContext db, KavaniiServiceClient kavanii,
        WebsiteSignupSender sender, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var signup = await db.Set<WebsiteSignup>().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (signup is null) return Error(404, "not_found", "That sign-up wasn't found.");
        if (signup.Status is not (WebsiteSignupStatuses.Queued or WebsiteSignupStatuses.Failed))
            return Error(409, "not_retryable", "Only a sign-up that's still being set up, or that failed, can be tried again.");
        if (!kavanii.IsConfigured)
            return Error(503, "kavanii_not_connected", "The Back Office isn't connected to Kavanii, so it can't be tried now.");
        signup.Status = WebsiteSignupStatuses.Queued;
        signup.Attempts = 0;
        signup.NextAttemptUtc = clock.GetUtcNow().UtcDateTime;
        await sender.SendAsync(signup, ct);
        await audit.WriteStaffAsync(user, WebsiteSignupAuditActions.Retry, $"sign-up {signup.Id}",
            signup.Status == WebsiteSignupStatuses.Created ? AuditStatus.Success : AuditStatus.Failure, signup.LastError);
        return Results.Ok(new { status = signup.Status, statusLabel = WebsiteSignupStatuses.Label(signup.Status), signup.LastError });
    }
}

public static class WebsiteSignupAuditActions
{
    public const string Start = "website-signup.start";
    public const string Retry = "website-signup.retry";
}

/// <summary>
/// Asks Kavanii to make each queued website sign-up (retrying with a growing wait), and sends the owner's confirmation
/// email again after <see cref="FirstReminderDays"/> and <see cref="SecondReminderDays"/> days while unconfirmed.
/// </summary>
public sealed class WebsiteSignupSender(BackOfficeDbContext db, KavaniiServiceClient kavanii, BillingService billing,
    TimeProvider clock, ILogger<WebsiteSignupSender> logger)
{
    public const int FirstReminderDays = 2;
    public const int SecondReminderDays = 5;
    public const int MaxAttempts = 12;

    /// <summary>Minutes to wait after each failed attempt (the last one repeats).</summary>
    public static readonly int[] RetryMinutes = [1, 5, 15, 60, 180, 360];

    public async Task<WebsiteSignupResult> RunAsync(CancellationToken ct)
    {
        if (!kavanii.IsConfigured) return new(0, 0, 0, 0);
        var now = clock.GetUtcNow().UtcDateTime;
        var due = await db.Set<WebsiteSignup>()
            .Where(s => s.Status == WebsiteSignupStatuses.Queued && (s.NextAttemptUtc == null || s.NextAttemptUtc <= now))
            .OrderBy(s => s.CreatedUtc).Take(50).ToListAsync(ct);
        int created = 0, failed = 0;
        foreach (var s in due)
        {
            await SendAsync(s, ct);
            if (s.Status == WebsiteSignupStatuses.Created) created++;
            else if (s.Status is WebsiteSignupStatuses.Failed or WebsiteSignupStatuses.EmailRegistered) failed++;
        }
        var reminded = await RemindAsync(now, ct);
        return new(due.Count, created, failed, reminded);
    }

    /// <summary>One attempt to have Kavanii make the practice. Saves.</summary>
    public async Task SendAsync(WebsiteSignup s, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        s.Attempts++;
        s.UpdatedUtc = now;
        try
        {
            var account = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == s.AccountId, ct);
            var result = await kavanii.CreatePracticeAsync(new KavaniiCreatePracticeRequest(s.PracticeId, s.FirstName,
                s.LastName, s.PracticeName, s.Email, account?.TrialEndsUtc, s.Mobile, s.MobileVerificationId), ct);
            s.Status = WebsiteSignupStatuses.Created;
            s.CreatedInKavaniiUtc ??= now;
            s.NextAttemptUtc = null;
            s.LastError = null;
            logger.LogInformation("Kavanii made practice {PracticeId} for website sign-up {SignupId} (new: {Created}).",
                result.PracticeId, s.Id, result.Created);
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.Conflict && e.ErrorCode == "email_registered")
        {
            s.Status = WebsiteSignupStatuses.EmailRegistered;
            s.NextAttemptUtc = null;
            s.LastError = "A Kavanii account already uses this email, so no practice was made.";
            var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == s.AccountId, ct);
            if (account is not null && account.Status == BillingStatuses.PendingActivation)
            {
                db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Job, "Website sign-up", s.LastError);
                billing.SetStatus(account, BillingStatuses.Cancelled, s.LastError);
                account.UpdatedUtc = now;
            }
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.Conflict && e.ErrorCode == "mobile_already_used")
        {
            // Another practice has the mobile (one trial per mobile): trying again won't change that, so no trial is left
            // waiting for a practice that can't be made.
            s.Status = WebsiteSignupStatuses.Failed;
            s.NextAttemptUtc = null;
            s.LastError = "Another Kavanii practice already uses this mobile number, so no practice was made.";
            var account = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == s.AccountId, ct);
            if (account is not null && account.Status == BillingStatuses.PendingActivation)
            {
                db.ChangeActor = new SubscriptionChangeActor(SubscriptionChangeActors.Job, "Website sign-up", s.LastError);
                billing.SetStatus(account, BillingStatuses.Cancelled, s.LastError);
                account.UpdatedUtc = now;
            }
        }
        catch (KavaniiServiceException e) when (e.Status == HttpStatusCode.BadRequest)
        {
            // Kavanii refused what was sent; trying again won't change that.
            s.Status = WebsiteSignupStatuses.Failed;
            s.NextAttemptUtc = null;
            s.LastError = Cut(e.Message, 500);
        }
        catch (KavaniiServiceException e)
        {
            s.LastError = Cut(e.Message, 500);
            if (s.Attempts >= MaxAttempts)
            {
                s.Status = WebsiteSignupStatuses.Failed;
                s.NextAttemptUtc = null;
            }
            else
            {
                s.NextAttemptUtc = now.AddMinutes(RetryMinutes[Math.Min(s.Attempts - 1, RetryMinutes.Length - 1)]);
            }
            logger.LogWarning("Website sign-up {SignupId} not made in Kavanii yet (attempt {Attempt}): {Error}", s.Id, s.Attempts, e.Message);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Sends the confirmation email again on day 2 and day 5 to owners who haven't confirmed. Saves.</summary>
    public async Task<int> RemindAsync(DateTime now, CancellationToken ct)
    {
        // Owners who have confirmed since the last run (the trial sync moved the account on).
        var confirmed = await (from s in db.Set<WebsiteSignup>()
                               join a in db.BillingAccounts on s.AccountId equals a.Id
                               where s.Status == WebsiteSignupStatuses.Created && a.Status != BillingStatuses.PendingActivation &&
                                     a.Status != BillingStatuses.Cancelled
                               select s).Take(200).ToListAsync(ct);
        foreach (var s in confirmed) Activated(s, now);

        var firstBy = now.AddDays(-FirstReminderDays);
        var secondBy = now.AddDays(-SecondReminderDays);
        var waiting = await db.Set<WebsiteSignup>()
            .Where(s => s.Status == WebsiteSignupStatuses.Created && s.CreatedInKavaniiUtc != null &&
                        ((s.FirstReminderUtc == null && s.CreatedInKavaniiUtc <= firstBy) ||
                         (s.SecondReminderUtc == null && s.CreatedInKavaniiUtc <= secondBy)))
            .OrderBy(s => s.CreatedInKavaniiUtc).Take(100).ToListAsync(ct);
        var sent = 0;
        foreach (var s in waiting)
        {
            var status = await db.BillingAccounts.AsNoTracking().Where(a => a.Id == s.AccountId).Select(a => a.Status).FirstOrDefaultAsync(ct);
            if (status is not null && status != BillingStatuses.PendingActivation)
            {
                // Confirmed (the trial started), or the account was closed: no reminder.
                if (status != BillingStatuses.Cancelled) Activated(s, now);
                else { s.FirstReminderUtc ??= now; s.SecondReminderUtc ??= now; }
                continue;
            }
            KavaniiOwnerInviteResult? answer;
            try
            {
                answer = await kavanii.ResendOwnerInviteAsync(s.PracticeId, ct);
            }
            catch (KavaniiServiceException e)
            {
                s.LastError = Cut($"Reminder not sent: {e.Message}", 500);
                s.UpdatedUtc = now;
                continue;
            }
            if (answer is null)
            {
                s.LastError = "Reminder not sent: Kavanii couldn't find the practice.";
                s.UpdatedUtc = now;
                continue;
            }
            if (answer.AlreadyActive) { Activated(s, now); continue; }
            // Day 5 or later with neither sent yet: one reminder covers both.
            if (s.FirstReminderUtc is null) s.FirstReminderUtc = now;
            if (s.CreatedInKavaniiUtc <= secondBy) s.SecondReminderUtc = now;
            s.LastError = null;
            s.UpdatedUtc = now;
            sent++;
        }
        await db.SaveChangesAsync(ct);
        return sent;
    }

    private static void Activated(WebsiteSignup s, DateTime now)
    {
        s.Status = WebsiteSignupStatuses.Activated;
        s.ActivatedUtc ??= now;
        s.UpdatedUtc = now;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
