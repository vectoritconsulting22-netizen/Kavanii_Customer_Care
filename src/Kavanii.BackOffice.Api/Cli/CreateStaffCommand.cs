using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Staff;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Cli;

/// <summary>
/// <c>create-staff --email x --name "X" --role Admin</c>. The password comes from the BACKOFFICE_NEW_PASSWORD
/// environment variable so it never lands in shell history. Used to create the first Admin.
/// </summary>
public static class CreateStaffCommand
{
    public const string Name = "create-staff";
    public const string PasswordVariable = "BACKOFFICE_NEW_PASSWORD";
    public const int MinimumPasswordLength = Security.PasswordRules.MinimumLength;

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, string? password,
        TextWriter output, TextWriter error)
    {
        var options = ParseOptions(args);
        options.TryGetValue("email", out var email);
        options.TryGetValue("name", out var name);
        options.TryGetValue("role", out var role);

        if (string.IsNullOrEmpty(password) || password.Length < MinimumPasswordLength)
        {
            await error.WriteLineAsync(
                $"Set {PasswordVariable} to the new person's password (at least {MinimumPasswordLength} characters) and run again.");
            return 2;
        }

        var invalid = StaffEndpoints.Validate(email, name, role, out var cleanEmail, out var cleanName, out var cleanRole);
        if (invalid is not null)
        {
            await error.WriteLineAsync(
                "Usage: create-staff --email person@kavanii.com.au --name \"Full Name\" --role Admin|Billing|Support");
            return 2;
        }

        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
        var clock = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();

        if (await db.StaffUsers.AnyAsync(u => u.Email == cleanEmail))
        {
            await error.WriteLineAsync($"A staff member with the email {cleanEmail} already exists. Nothing changed.");
            return 1;
        }

        var user = StaffEndpoints.NewStaff(cleanEmail, cleanName, cleanRole, clock);
        user.PasswordHash = hasher.HashPassword(user, password);
        db.StaffUsers.Add(user);
        await db.SaveChangesAsync();
        await audit.WriteAsync(AuditActorTypes.System, "cli", "Command line", AuditActions.StaffCreate, user.Email,
            AuditStatus.Success, $"Added {user.Name} as {user.Role} from the command line. MFA set-up required.");

        await output.WriteLineAsync(
            $"Created {user.Name} <{user.Email}> as {user.Role}. They set up MFA the first time they sign in.");
        return 0;
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) continue;
            var key = args[i][2..];
            var eq = key.IndexOf('=');
            if (eq >= 0) result[key[..eq]] = key[(eq + 1)..];
            else if (i + 1 < args.Length) result[key] = args[++i];
        }
        return result;
    }
}
