using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Staff;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Cli;

/// <summary>
/// Creates the first Admin from settings, for hosts where nobody can run <c>create-staff</c> against the database (such as
/// Vercel, whose database password is secret). Set Bootstrap:AdminEmail and Bootstrap:AdminPassword (and optionally
/// Bootstrap:AdminName). It does anything only while there are no staff at all, so once someone exists the settings are
/// ignored and should be removed. The password is temporary: it works for 72 hours and must be changed after the first
/// sign-in (after MFA set-up), so the value left in the host's settings stops working.
/// </summary>
public static class FirstAdminBootstrap
{
    public const string EmailKey = "Bootstrap:AdminEmail";
    public const string PasswordKey = "Bootstrap:AdminPassword";
    public const string NameKey = "Bootstrap:AdminName";

    /// <summary>What happened, for the startup log. Null when the settings aren't given.</summary>
    public static async Task<string?> RunAsync(IServiceProvider services, IConfiguration configuration,
        CancellationToken ct = default)
    {
        var email = configuration[EmailKey];
        var password = configuration[PasswordKey];
        if (string.IsNullOrWhiteSpace(email) && string.IsNullOrWhiteSpace(password)) return null;
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            return $"Set both {EmailKey} and {PasswordKey} to create the first Admin. Nothing changed.";
        if (password.Length < PasswordRules.MinimumLength)
            return $"{PasswordKey} must be at least {PasswordRules.MinimumLength} characters. Nothing changed.";

        var name = string.IsNullOrWhiteSpace(configuration[NameKey]) ? "Administrator" : configuration[NameKey];
        if (StaffEndpoints.Validate(email, name, nameof(StaffRole.Admin), out var cleanEmail, out var cleanName,
                out var role) is not null)
            return $"{EmailKey} or {NameKey} isn't valid. Nothing changed.";

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        if (await db.StaffUsers.AnyAsync(ct))
            return $"Staff already exist, so {EmailKey} and {PasswordKey} are ignored. Remove them from the settings.";

        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var user = StaffEndpoints.NewStaff(cleanEmail, cleanName, role, clock);
        user.PasswordHash = hasher.HashPassword(user, password);
        user.MustChangePassword = true;
        user.TemporaryPasswordExpiresUtc = clock.GetUtcNow().UtcDateTime.Add(PasswordRules.TemporaryLifetime);
        db.StaffUsers.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another instance starting at the same moment created them first (the email is unique).
            return $"The first Admin was created by another instance. Remove {EmailKey} and {PasswordKey} from the settings.";
        }

        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
        await audit.WriteAsync(AuditActorTypes.System, "bootstrap", "Startup settings", AuditActions.StaffCreate,
            user.Email, AuditStatus.Success,
            $"Added {user.Name} as the first Admin from {EmailKey}. MFA set-up and a new password required.");
        return $"Created the first Admin, {user.Email}. They set up MFA and choose a new password at first sign-in; " +
               $"remove {EmailKey} and {PasswordKey} from the settings.";
    }
}
