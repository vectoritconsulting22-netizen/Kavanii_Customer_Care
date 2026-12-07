using System.Security.Claims;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Audit;

public static class AuditActions
{
    public const string SignInPassword = "sign-in.password";
    public const string SignInMfa = "sign-in.mfa";
    public const string SignIn = "sign-in";
    public const string SignOut = "sign-out";
    public const string MfaEnrolStart = "mfa.enrol.start";
    public const string MfaEnrol = "mfa.enrol";
    public const string MfaReset = "mfa.reset";
    public const string PasswordChange = "password.change";
    public const string PasswordReset = "password.reset";
    public const string StaffCreate = "staff.create";
    public const string StaffUpdate = "staff.update";
    public const string RoleCreate = "role.create";
    public const string RoleUpdate = "role.update";
    public const string RoleDelete = "role.delete";
    public const string ServiceToken = "service.token";
    public const string ServiceCall = "service.call";
}

public static class AuditStatus
{
    public const string Success = "success";
    public const string Failure = "failure";
    public const string Locked = "locked";
}

/// <summary>
/// Writes audit rows. Callers pass only safe values: never passwords, codes, secrets, tokens or bodies.
/// Uses its own save so a row is written even if the caller has nothing else to save.
/// </summary>
public sealed class AuditLog(BackOfficeDbContext db, IHttpContextAccessor http, TimeProvider clock, ILogger<AuditLog> logger)
{
    public async Task WriteAsync(string actorType, string? actorId, string? actorName, string action, string? target,
        string status, string? detail = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            ActorType = actorType,
            ActorId = Cut(actorId, 128),
            ActorName = Cut(actorName, 200),
            Action = Cut(action, 64)!,
            Target = Cut(target, 512),
            Detail = Cut(detail, 1000),
            Ip = Cut(http.HttpContext?.Connection.RemoteIpAddress?.ToString(), 64),
            Status = Cut(status, 32)!,
            OccurredUtc = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync();
        // Seal it into the tamper-evident chain straight away. Never fails the action: the background loop seals any missed.
        try
        {
            await AuditChain.SealPendingAsync(db, clock.GetUtcNow().UtcDateTime, logger, CancellationToken.None);
        }
        catch (Exception e) when (e is DbUpdateException or InvalidOperationException)
        {
            logger.LogWarning("An audit row couldn't be sealed yet: {Error}", e.Message);
        }
    }

    /// <summary>Audit an action taken by the signed-in staff member.</summary>
    public Task WriteStaffAsync(ClaimsPrincipal user, string action, string? target, string status,
        string? detail = null) =>
        WriteAsync(AuditActorTypes.Staff, user.FindFirst(StaffClaims.Subject)?.Value,
            user.FindFirst(StaffClaims.Name)?.Value, action, target, status, detail);

    public Task WriteForUserAsync(StaffUser user, string action, string status, string? detail = null) =>
        WriteAsync(AuditActorTypes.Staff, user.Id.ToString(), user.Name, action, user.Email, status, detail);

    private static string? Cut(string? value, int max) =>
        value is null || value.Length <= max ? value : value[..max];
}
