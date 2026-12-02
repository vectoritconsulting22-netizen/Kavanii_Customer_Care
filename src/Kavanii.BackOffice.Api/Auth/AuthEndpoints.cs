using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Auth;

public sealed record SignInRequest(string? Email, string? Password);

public sealed record MfaTokenRequest(string? MfaToken);

public sealed record MfaCodeRequest(string? MfaToken, string? Code);

public sealed record SignInStepResponse(string Step, string MfaToken);

public sealed record EnrolStartResponse(string Secret, string OtpauthUri);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>
/// <paramref name="Permissions"/>: everything they can do (see Perms). <paramref name="Role"/>: their main responsibility. <paramref name="Access"/>: every responsibility they hold, highest
/// first. <paramref name="RoleName"/>: the role they were given, such as "Support team".
/// <paramref name="MustChangePassword"/>: the person signed in with a temporary password and must choose their own.
/// </summary>
public sealed record MeResponse(Guid Id, string Email, string Name, string Role, bool MustChangePassword,
    string[] Access, string RoleName, string[] Permissions)
{
    public static MeResponse From(StaffUser u, string? roleName = null) => new(u.Id, u.Email, u.Name, u.Role.ToString(),
        u.MustChangePassword, StaffAccess.Of(u).Select(r => r.ToString()).ToArray(),
        roleName ?? StaffRoleDefinition.Seed.FirstOrDefault(d => d.Id == u.RoleDefinitionId)?.Name ?? u.Role.ToString(),
        Perms.Decode(u.Permissions));
}

public static class AuthEndpoints
{
    public const int MaxFailedSignIns = 5;
    public static readonly TimeSpan LockoutPeriod = TimeSpan.FromMinutes(15);
    public const string MfaIssuer = "Kavanii Back Office";

    public const string WrongDetailsMessage = "That email or password isn't right.";
    public const string LockedMessage =
        "Too many tries. This account is locked for 15 minutes. Try again later, or ask an Admin for help.";
    public const string WrongCodeMessage = "That code isn't right. Check your authenticator app and try again.";
    public const string ExpiredMessage = "Your sign-in has timed out. Please start again.";
    public const string TemporaryPasswordExpiredMessage = "This temporary password has expired. Ask an Admin for a new one.";
    public const string WrongCurrentPasswordMessage = "Your current password isn't right.";
    public const string SamePasswordMessage = "Choose a new password that's different from your current one.";

    // Used to spend the same time hashing when the email is unknown, so timing doesn't reveal who has an account.
    private static readonly StaffUser DummyUser = new();
    private static readonly string DummyHash = new PasswordHasher<StaffUser>().HashPassword(DummyUser, "not-a-real-password");

    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").WithTags("Staff sign-in").RequireRateLimiting(RateLimits.Auth);

        auth.MapPost("/sign-in", SignIn).AllowAnonymous();
        auth.MapPost("/mfa/enrol/start", EnrolStart).AllowAnonymous();
        auth.MapPost("/mfa/enrol/confirm", EnrolConfirm).AllowAnonymous();
        auth.MapPost("/mfa", VerifyMfa).AllowAnonymous();
        auth.MapPost("/sign-out", SignOut).AllowAnonymous();
        auth.MapPost("/change-password", ChangePassword).RequireAuthorization(Policies.Staff).AllowDuringPasswordChange();
        // Called on every page load, so it isn't counted against the sign-in rate limit.
        auth.MapGet("/me", Me).RequireAuthorization(Policies.Staff).DisableRateLimiting().AllowDuringPasswordChange();
    }

    private static async Task<IResult> SignIn(SignInRequest request, BackOfficeDbContext db,
        IPasswordHasher<StaffUser> hasher, MfaTokenService mfaTokens, AuditLog audit, TimeProvider clock)
    {
        var email = StaffUser.NormaliseEmail(request.Email);
        var password = request.Password ?? "";
        var now = clock.GetUtcNow().UtcDateTime;

        var user = email.Length == 0 ? null : await db.StaffUsers.SingleOrDefaultAsync(u => u.Email == email);
        if (user is null || !user.IsActive)
        {
            hasher.VerifyHashedPassword(DummyUser, DummyHash, password);
            await audit.WriteAsync(AuditActorTypes.Staff, null, null, AuditActions.SignInPassword, email,
                AuditStatus.Failure, user is null ? "No staff member with this email." : "Staff member is inactive.");
            return Problem(StatusCodes.Status401Unauthorized, WrongDetailsMessage);
        }

        if (IsLocked(user, now))
        {
            await audit.WriteForUserAsync(user, AuditActions.SignInPassword, AuditStatus.Locked,
                "Sign-in refused while the account is locked.");
            return Problem(StatusCodes.Status423Locked, LockedMessage);
        }

        var check = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (check == PasswordVerificationResult.Failed)
            return await RecordFailure(user, db, audit, now, AuditActions.SignInPassword, "Wrong password.",
                WrongDetailsMessage);

        // A temporary password from an Admin works for 72 hours. Not counted as a failed try: the password was right.
        if (user.MustChangePassword && user.TemporaryPasswordExpiresUtc is { } expires && expires <= now)
        {
            await audit.WriteForUserAsync(user, AuditActions.SignInPassword, AuditStatus.Failure,
                "Temporary password has expired.");
            return Problem(StatusCodes.Status401Unauthorized, TemporaryPasswordExpiredMessage);
        }

        if (check == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
            await db.SaveChangesAsync();
        }

        var step = user.MfaEnabled ? MfaSteps.Verify : MfaSteps.Enrol;
        await audit.WriteForUserAsync(user, AuditActions.SignInPassword, AuditStatus.Success,
            step == MfaSteps.Verify ? "Password correct. MFA code next." : "Password correct. MFA set-up next.");
        return Results.Ok(new SignInStepResponse(step, mfaTokens.Issue(user, step)));
    }

    private static async Task<IResult> EnrolStart(MfaTokenRequest request, BackOfficeDbContext db,
        MfaTokenService mfaTokens, MfaSecretProtector secrets, AuditLog audit, TimeProvider clock)
    {
        var (user, error) = await LoadFromTicket(request.MfaToken, MfaSteps.Enrol, db, mfaTokens, clock);
        if (user is null) return error!;

        var secret = Base32.Encode(Totp.NewSecret());
        user.MfaSecret = secrets.Protect(secret);
        await db.SaveChangesAsync();
        await audit.WriteForUserAsync(user, AuditActions.MfaEnrolStart, AuditStatus.Success,
            "New authenticator secret created.");

        return Results.Ok(new EnrolStartResponse(secret, Totp.OtpAuthUri(MfaIssuer, user.Email, secret)));
    }

    private static async Task<IResult> EnrolConfirm(MfaCodeRequest request, HttpContext http, BackOfficeDbContext db,
        MfaTokenService mfaTokens, MfaSecretProtector secrets, TokenFactory tokens, AuditLog audit, TimeProvider clock,
        IHostEnvironment env)
    {
        var (user, error) = await LoadFromTicket(request.MfaToken, MfaSteps.Enrol, db, mfaTokens, clock);
        if (user is null) return error!;
        var key = secrets.TryUnprotectToKey(user.MfaSecret);
        if (key is null) return Problem(StatusCodes.Status400BadRequest, "Start MFA set-up again, please.");

        var now = clock.GetUtcNow();
        if (Totp.MatchStep(key, request.Code, now, lastAcceptedStep: user.LastTotpStep) is not { } step)
            return await RecordFailure(user, db, audit, now.UtcDateTime, AuditActions.MfaEnrol,
                "Wrong or already used code while setting up MFA.", WrongCodeMessage);

        user.LastTotpStep = step;
        user.MfaEnabled = true;
        await db.SaveChangesAsync();
        await audit.WriteForUserAsync(user, AuditActions.MfaEnrol, AuditStatus.Success, "Authenticator app set up.");
        return await CompleteSignIn(user, http, db, tokens, audit, now.UtcDateTime, env);
    }

    private static async Task<IResult> VerifyMfa(MfaCodeRequest request, HttpContext http, BackOfficeDbContext db,
        MfaTokenService mfaTokens, MfaSecretProtector secrets, TokenFactory tokens, AuditLog audit, TimeProvider clock,
        IHostEnvironment env)
    {
        var (user, error) = await LoadFromTicket(request.MfaToken, MfaSteps.Verify, db, mfaTokens, clock);
        if (user is null) return error!;

        var key = secrets.TryUnprotectToKey(user.MfaSecret);
        if (key is null)
        {
            await audit.WriteForUserAsync(user, AuditActions.SignInMfa, AuditStatus.Failure,
                "Stored MFA secret could not be decrypted (Data Protection keys changed?).");
            return Problem(StatusCodes.Status409Conflict,
                "Your MFA set-up can't be checked. Ask an Admin to reset your MFA, then sign in again.");
        }

        var now = clock.GetUtcNow();
        // A code is accepted once: the same code again (or an older one) within its window is refused.
        if (Totp.MatchStep(key, request.Code, now, lastAcceptedStep: user.LastTotpStep) is not { } step)
            return await RecordFailure(user, db, audit, now.UtcDateTime, AuditActions.SignInMfa,
                "Wrong or already used MFA code.", WrongCodeMessage);

        user.LastTotpStep = step; // also ends this mfaToken (it carries the step it was made at)
        return await CompleteSignIn(user, http, db, tokens, audit, now.UtcDateTime, env);
    }

    private static async Task<IResult> SignOut(HttpContext http, BackOfficeDbContext db, AuditLog audit,
        IHostEnvironment env)
    {
        var session = await http.AuthenticateAsync(AuthSchemes.Staff);
        if (session.Succeeded && Guid.TryParse(session.Principal.FindFirst(StaffClaims.Subject)?.Value, out var id))
        {
            var user = await db.StaffUsers.FindAsync(id);
            if (user is not null)
            {
                // New stamp: this session (and any other copy of the cookie) stops working now, not in 8 hours.
                user.SecurityStamp = StaffUser.NewStamp();
                await db.SaveChangesAsync();
                await audit.WriteForUserAsync(user, AuditActions.SignOut, AuditStatus.Success);
            }
        }

        http.Response.Cookies.Delete(SessionCookie.Name, SessionCookie.Options(env, null));
        return Results.NoContent();
    }

    private static async Task<IResult> Me(ClaimsPrincipal principal, BackOfficeDbContext db)
    {
        var id = Guid.Parse(principal.FindFirst(StaffClaims.Subject)!.Value);
        var user = await db.StaffUsers.AsNoTracking().SingleAsync(u => u.Id == id);
        var roleName = user.RoleDefinitionId is { } roleId
            ? await db.StaffRoles.AsNoTracking().Where(r => r.Id == roleId).Select(r => r.Name).FirstOrDefaultAsync()
            : null;
        return Results.Ok(MeResponse.From(user, roleName));
    }

    /// <summary>
    /// The signed-in person changes their own password (required after a temporary one). A wrong current password
    /// counts as a failed sign-in. The new stamp ends every other session; this one gets a fresh cookie.
    /// </summary>
    private static async Task<IResult> ChangePassword(ChangePasswordRequest request, ClaimsPrincipal principal,
        HttpContext http, BackOfficeDbContext db, IPasswordHasher<StaffUser> hasher, TokenFactory tokens, AuditLog audit,
        TimeProvider clock, IHostEnvironment env)
    {
        var id = Guid.Parse(principal.FindFirst(StaffClaims.Subject)!.Value);
        var user = await db.StaffUsers.SingleAsync(u => u.Id == id);
        var now = clock.GetUtcNow().UtcDateTime;
        if (IsLocked(user, now)) return Problem(StatusCodes.Status423Locked, LockedMessage);

        var current = request.CurrentPassword ?? "";
        if (hasher.VerifyHashedPassword(user, user.PasswordHash, current) == PasswordVerificationResult.Failed)
        {
            user.FailedSignIns++;
            if (user.FailedSignIns >= MaxFailedSignIns)
            {
                user.FailedSignIns = 0;
                user.LockedUntilUtc = now.Add(LockoutPeriod);
                user.SecurityStamp = StaffUser.NewStamp(); // ends this session too
                await db.SaveChangesAsync();
                await audit.WriteForUserAsync(user, AuditActions.PasswordChange, AuditStatus.Locked,
                    $"Wrong current password. Locked for 15 minutes after {MaxFailedSignIns} failed tries.");
                http.Response.Cookies.Delete(SessionCookie.Name, SessionCookie.Options(env, null));
                return Problem(StatusCodes.Status423Locked, LockedMessage);
            }
            await db.SaveChangesAsync();
            await audit.WriteForUserAsync(user, AuditActions.PasswordChange, AuditStatus.Failure, "Wrong current password.");
            return Problem(StatusCodes.Status400BadRequest, WrongCurrentPasswordMessage);
        }

        var next = request.NewPassword ?? "";
        if (PasswordRules.Check(next) is { } rule) return Problem(StatusCodes.Status400BadRequest, rule);
        if (next == current) return Problem(StatusCodes.Status400BadRequest, SamePasswordMessage);

        var wasTemporary = user.MustChangePassword;
        user.PasswordHash = hasher.HashPassword(user, next);
        user.MustChangePassword = false;
        user.TemporaryPasswordExpiresUtc = null;
        user.FailedSignIns = 0;
        user.SecurityStamp = StaffUser.NewStamp();
        await db.SaveChangesAsync();

        var (token, expires) = tokens.CreateSession(user);
        http.Response.Cookies.Append(SessionCookie.Name, token, SessionCookie.Options(env, expires));
        await audit.WriteForUserAsync(user, AuditActions.PasswordChange, AuditStatus.Success,
            (wasTemporary ? "Temporary password replaced." : "Password changed.") + " Other sessions were ended.");
        return Results.Ok(MeResponse.From(user));
    }

    private static async Task<IResult> CompleteSignIn(StaffUser user, HttpContext http, BackOfficeDbContext db,
        TokenFactory tokens, AuditLog audit, DateTime now, IHostEnvironment env)
    {
        user.FailedSignIns = 0;
        user.LockedUntilUtc = null;
        user.LastSignInUtc = now;
        await db.SaveChangesAsync();

        var (token, expires) = tokens.CreateSession(user);
        http.Response.Cookies.Append(SessionCookie.Name, token, SessionCookie.Options(env, expires));
        await audit.WriteForUserAsync(user, AuditActions.SignIn, AuditStatus.Success,
            user.MustChangePassword ? "Signed in with MFA. New password needed next." : "Signed in with MFA.");
        return Results.Ok(MeResponse.From(user));
    }

    private static async Task<(StaffUser? User, IResult? Error)> LoadFromTicket(string? mfaToken, string step,
        BackOfficeDbContext db, MfaTokenService mfaTokens, TimeProvider clock)
    {
        var ticket = mfaTokens.Read(mfaToken);
        if (ticket is null || ticket.Step != step)
            return (null, Problem(StatusCodes.Status401Unauthorized, ExpiredMessage));

        var user = await db.StaffUsers.FindAsync(ticket.UserId);
        // A different last-code step means a code was accepted since the token was made: it has been used.
        if (user is null || !user.IsActive || user.SecurityStamp != ticket.Stamp ||
            (user.LastTotpStep ?? -1) != ticket.LastTotpStep)
            return (null, Problem(StatusCodes.Status401Unauthorized, ExpiredMessage));

        // The MFA state must still match the step the token was made for (an Admin may have reset it meanwhile).
        var stepStillValid = step == MfaSteps.Verify
            ? user.MfaEnabled && user.MfaSecret is not null
            : !user.MfaEnabled;
        if (!stepStillValid) return (null, Problem(StatusCodes.Status401Unauthorized, ExpiredMessage));

        if (IsLocked(user, clock.GetUtcNow().UtcDateTime))
            return (null, Problem(StatusCodes.Status423Locked, LockedMessage));

        return (user, null);
    }

    private static async Task<IResult> RecordFailure(StaffUser user, BackOfficeDbContext db, AuditLog audit,
        DateTime now, string action, string detail, string message)
    {
        user.FailedSignIns++;
        if (user.FailedSignIns >= MaxFailedSignIns)
        {
            user.FailedSignIns = 0;
            user.LockedUntilUtc = now.Add(LockoutPeriod);
            await db.SaveChangesAsync();
            await audit.WriteForUserAsync(user, action, AuditStatus.Locked,
                $"{detail} Locked for 15 minutes after {MaxFailedSignIns} failed tries.");
            return Problem(StatusCodes.Status423Locked, LockedMessage);
        }

        await db.SaveChangesAsync();
        await audit.WriteForUserAsync(user, action, AuditStatus.Failure, detail);
        return Problem(StatusCodes.Status401Unauthorized, message);
    }

    private static bool IsLocked(StaffUser user, DateTime now) => user.LockedUntilUtc is { } until && until > now;

    internal static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);
}
