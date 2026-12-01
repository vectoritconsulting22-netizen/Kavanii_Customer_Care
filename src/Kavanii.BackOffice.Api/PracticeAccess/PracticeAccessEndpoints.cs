using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.PracticeAccess;

public static class PracticeAccessAuditActions
{
    public const string Start = "practice-access.start";
    public const string Check = "practice-access.check";
    public const string CodeSent = "practice-access.code.sent";
    public const string CodeVerify = "practice-access.code.verify";
    public const string ApprovalRequested = "practice-access.approval.requested";
    public const string Approve = "practice-access.approve";
    public const string LinkSent = "practice-access.link.sent";
    public const string Resend = "practice-access.resend";
    public const string Revoke = "practice-access.revoke";
}

// ---- Requests and answers (camelCase JSON) ----

public sealed record StartResetRequest(Guid AccountId, Guid? TicketId, string? CallRef, string? CallerPhone);

public sealed record ResetChecksRequest(bool? NameOnAccount, string? AbnLast3);

public sealed record VerifyCodeRequest(string? Code);

public sealed record SendResetRequest(string? Reason, bool SignOutAllSessions, bool ResetMfa, bool EmailChanged,
    string? NewEmail);

public sealed record RevokeResetRequest(string? Reason);

public sealed record MasterUserDto(string Name, string EmailMasked, bool MfaEnabled, DateTime? LastLoginUtc,
    int FailedLoginsToday, bool Locked);

public sealed record PracticeAccessOverviewDto(Guid AccountId, string OrgNumberText, string PracticeName,
    MasterUserDto? Master, string? KavaniiError, bool CanApprove, IReadOnlyList<PasswordResetDto> Requests);

public sealed record PasswordResetDto(Guid Id, Guid AccountId, Guid PracticeId, string OwnerName, string TargetEmailMasked,
    bool MfaEnabled, DateTime? LastLoginUtc, int FailedLoginsToday, Guid? TicketId, string? CallRef,
    Guid RequestedById, string RequestedByName, string State, IReadOnlyList<string> ChecksPassed,
    DateTime? ChecksValidUntilUtc, bool CodeSent, DateTime? CodeExpiresUtc, int CodeTriesLeft,
    IReadOnlyList<string> RiskFlags, bool SuggestTeamLeadApproval, IReadOnlyList<string> ApprovalReasons,
    string? Reason, bool SignOutAllSessions, bool ResetMfa, string? NewEmailMasked,
    string? ApprovedByName, DateTime? ApprovedUtc, bool CanApprove,
    DateTime? LinkSentUtc, DateTime? LinkExpiresUtc, bool OwnerAlerted, Guid? KavaniiRequestId,
    Guid? ResendOfId, Guid? ReplacedById, bool CanResend, string? Error, DateTime CreatedUtc, DateTime UpdatedUtc);

/// <summary>
/// Practice master password reset, run by support (Phase 2, screen 10). Staff verify the caller (name on account, last 3
/// digits of the ABN, and a 6-digit code emailed to the master's registered address), then ask Kavanii to email a
/// one-time reset link. Support never sees, sets or reads a password; codes and links are never returned or logged.
/// An email change, an MFA reset or a risk flag needs a second approver (team lead, Admin or Platform Owner).
/// </summary>
public static class PracticeAccessEndpoints
{
    public const int MaxReason = 500;
    public const int MaxCodeTries = 3;
    public const int FailedLoginsRisk = 3;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan ChecksLifetime = TimeSpan.FromMinutes(30);

    /// <summary>Support staff (by email) who may approve as team leads, besides Admins and Platform Owners.</summary>
    public const string TeamLeadsKey = "PracticeAccess:TeamLeadEmails";

    private static readonly StaffRole[] Allowed = [StaffRole.Support, StaffRole.Admin, StaffRole.PlatformOwner];

    public static void MapPracticeAccessEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/practice-access").WithTags("Practice access")
            .RequireAuthorization(Policies.Support)
            .AddEndpointFilter(async (context, next) =>
                IsAllowed(context.HttpContext.User)
                    ? await next(context)
                    : Problem(StatusCodes.Status403Forbidden, "Only Support, Admins and Platform Owners can reset practice access."));
        g.MapGet("/accounts/{accountId:guid}", Overview);
        g.MapPost("/requests", Start);
        g.MapGet("/requests/{id:guid}", Get);
        g.MapPost("/requests/{id:guid}/checks", Checks);
        g.MapPost("/requests/{id:guid}/send-code", SendCode);
        g.MapPost("/requests/{id:guid}/verify-code", VerifyCode);
        g.MapPost("/requests/{id:guid}/reset", Reset);
        g.MapPost("/requests/{id:guid}/approve", Approve);
        g.MapPost("/requests/{id:guid}/retry", Retry);
        g.MapPost("/requests/{id:guid}/resend", Resend);
        g.MapPost("/requests/{id:guid}/revoke", Revoke);
    }

    // ---------- Helpers ----------

    private static bool IsAllowed(ClaimsPrincipal user) => Allowed.Any(r => user.IsInRole(r.ToString()));

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static IResult Conflict(string message) => Problem(StatusCodes.Status409Conflict, message);

    private static IResult NotFound(string what = "That reset request wasn't found.") =>
        Problem(StatusCodes.Status404NotFound, what);

    private static IResult KavaniiDown(string message) => Problem(StatusCodes.Status502BadGateway, message);

    private static Guid StaffId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var id) ? id : Guid.Empty;

    private static string StaffName(ClaimsPrincipal user) => user.FindFirst(StaffClaims.Name)?.Value ?? "Staff";

    /// <summary>Admins and Platform Owners, or Support staff named as team leads in configuration.</summary>
    internal static bool IsApprover(ClaimsPrincipal user, IConfiguration config)
    {
        if (user.IsInRole(nameof(StaffRole.Admin)) || user.IsInRole(nameof(StaffRole.PlatformOwner))) return true;
        if (!user.IsInRole(nameof(StaffRole.Support))) return false;
        var email = StaffUser.NormaliseEmail(user.FindFirst(StaffClaims.Email)?.Value);
        if (email.Length == 0) return false;
        var leads = (config[TeamLeadsKey] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(StaffUser.NormaliseEmail);
        return leads.Contains(email);
    }

    /// <summary>"ada@example.com" → "a**@example.com". Never the full address.</summary>
    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return "";
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        var local = email[..at];
        var shown = local.Length <= 2 ? local[..1] : local[..1] + new string('*', Math.Min(local.Length - 2, 6)) + local[^1];
        if (local.Length <= 2) shown += "*";
        return shown + email[at..];
    }

    /// <summary>HMAC-SHA256 of the code keyed by the request id, so the same code hashes differently per request.</summary>
    internal static string HashCode(Guid requestId, string code) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("practice-access:" + requestId.ToString("N")),
            Encoding.UTF8.GetBytes(code))).ToLowerInvariant();

    private static string Digits(string? value) => new((value ?? "").Where(char.IsAsciiDigit).ToArray());

    private static DateTime Now(TimeProvider clock) => clock.GetUtcNow().UtcDateTime;

    private static async Task<(BillingAccount? Account, string Target)> AccountAsync(BackOfficeDbContext db, Guid id,
        CancellationToken ct)
    {
        if (await OrgNumberAssigner.EnsureAsync(db, id, ct) is null) return (null, "");
        var a = await db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return a is null ? (null, "") : (a, CustomerEndpoints.Target(a));
    }

    /// <summary>"ORG-000184 (account id)", so the event shows on the Customer 360 timeline.</summary>
    private static string AuditTarget(PasswordResetRequest _, string accountTarget) => accountTarget;

    /// <summary>Safe audit wording: who, ticket, call, checks. Never codes, links or full email addresses.</summary>
    private static string Context(PasswordResetRequest r)
    {
        var parts = new List<string> { $"Request {r.Id}", $"master {r.OwnerName} ({MaskEmail(r.TargetEmail)})" };
        if (r.TicketId is { } t) parts.Add($"ticket {t}");
        if (!string.IsNullOrEmpty(r.CallRef)) parts.Add($"call {r.CallRef}");
        parts.Add("checks passed: " + (r.Checks().Count == 0 ? "none" : string.Join(", ", r.Checks())));
        if (r.Risks().Count > 0) parts.Add("risk: " + string.Join(", ", r.Risks()));
        return string.Join("; ", parts);
    }

    private static IReadOnlyList<string> ApprovalReasons(PasswordResetRequest r)
    {
        var reasons = new List<string>();
        if (r.EmailChange is not null) reasons.Add("Email changed");
        if (r.ResetMfa) reasons.Add("Reset MFA");
        if (r.Risks().Contains(ResetRisks.UnknownCaller)) reasons.Add("Call from a number not on the customer's contacts");
        if (r.Risks().Contains(ResetRisks.FailedLogins)) reasons.Add($"{r.FailedLoginsToday} failed sign-ins today");
        return reasons;
    }

    private static bool ChecksValid(PasswordResetRequest r, DateTime now) =>
        ResetChecks.All.All(r.Passed) && r.ChecksPassedUtc is { } at && now < at + ChecksLifetime;

    private static PasswordResetDto Dto(PasswordResetRequest r, ClaimsPrincipal user, IConfiguration config, DateTime now)
    {
        var me = StaffId(user);
        return new PasswordResetDto(r.Id, r.AccountId, r.PracticeId, r.OwnerName, MaskEmail(r.TargetEmail),
            r.MfaEnabled, r.LastLoginUtc, r.FailedLoginsToday, r.TicketId, r.CallRef, r.RequestedById,
            r.RequestedByName, r.State, r.Checks(), r.ChecksPassedUtc?.Add(ChecksLifetime),
            r.EmailCodeHash is not null, r.EmailCodeHash is not null ? r.EmailCodeExpiresUtc : null,
            Math.Max(0, MaxCodeTries - r.FailedCodeTries), r.Risks(), r.Risks().Count > 0, ApprovalReasons(r),
            r.Reason, r.SignOutAllSessions, r.ResetMfa, r.EmailChange is null ? null : MaskEmail(r.EmailChange),
            r.ApprovedByName, r.ApprovedUtc,
            r.State == ResetStates.NeedsApproval && r.RequestedById != me && IsApprover(user, config),
            r.LinkSentUtc, r.LinkExpiresUtc, r.LinkSentUtc is not null, r.KavaniiRequestId, r.ResendOfId,
            r.ReplacedById,
            r.ReplacedById is null && r.State is ResetStates.Sent or ResetStates.Revoked or ResetStates.Failed &&
                ChecksValid(r, now),
            r.Error, r.CreatedUtc, r.UpdatedUtc);
    }

    // ---------- Overview ----------

    private static async Task<IResult> Overview(Guid accountId, BackOfficeDbContext db, KavaniiServiceClient kavanii,
        ClaimsPrincipal user, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var (a, _) = await AccountAsync(db, accountId, ct);
        if (a is null) return NotFound("That customer wasn't found.");

        MasterUserDto? master = null;
        string? error = null;
        try
        {
            var owners = await kavanii.GetPracticeOwnersAsync(a.PracticeId, ct);
            var m = owners?.Owners.FirstOrDefault(o => o.IsMaster);
            if (m is null) error = "Kavanii has no practice master for this practice.";
            else master = new MasterUserDto(m.Name, MaskEmail(m.Email), m.MfaEnabled, m.LastLoginUtc,
                m.FailedLoginsToday, m.Locked);
        }
        catch (KavaniiServiceException e)
        {
            error = e.Message;
        }

        var now = Now(clock);
        var rows = await db.Set<PasswordResetRequest>().AsNoTracking().Where(r => r.AccountId == accountId)
            .OrderByDescending(r => r.CreatedUtc).Take(10).ToListAsync(ct);
        return Results.Ok(new PracticeAccessOverviewDto(a.Id, OrgNumbers.Format(a.OrgNumber), a.PracticeName, master,
            error, IsApprover(user, config), rows.Select(r => Dto(r, user, config, now)).ToList()));
    }

    private static async Task<IResult> Get(Guid id, BackOfficeDbContext db, ClaimsPrincipal user, IConfiguration config,
        TimeProvider clock, CancellationToken ct)
    {
        var r = await db.Set<PasswordResetRequest>().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return r is null ? NotFound() : Results.Ok(Dto(r, user, config, Now(clock)));
    }

    // ---------- a. Start ----------

    private static async Task<IResult> Start(StartResetRequest? request, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        if (request is null || request.AccountId == Guid.Empty) return Bad("Choose the customer.");
        var callRef = string.IsNullOrWhiteSpace(request.CallRef) ? null : request.CallRef.Trim();
        if (callRef is { Length: > 100 }) return Bad("The call reference is too long.");

        var (a, target) = await AccountAsync(db, request.AccountId, ct);
        if (a is null) return NotFound("That customer wasn't found.");

        KavaniiPracticeOwnerAccess? master;
        try
        {
            var owners = await kavanii.GetPracticeOwnersAsync(a.PracticeId, ct);
            if (owners is null) return NotFound("Kavanii couldn't find this practice.");
            master = owners.Owners.FirstOrDefault(o => o.IsMaster);
        }
        catch (KavaniiServiceException e)
        {
            return KavaniiDown(e.Message);
        }
        if (master is null) return Conflict("Kavanii has no practice master for this practice.");
        if (string.IsNullOrWhiteSpace(master.Email))
            return Conflict("Kavanii has no registered email for the practice master, so no code or link can be sent.");

        // Risk: a phone request from a number that isn't one of the customer's contacts (or withheld).
        var risks = new List<string>();
        var phoneGiven = !string.IsNullOrWhiteSpace(request.CallerPhone);
        if (phoneGiven || callRef is not null)
        {
            var digits = PhoneNumbers.Normalise(request.CallerPhone);
            var known = digits is not null && await db.Set<CustomerContact>().AnyAsync(c =>
                c.AccountId == a.Id && !c.IsArchived && c.PhoneDigits == digits, ct);
            if (!known) risks.Add(ResetRisks.UnknownCaller);
        }
        if (master.FailedLoginsToday >= FailedLoginsRisk) risks.Add(ResetRisks.FailedLogins);

        var now = Now(clock);
        var r = new PasswordResetRequest
        {
            AccountId = a.Id,
            PracticeId = a.PracticeId,
            KavaniiUserId = master.UserId,
            OwnerName = Cut(master.Name, 200),
            TargetEmail = master.Email.Trim(),
            MfaEnabled = master.MfaEnabled,
            LastLoginUtc = master.LastLoginUtc,
            FailedLoginsToday = master.FailedLoginsToday,
            TicketId = request.TicketId,
            CallRef = callRef,
            RequestedById = StaffId(user),
            RequestedByName = Cut(StaffName(user), 200),
            RiskFlags = string.Join(',', risks),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.Add(r);
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Start, AuditTarget(r, target), AuditStatus.Success,
            "Practice master password reset started. " + Context(r) +
            (risks.Count > 0 ? ". Suggest team lead approval." : "."));
        return Results.Ok(Dto(r, user, config, now));
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    private static async Task<(PasswordResetRequest? Row, string Target)> RowAsync(BackOfficeDbContext db, Guid id,
        CancellationToken ct)
    {
        var r = await db.Set<PasswordResetRequest>().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return (null, "");
        var (_, target) = await AccountAsync(db, r.AccountId, ct);
        return (r, target);
    }

    // ---------- b. Verify the requester ----------

    private static async Task<IResult> Checks(Guid id, ResetChecksRequest? request, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State != ResetStates.Verifying) return Conflict("The checks are already done for this request.");
        if (request is null) return Bad("Tick the checks the caller passed.");

        if (request.NameOnAccount == true && !r.Passed(ResetChecks.Name))
        {
            r.Pass(ResetChecks.Name);
            r.UpdatedUtc = Now(clock);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Check, AuditTarget(r, target),
                AuditStatus.Success, "Name on account confirmed. " + Context(r));
        }

        if (!string.IsNullOrWhiteSpace(request.AbnLast3) && !r.Passed(ResetChecks.AbnLast3))
        {
            var given = Digits(request.AbnLast3);
            if (given.Length != 3) return Bad("Type the last 3 digits of the ABN.");
            string abn;
            try
            {
                var summary = await kavanii.GetPracticeSummaryAsync(r.PracticeId, ct);
                abn = Digits(summary?.Abn);
            }
            catch (KavaniiServiceException e)
            {
                return KavaniiDown(e.Message);
            }
            if (abn.Length < 3)
                return Conflict("Kavanii has no ABN for this practice. Ask a team lead how to verify this caller.");

            // Compared here; the ABN itself is never sent to the browser.
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(abn[^3..]), Encoding.ASCII.GetBytes(given)))
            {
                await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Check, AuditTarget(r, target),
                    AuditStatus.Failure, "ABN last 3 digits didn't match. " + Context(r));
                return Bad("Those aren't the last 3 digits of the practice's ABN.");
            }
            r.Pass(ResetChecks.AbnLast3);
            r.UpdatedUtc = Now(clock);
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Check, AuditTarget(r, target),
                AuditStatus.Success, "ABN last 3 digits matched. " + Context(r));
        }

        return Results.Ok(Dto(r, user, config, Now(clock)));
    }

    private static async Task<IResult> SendCode(Guid id, BackOfficeDbContext db, IEmailSender email,
        IOptionsMonitor<EmailOptions> emailOptions, AuditLog audit, ClaimsPrincipal user, IConfiguration config,
        TimeProvider clock, CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State != ResetStates.Verifying) return Conflict("A code can only be sent while verifying the caller.");
        if (!r.Passed(ResetChecks.Name) || !r.Passed(ResetChecks.AbnLast3))
            return Conflict("Confirm the name on the account and the ABN's last 3 digits first.");

        var now = Now(clock);
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        r.EmailCodeHash = HashCode(r.Id, code);
        r.EmailCodeExpiresUtc = now + CodeLifetime;
        r.UpdatedUtc = now;

        var practice = await db.BillingAccounts.AsNoTracking().Where(a => a.Id == r.AccountId)
            .Select(a => a.PracticeName).FirstOrDefaultAsync(ct) ?? "your practice";
        var text =
            $"Hi {r.OwnerName},\n\n" +
            $"Someone has asked Kavanii Support for help getting back into {practice}'s Kavanii account.\n\n" +
            $"If that's you, read this code to the support person: {code}\n\n" +
            "It works once and expires in 10 minutes. Kavanii Support will never ask for your password.\n\n" +
            "If you didn't ask for help, don't share the code. Reply to this email or call us so we can check your account.\n\n" +
            "Kavanii Support";
        try
        {
            await email.SendAsync(new OutboundEmail(r.TargetEmail, r.OwnerName, "Your Kavanii verification code", text,
                $"<access-{Guid.NewGuid():N}@{emailOptions.CurrentValue.MessageIdDomain}>", null), ct);
        }
        catch (Exception e) when (e is SmtpException or InvalidOperationException or IOException)
        {
            return KavaniiDown("The code email couldn't be sent. Try again in a minute.");
        }
        await db.SaveChangesAsync(ct);

        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.CodeSent, AuditTarget(r, target),
            AuditStatus.Success, "6-digit code emailed to the registered address (valid 10 minutes). " + Context(r));
        return Results.Ok(Dto(r, user, config, now));
    }

    private static async Task<IResult> VerifyCode(Guid id, VerifyCodeRequest? request, BackOfficeDbContext db,
        AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State == ResetStates.Locked)
            return Problem(StatusCodes.Status423Locked, "This request is locked after 3 wrong codes. Start a new one.");
        if (r.State != ResetStates.Verifying) return Conflict("This request isn't waiting for a code.");
        if (r.EmailCodeHash is null) return Conflict("Send the code first.");

        var now = Now(clock);
        if (r.EmailCodeExpiresUtc is not { } expires || now >= expires)
        {
            r.EmailCodeHash = null;
            r.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            return Conflict("The code has expired. Send a new one.");
        }

        var given = Digits(request?.Code);
        var ok = given.Length == 6 && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(HashCode(r.Id, given)), Encoding.ASCII.GetBytes(r.EmailCodeHash));
        if (!ok)
        {
            r.FailedCodeTries++;
            r.UpdatedUtc = now;
            if (r.FailedCodeTries >= MaxCodeTries)
            {
                r.State = ResetStates.Locked;
                r.EmailCodeHash = null;
                await db.SaveChangesAsync(ct);
                await audit.WriteStaffAsync(user, PracticeAccessAuditActions.CodeVerify, AuditTarget(r, target),
                    AuditStatus.Locked, "3 wrong codes: request locked. " + Context(r));
                return Problem(StatusCodes.Status423Locked, "That's 3 wrong codes, so this request is locked. Start a new one.");
            }
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.CodeVerify, AuditTarget(r, target),
                AuditStatus.Failure, $"Wrong code ({r.FailedCodeTries} of {MaxCodeTries}). " + Context(r));
            var left = MaxCodeTries - r.FailedCodeTries;
            return Bad($"That code isn't right. {left} {(left == 1 ? "try" : "tries")} left.");
        }

        r.Pass(ResetChecks.EmailCode);
        r.ChecksPassedUtc = now;
        r.EmailCodeHash = null;
        r.EmailCodeExpiresUtc = null;
        r.State = ResetStates.Ready;
        r.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.CodeVerify, AuditTarget(r, target),
            AuditStatus.Success, "Email code verified. " + Context(r));
        return Results.Ok(Dto(r, user, config, now));
    }

    // ---------- c. Reset ----------

    private static async Task<IResult> Reset(Guid id, SendResetRequest? request, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State != ResetStates.Ready) return Conflict("This request isn't ready to send a reset link.");
        var now = Now(clock);
        if (!ChecksValid(r, now)) return Conflict("The caller's checks have expired (30 minutes). Start a new request.");
        if (request is null || string.IsNullOrWhiteSpace(request.Reason)) return Bad("Give a reason.");
        var reason = request.Reason.Trim();
        if (reason.Length > MaxReason) return Bad($"Keep the reason under {MaxReason} characters.");

        string? newEmail = null;
        if (request.EmailChanged)
        {
            newEmail = (request.NewEmail ?? "").Trim().ToLowerInvariant();
            if (newEmail.Length is 0 or > 254 || !MailAddress.TryCreate(newEmail, out var parsed) || parsed.Address != newEmail)
                return Bad("Type the master's new email address.");
            if (string.Equals(newEmail, r.TargetEmail, StringComparison.OrdinalIgnoreCase))
                return Bad("That's already the registered email.");
        }

        r.Reason = reason;
        r.SignOutAllSessions = request.SignOutAllSessions;
        r.ResetMfa = request.ResetMfa;
        r.EmailChange = newEmail;
        r.UpdatedUtc = now;

        if (ApprovalReasons(r).Count > 0)
        {
            r.State = ResetStates.NeedsApproval;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.ApprovalRequested, AuditTarget(r, target),
                AuditStatus.Success, $"Team lead approval needed ({string.Join(", ", ApprovalReasons(r))}). " +
                Options(r) + " " + Context(r));
            return Results.Ok(Dto(r, user, config, now));
        }

        await db.SaveChangesAsync(ct);
        return await SendLink(r, target, db, kavanii, audit, user, config, clock, ct);
    }

    private static string Options(PasswordResetRequest r) =>
        $"Options: one-time link{(r.SignOutAllSessions ? ", sign out all sessions" : "")}" +
        $"{(r.ResetMfa ? ", reset MFA" : "")}{(r.EmailChange is not null ? $", email changed to {MaskEmail(r.EmailChange)}" : "")}. " +
        $"Reason: {r.Reason}.";

    private static async Task<IResult> Approve(Guid id, BackOfficeDbContext db, KavaniiServiceClient kavanii,
        AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (!IsApprover(user, config))
            return Problem(StatusCodes.Status403Forbidden, "Only a team lead, Admin or Platform Owner can approve this.");
        if (r.RequestedById == StaffId(user))
            return Problem(StatusCodes.Status403Forbidden, "Someone other than the requester must approve this.");
        if (r.State != ResetStates.NeedsApproval) return Conflict("This request isn't waiting for approval.");
        var now = Now(clock);
        if (!ChecksValid(r, now)) return Conflict("The caller's checks have expired (30 minutes). Start a new request.");

        r.ApprovedById = StaffId(user);
        r.ApprovedByName = Cut(StaffName(user), 200);
        r.ApprovedUtc = now;
        r.State = ResetStates.Ready;
        r.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Approve, AuditTarget(r, target),
            AuditStatus.Success, $"Approved ({string.Join(", ", ApprovalReasons(r))}); requested by {r.RequestedByName}. " +
            Context(r));
        return await SendLink(r, target, db, kavanii, audit, user, config, clock, ct);
    }

    /// <summary>Sends again with the same request id after Kavanii failed (Kavanii handles each id once).</summary>
    private static async Task<IResult> Retry(Guid id, BackOfficeDbContext db, KavaniiServiceClient kavanii,
        AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State != ResetStates.Failed) return Conflict("Only a failed request can be tried again.");
        if (!ChecksValid(r, Now(clock))) return Conflict("The caller's checks have expired (30 minutes). Start a new request.");
        if (ApprovalReasons(r).Count > 0 && r.ApprovedById is null) return Conflict("This request still needs approval.");
        return await SendLink(r, target, db, kavanii, audit, user, config, clock, ct);
    }

    private static async Task<IResult> SendLink(PasswordResetRequest r, string target, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        r.KavaniiRequestId = r.Id;
        var ticketRef = r.TicketId?.ToString() ?? r.CallRef;
        try
        {
            var result = await kavanii.PostPasswordResetAsync(r.PracticeId, r.KavaniiUserId,
                new KavaniiPasswordResetRequest(r.Id, r.SignOutAllSessions, r.ResetMfa, r.RequestedByName, ticketRef,
                    r.EmailChange), ct);
            var now = Now(clock);
            r.State = ResetStates.Sent;
            r.LinkSentUtc = now;
            r.LinkExpiresUtc = result.LinkExpiresUtc;
            r.Error = null;
            r.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.LinkSent, AuditTarget(r, target),
                AuditStatus.Success,
                $"Kavanii emailed a one-time reset link to the registered address (expires {result.LinkExpiresUtc:u}); " +
                "Kavanii alerts the owner by email and SMS. " + Options(r) + " " + Context(r));
            return Results.Ok(Dto(r, user, config, now));
        }
        catch (KavaniiServiceException e)
        {
            var now = Now(clock);
            r.State = ResetStates.Failed;
            r.Error = Cut(e.Message, 500);
            r.UpdatedUtc = now;
            await db.SaveChangesAsync(CancellationToken.None);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.LinkSent, AuditTarget(r, target),
                AuditStatus.Failure, $"Kavanii didn't send the link: {r.Error} " + Context(r));
            return Results.Json(Dto(r, user, config, now), statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // ---------- d. Result: resend and revoke ----------

    private static async Task<IResult> Resend(Guid id, BackOfficeDbContext db, KavaniiServiceClient kavanii,
        AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock, CancellationToken ct)
    {
        var (old, target) = await RowAsync(db, id, ct);
        if (old is null) return NotFound();
        if (old.ReplacedById is not null) return Conflict("This request has already been resent.");
        if (old.State is not (ResetStates.Sent or ResetStates.Revoked or ResetStates.Failed))
            return Conflict("Only a sent, revoked or failed request can be resent.");
        var now = Now(clock);
        if (!ChecksValid(old, now)) return Conflict("The caller's checks have expired (30 minutes). Start a new request.");

        // The earlier link stops working before a new one goes out.
        if (old.State == ResetStates.Sent && old.LinkExpiresUtc is { } exp && now < exp)
        {
            try
            {
                await kavanii.RevokePasswordResetAsync(old.PracticeId, old.KavaniiUserId, old.Id, ct);
            }
            catch (KavaniiServiceException e)
            {
                return KavaniiDown(e.Message);
            }
            old.State = ResetStates.Revoked;
        }

        var r = new PasswordResetRequest
        {
            AccountId = old.AccountId, PracticeId = old.PracticeId, KavaniiUserId = old.KavaniiUserId,
            OwnerName = old.OwnerName, TargetEmail = old.TargetEmail, MfaEnabled = old.MfaEnabled,
            LastLoginUtc = old.LastLoginUtc, FailedLoginsToday = old.FailedLoginsToday, TicketId = old.TicketId,
            CallRef = old.CallRef, RequestedById = StaffId(user), RequestedByName = Cut(StaffName(user), 200),
            ChecksPassed = old.ChecksPassed, ChecksPassedUtc = old.ChecksPassedUtc, RiskFlags = old.RiskFlags,
            Reason = old.Reason, SignOutAllSessions = old.SignOutAllSessions, ResetMfa = old.ResetMfa,
            EmailChange = old.EmailChange, ResendOfId = old.Id, State = ResetStates.Ready,
            CreatedUtc = now, UpdatedUtc = now,
        };
        db.Add(r);
        old.ReplacedById = r.Id;
        old.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Resend, AuditTarget(r, target), AuditStatus.Success,
            $"Resent as a new request (replaces {old.Id}; earlier link revoked). " + Context(r));

        if (ApprovalReasons(r).Count > 0)
        {
            r.State = ResetStates.NeedsApproval;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, PracticeAccessAuditActions.ApprovalRequested, AuditTarget(r, target),
                AuditStatus.Success, $"Team lead approval needed ({string.Join(", ", ApprovalReasons(r))}). " +
                Options(r) + " " + Context(r));
            return Results.Ok(Dto(r, user, config, now));
        }
        return await SendLink(r, target, db, kavanii, audit, user, config, clock, ct);
    }

    private static async Task<IResult> Revoke(Guid id, RevokeResetRequest? request, BackOfficeDbContext db,
        KavaniiServiceClient kavanii, AuditLog audit, ClaimsPrincipal user, IConfiguration config, TimeProvider clock,
        CancellationToken ct)
    {
        var (r, target) = await RowAsync(db, id, ct);
        if (r is null) return NotFound();
        if (r.State is ResetStates.Revoked) return Conflict("This request is already revoked.");
        if (r.State is ResetStates.Locked) return Conflict("This request is locked; nothing was sent.");
        var why = request?.Reason?.Trim();
        if (why is { Length: > MaxReason }) return Bad($"Keep the reason under {MaxReason} characters.");

        var calledKavanii = false;
        if (r.State == ResetStates.Sent)
        {
            try
            {
                await kavanii.RevokePasswordResetAsync(r.PracticeId, r.KavaniiUserId, r.Id, ct);
                calledKavanii = true;
            }
            catch (KavaniiServiceException e)
            {
                await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Revoke, AuditTarget(r, target),
                    AuditStatus.Failure, $"Kavanii didn't revoke the link: {e.Message} " + Context(r));
                return KavaniiDown(e.Message);
            }
        }

        var now = Now(clock);
        r.State = ResetStates.Revoked;
        r.EmailCodeHash = null;
        r.UpdatedUtc = now;
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(user, PracticeAccessAuditActions.Revoke, AuditTarget(r, target), AuditStatus.Success,
            (calledKavanii ? "Reset link revoked in Kavanii. " : "Request cancelled before a link was sent. ") +
            (string.IsNullOrEmpty(why) ? "" : $"Reason: {why}. ") + Context(r));
        return Results.Ok(Dto(r, user, config, now));
    }
}
