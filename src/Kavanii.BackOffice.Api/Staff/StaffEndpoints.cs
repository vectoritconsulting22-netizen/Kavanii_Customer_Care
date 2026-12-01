using System.Security.Claims;
using System.Security.Cryptography;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Staff;

public sealed record StaffDto(Guid Id, string Email, string Name, string Role, bool IsActive, bool MfaEnabled,
    DateTime? LockedUntilUtc, DateTime CreatedUtc, DateTime? LastSignInUtc, bool MustChangePassword,
    DateTime? TemporaryPasswordExpiresUtc)
{
    public static StaffDto From(StaffUser u) => new(u.Id, u.Email, u.Name, u.Role.ToString(), u.IsActive,
        u.MfaEnabled, u.LockedUntilUtc, u.CreatedUtc, u.LastSignInUtc, u.MustChangePassword, u.TemporaryPasswordExpiresUtc);
}

public sealed record ResetPasswordResponse(StaffDto Staff, string TemporaryPassword);

public sealed record CreateStaffRequest(string? Email, string? Name, string? Role);

public sealed record CreateStaffResponse(StaffDto Staff, string TemporaryPassword);

public sealed record UpdateStaffRequest(string? Name, string? Role, bool? IsActive);

public static class StaffEndpoints
{
    public static void MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var staff = app.MapGroup("/api/staff").WithTags("Staff").RequireAuthorization(Policies.Admin);

        staff.MapGet("/", async (BackOfficeDbContext db) =>
        {
            var users = await db.StaffUsers.AsNoTracking().OrderBy(u => u.Name).ToListAsync();
            return Results.Ok(users.Select(StaffDto.From));
        });

        staff.MapPost("/", Create);
        staff.MapPut("/{id:guid}", Update);
        staff.MapPost("/{id:guid}/reset-mfa", ResetMfa);
        staff.MapPost("/{id:guid}/reset-password", ResetPassword);
    }

    /// <summary>A new temporary password: shown once, works for 72 hours, and must be changed after sign-in.</summary>
    internal static string IssueTemporaryPassword(StaffUser user, IPasswordHasher<StaffUser> hasher, TimeProvider clock)
    {
        var temporaryPassword = PasswordGenerator.Create();
        user.PasswordHash = hasher.HashPassword(user, temporaryPassword);
        user.MustChangePassword = true;
        user.TemporaryPasswordExpiresUtc = clock.GetUtcNow().UtcDateTime.Add(PasswordRules.TemporaryLifetime);
        return temporaryPassword;
    }

    private static async Task<IResult> Create(CreateStaffRequest request, ClaimsPrincipal actor,
        BackOfficeDbContext db, IPasswordHasher<StaffUser> hasher, AuditLog audit, TimeProvider clock)
    {
        var errors = Validate(request.Email, request.Name, request.Role, out var email, out var name, out var role);
        if (errors is not null) return errors;

        if (await db.StaffUsers.AnyAsync(u => u.Email == email))
            return Problem(StatusCodes.Status409Conflict, "Someone with that email is already a staff member.");

        var user = NewStaff(email, name, role, clock);
        var temporaryPassword = IssueTemporaryPassword(user, hasher, clock);
        db.StaffUsers.Add(user);
        await db.SaveChangesAsync();

        await audit.WriteStaffAsync(actor, AuditActions.StaffCreate, user.Email, AuditStatus.Success,
            $"Added {user.Name} as {user.Role}. Temporary password issued (works for 72 hours); MFA set-up and a new " +
            "password required at first sign-in.");

        return Results.Created($"/api/staff/{user.Id}", new CreateStaffResponse(StaffDto.From(user), temporaryPassword));
    }

    private static async Task<IResult> Update(Guid id, UpdateStaffRequest request, ClaimsPrincipal actor,
        BackOfficeDbContext db, AuditLog audit)
    {
        var user = await db.StaffUsers.FindAsync(id);
        if (user is null) return Problem(StatusCodes.Status404NotFound, "That staff member wasn't found.");

        var name = request.Name?.Trim();
        if (name is not null && (name.Length == 0 || name.Length > 200))
            return Problem(StatusCodes.Status400BadRequest, "Enter a name (up to 200 characters).");

        StaffRole? role = null;
        if (request.Role is not null)
        {
            if (!TryParseRole(request.Role, out var parsed))
                return Problem(StatusCodes.Status400BadRequest, "Choose a role: Admin, Platform Owner, Billing, Support, Sales or Technical.");
            role = parsed;
        }

        var newRole = role ?? user.Role;
        var newActive = request.IsActive ?? user.IsActive;
        // Admin and Platform Owner both run staff; there must always be one of them left.
        static bool RunsStaff(StaffRole r) => r is StaffRole.Admin or StaffRole.PlatformOwner;
        var losingAdmin = RunsStaff(user.Role) && user.IsActive && (!RunsStaff(newRole) || !newActive);
        if (losingAdmin && !await db.StaffUsers.AnyAsync(u =>
                u.Id != user.Id && u.IsActive && (u.Role == StaffRole.Admin || u.Role == StaffRole.PlatformOwner)))
            return Problem(StatusCodes.Status409Conflict,
                "There must always be at least one active Admin. Make someone else an Admin first.");

        var changes = new List<string>();
        if (name is not null && name != user.Name) { changes.Add($"name \"{user.Name}\" to \"{name}\""); user.Name = name; }
        if (newRole != user.Role) { changes.Add($"role {user.Role} to {newRole}"); user.Role = newRole; }
        if (newActive != user.IsActive)
        {
            changes.Add(newActive ? "made active" : "made inactive");
            user.IsActive = newActive;
        }

        if (changes.Count == 0) return Results.Ok(StaffDto.From(user));

        // A role or active change ends the person's current sessions so the change takes effect straight away.
        if (changes.Any(c => c.StartsWith("role") || c.StartsWith("made")))
            user.SecurityStamp = StaffUser.NewStamp();

        await db.SaveChangesAsync();
        await audit.WriteStaffAsync(actor, AuditActions.StaffUpdate, user.Email, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + ".");
        return Results.Ok(StaffDto.From(user));
    }

    private static async Task<IResult> ResetMfa(Guid id, ClaimsPrincipal actor, BackOfficeDbContext db, AuditLog audit)
    {
        var user = await db.StaffUsers.FindAsync(id);
        if (user is null) return Problem(StatusCodes.Status404NotFound, "That staff member wasn't found.");

        user.MfaSecret = null;
        user.MfaEnabled = false;
        user.LastTotpStep = null; // a new secret, so earlier steps mean nothing
        user.FailedSignIns = 0;
        user.LockedUntilUtc = null;
        user.SecurityStamp = StaffUser.NewStamp();
        await db.SaveChangesAsync();

        await audit.WriteStaffAsync(actor, AuditActions.MfaReset, user.Email, AuditStatus.Success,
            "MFA reset and account unlocked. They must set up MFA again at next sign-in. Their sessions were ended.");
        return Results.Ok(StaffDto.From(user));
    }

    /// <summary>For someone who forgot their password or whose temporary one expired. Ends their sessions.</summary>
    private static async Task<IResult> ResetPassword(Guid id, ClaimsPrincipal actor, BackOfficeDbContext db,
        IPasswordHasher<StaffUser> hasher, AuditLog audit, TimeProvider clock)
    {
        var user = await db.StaffUsers.FindAsync(id);
        if (user is null) return Problem(StatusCodes.Status404NotFound, "That staff member wasn't found.");

        var temporaryPassword = IssueTemporaryPassword(user, hasher, clock);
        user.FailedSignIns = 0;
        user.LockedUntilUtc = null;
        user.SecurityStamp = StaffUser.NewStamp();
        await db.SaveChangesAsync();

        await audit.WriteStaffAsync(actor, AuditActions.PasswordReset, user.Email, AuditStatus.Success,
            "New temporary password issued (works for 72 hours) and account unlocked. Their sessions were ended.");
        return Results.Ok(new ResetPasswordResponse(StaffDto.From(user), temporaryPassword));
    }

    internal static StaffUser NewStaff(string email, string name, StaffRole role, TimeProvider clock) => new()
    {
        Email = email,
        Name = name,
        Role = role,
        IsActive = true,
        MfaEnabled = false,
        CreatedUtc = clock.GetUtcNow().UtcDateTime,
    };

    internal static IResult? Validate(string? emailIn, string? nameIn, string? roleIn, out string email,
        out string name, out StaffRole role)
    {
        email = StaffUser.NormaliseEmail(emailIn);
        name = (nameIn ?? "").Trim();
        role = default;

        if (email.Length is < 3 or > 256 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@'))
            return Problem(StatusCodes.Status400BadRequest, "Enter a valid email address.");
        if (name.Length is 0 or > 200)
            return Problem(StatusCodes.Status400BadRequest, "Enter a name (up to 200 characters).");
        if (!TryParseRole(roleIn, out role))
            return Problem(StatusCodes.Status400BadRequest, "Choose a role: Admin, Platform Owner, Billing, Support, Sales or Technical.");
        return null;
    }

    internal static bool TryParseRole(string? value, out StaffRole role) =>
        Enum.TryParse(value, ignoreCase: true, out role) && Enum.IsDefined(role) &&
        !int.TryParse(value, out _);

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);
}

public static class PasswordGenerator
{
    // No look-alike characters (0/O, 1/l/I), so a password read aloud or copied by hand still works.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!@#$%*-_";

    public static string Create(int length = 20) =>
        new(RandomNumberGenerator.GetItems<char>(Alphabet, length));
}
