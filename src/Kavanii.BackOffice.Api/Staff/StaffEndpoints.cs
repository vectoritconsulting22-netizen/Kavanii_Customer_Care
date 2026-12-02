using System.Security.Claims;
using System.Security.Cryptography;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Staff;

/// <summary><paramref name="Role"/> is the main responsibility; <paramref name="RoleName"/> the role they were given.</summary>
public sealed record StaffDto(Guid Id, string Email, string Name, string Role, bool IsActive, bool MfaEnabled,
    DateTime? LockedUntilUtc, DateTime CreatedUtc, DateTime? LastSignInUtc, bool MustChangePassword,
    DateTime? TemporaryPasswordExpiresUtc, Guid? RoleId, string RoleName, string[] Access, int PermissionCount)
{
    public static StaffDto From(StaffUser u, string? roleName = null) => new(u.Id, u.Email, u.Name, u.Role.ToString(),
        u.IsActive, u.MfaEnabled, u.LockedUntilUtc, u.CreatedUtc, u.LastSignInUtc, u.MustChangePassword,
        u.TemporaryPasswordExpiresUtc, u.RoleDefinitionId,
        roleName ?? StaffRoleDefinition.Seed.FirstOrDefault(d => d.Id == u.RoleDefinitionId)?.Name ?? u.Role.ToString(),
        StaffAccess.Of(u).Select(r => r.ToString()).ToArray(), Perms.Decode(u.Permissions).Length);
}

public sealed record ResetPasswordResponse(StaffDto Staff, string TemporaryPassword);

/// <summary>Give either <paramref name="RoleId"/> (any role) or <paramref name="Role"/> (a built-in one by responsibility).</summary>
public sealed record CreateStaffRequest(string? Email, string? Name, string? Role, Guid? RoleId = null);

public sealed record CreateStaffResponse(StaffDto Staff, string TemporaryPassword);

public sealed record UpdateStaffRequest(string? Name, string? Role, bool? IsActive, Guid? RoleId = null);

public static class StaffEndpoints
{
    public static void MapStaffEndpoints(this IEndpointRouteBuilder app)
    {
        var staff = app.MapGroup("/api/staff").WithTags("Staff");

        staff.MapGet("/", async (BackOfficeDbContext db) =>
        {
            var users = await db.StaffUsers.AsNoTracking().OrderBy(u => u.Name).ToListAsync();
            var names = await RoleNamesAsync(db);
            return Results.Ok(users.Select(u => StaffDto.From(u, NameOf(names, u))));
        }).RequireAuthorization(Perms.Policy(Perms.StaffView));

        staff.MapPost("/", Create).RequireAuthorization(Perms.Policy(Perms.StaffCreate));
        staff.MapPut("/{id:guid}", Update).RequireAuthorization(Perms.Policy(Perms.StaffEdit));
        staff.MapPost("/{id:guid}/reset-mfa", ResetMfa).RequireAuthorization(Perms.Policy(Perms.StaffEdit));
        staff.MapPost("/{id:guid}/reset-password", ResetPassword).RequireAuthorization(Perms.Policy(Perms.StaffEdit));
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
        var errors = Validate(request.Email, request.Name, request.RoleId is null ? request.Role : nameof(StaffRole.Support),
            out var email, out var name, out var role);
        if (errors is not null) return errors;
        var (definition, roleError) = await ResolveRoleAsync(db, actor, request.RoleId, request.Role);
        if (roleError is not null) return roleError;

        if (await db.StaffUsers.AnyAsync(u => u.Email == email))
            return Problem(StatusCodes.Status409Conflict, "Someone with that email is already a staff member.");

        var user = NewStaff(email, name, role, clock);
        user.RoleDefinitionId = definition!.Id;
        user.Access = definition.Access;
        user.Permissions = definition.Permissions;
        var temporaryPassword = IssueTemporaryPassword(user, hasher, clock);
        db.StaffUsers.Add(user);
        await db.SaveChangesAsync();

        await audit.WriteStaffAsync(actor, AuditActions.StaffCreate, user.Email, AuditStatus.Success,
            $"Added {user.Name} as {definition.Name}. Temporary password issued (works for 72 hours); MFA set-up and a new " +
            "password required at first sign-in.");

        return Results.Created($"/api/staff/{user.Id}",
            new CreateStaffResponse(StaffDto.From(user, definition.Name), temporaryPassword));
    }

    private static async Task<IResult> Update(Guid id, UpdateStaffRequest request, ClaimsPrincipal actor,
        BackOfficeDbContext db, AuditLog audit)
    {
        var user = await db.StaffUsers.FindAsync(id);
        if (user is null) return Problem(StatusCodes.Status404NotFound, "That staff member wasn't found.");

        var name = request.Name?.Trim();
        if (name is not null && (name.Length == 0 || name.Length > 200))
            return Problem(StatusCodes.Status400BadRequest, "Enter a name (up to 200 characters).");

        StaffRoleDefinition? definition = null;
        if (request.RoleId is not null || request.Role is not null)
        {
            var (found, roleError) = await ResolveRoleAsync(db, actor, request.RoleId, request.Role);
            if (roleError is not null) return roleError;
            definition = found;
        }

        var oldAccess = Perms.Decode(user.Permissions);
        var newAccess = definition is null ? oldAccess : Perms.Decode(definition.Permissions);
        var newActive = request.IsActive ?? user.IsActive;
        // Admin and Platform Owner both run staff; there must always be one of them left.
        var losingAdmin = StaffRoleEndpoints.RunsStaff(oldAccess) && user.IsActive &&
                          (!StaffRoleEndpoints.RunsStaff(newAccess) || !newActive);
        if (losingAdmin && !await StaffRoleEndpoints.OtherActiveAdminAsync(db, [user.Id], default))
            return Problem(StatusCodes.Status409Conflict,
                "Someone active must always be able to manage staff and roles. Give that to someone else first.");

        var names = await RoleNamesAsync(db);
        var changes = new List<string>();
        if (name is not null && name != user.Name) { changes.Add($"name \"{user.Name}\" to \"{name}\""); user.Name = name; }
        if (definition is not null && definition.Id != user.RoleDefinitionId)
        {
            changes.Add($"role {NameOf(names, user)} to {definition.Name}");
            user.RoleDefinitionId = definition.Id;
            user.Access = definition.Access;
            user.Permissions = definition.Permissions;
        }

        if (newActive != user.IsActive)
        {
            changes.Add(newActive ? "made active" : "made inactive");
            user.IsActive = newActive;
        }

        if (changes.Count == 0) return Results.Ok(StaffDto.From(user, NameOf(names, user)));

        // A role or active change ends the person's current sessions so the change takes effect straight away.
        if (changes.Any(c => c.StartsWith("role") || c.StartsWith("made")))
            user.SecurityStamp = StaffUser.NewStamp();

        await db.SaveChangesAsync();
        await audit.WriteStaffAsync(actor, AuditActions.StaffUpdate, user.Email, AuditStatus.Success,
            "Changed " + string.Join("; ", changes) + ".");
        return Results.Ok(StaffDto.From(user, NameOf(names, user)));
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

    /// <summary>The role being given: by id (any role) or by responsibility name (that built-in role).</summary>
    private static async Task<(StaffRoleDefinition? Role, IResult? Error)> ResolveRoleAsync(BackOfficeDbContext db,
        ClaimsPrincipal actor, Guid? roleId, string? roleName)
    {
        Guid id;
        if (roleId is { } given) id = given;
        else if (TryParseRole(roleName, out var builtIn)) id = StaffRoleDefinition.BuiltInId(builtIn);
        else return (null, Problem(StatusCodes.Status400BadRequest, "Choose a role."));

        var role = await db.StaffRoles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);
        if (role is null) return (null, Problem(StatusCodes.Status400BadRequest, "That role wasn't found. Choose another."));
        // A role an Admin defined can only be handed out by someone who holds everything in it.
        if (!role.IsBuiltIn && Perms.Decode(role.Permissions).Where(p => !Perms.Can(actor, p)).ToList() is { Count: > 0 } missing)
            return (null, Problem(StatusCodes.Status403Forbidden,
                $"You can only give a role whose permissions you have yourself. You don't have: {string.Join(", ", missing.Select(Perms.Label))}."));
        return (role, null);
    }

    private static async Task<Dictionary<Guid, string>> RoleNamesAsync(BackOfficeDbContext db) =>
        await db.StaffRoles.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name);

    private static string NameOf(Dictionary<Guid, string> names, StaffUser u) =>
        u.RoleDefinitionId is { } id && names.TryGetValue(id, out var n) ? n : u.Role.ToString();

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
            return Problem(StatusCodes.Status400BadRequest, "Choose a role: Admin, PlatformOwner, Billing, Support, Sales, Technical or Marketing.");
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
