using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Staff;

public sealed record PermissionFeatureDto(string Key, string Name, string Description, string[] Actions);

public sealed record PermissionAreaDto(string Key, string Name, string Description, string Icon, PermissionFeatureDto[] Features);

/// <summary>The catalogue, what each permission needs, and which ones standard Admin roles always keep.</summary>
public sealed record PermissionCatalogueDto(PermissionAreaDto[] Areas, IReadOnlyDictionary<string, string[]> Needs,
    string[] Locked, int Total);

/// <summary>
/// <paramref name="Locked"/>: permissions this role can't lose. <paramref name="Modified"/>: a standard role whose
/// permissions differ from standard.
/// </summary>
public sealed record StaffRoleDto(Guid Id, string Name, string Description, bool IsBuiltIn, string[] Permissions,
    int Members, int ActiveMembers, int AreasUsed, int AreasTotal, string AccessLevel, DateTime UpdatedUtc,
    bool Modified, string[] Locked);

public sealed record StaffRolesResponse(PermissionCatalogueDto Catalogue, StaffRoleDto[] Roles);

public sealed record RoleMemberDto(Guid Id, string Name, string Email, bool IsActive, DateTime? LastSignInUtc);

public sealed record StaffRoleDetailDto(StaffRoleDto Role, RoleMemberDto[] Members);

public sealed record RoleHistoryDto(DateTime OccurredUtc, string? ActorName, string Action, string? Detail);

public sealed record CreateStaffRoleRequest(string? Name, string? Description, Guid? CopyFromId, string[]? Permissions);

public sealed record UpdateStaffRoleRequest(string? Name, string? Description);

public sealed record RolePermissionsRequest(string[]? Permissions);

/// <summary><paramref name="AlsoTurnedOn"/>: permissions added because something that was turned on needs them.</summary>
public sealed record RolePermissionsResponse(StaffRoleDto Role, string[] AlsoTurnedOn);

/// <summary>Roles and Permissions: define roles and choose exactly what each one can do.</summary>
public static class StaffRoleEndpoints
{
    public static readonly PermissionCatalogueDto Catalogue = new(
        Perms.Catalogue.Select(a => new PermissionAreaDto(a.Key, a.Name, a.Description, a.Icon,
            a.Features.Select(f => new PermissionFeatureDto(f.Key, f.Name, f.Description, f.Actions)).ToArray())).ToArray(),
        Perms.Needs, Perms.Locked, Perms.All.Count);

    public static void MapStaffRoleEndpoints(this IEndpointRouteBuilder app)
    {
        var roles = app.MapGroup("/api/staff/roles").WithTags("Staff");
        roles.MapGet("/", List).RequireAuthorization(Perms.Policy(Perms.RolesView));
        roles.MapGet("/{id:guid}", Detail).RequireAuthorization(Perms.Policy(Perms.RolesView));
        roles.MapGet("/{id:guid}/history", History).RequireAuthorization(Perms.Policy(Perms.RolesView));
        roles.MapPost("/", Create).RequireAuthorization(Perms.Policy(Perms.RolesCreate));
        roles.MapPut("/{id:guid}", Update).RequireAuthorization(Perms.Policy(Perms.RolesEdit));
        roles.MapPut("/{id:guid}/permissions", SetPermissions).RequireAuthorization(Perms.Policy(Perms.RolesEdit));
        roles.MapPost("/{id:guid}/reset", Reset).RequireAuthorization(Perms.Policy(Perms.RolesEdit));
        roles.MapDelete("/{id:guid}", Delete).RequireAuthorization(Perms.Policy(Perms.RolesDelete));
    }

    // ---------- Reads ----------

    private static async Task<IResult> List(BackOfficeDbContext db, CancellationToken ct) =>
        Results.Ok(new StaffRolesResponse(Catalogue, await RoleDtosAsync(db, ct)));

    internal static async Task<StaffRoleDto[]> RoleDtosAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var defs = await db.StaffRoles.AsNoTracking().ToListAsync(ct);
        var counts = await MemberCountsAsync(db, ct);
        var order = StaffRoleDefinition.Seed.Select(s => s.Id).ToList();
        return defs
            .OrderByDescending(d => d.IsBuiltIn)
            .ThenBy(d => d.IsBuiltIn ? order.IndexOf(d.Id) : 0)
            .ThenBy(d => d.Name)
            .Select(d => Dto(d, counts.GetValueOrDefault(d.Id)))
            .ToArray();
    }

    private static async Task<Dictionary<Guid, (int All, int Active)>> MemberCountsAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var rows = await db.StaffUsers.AsNoTracking().Where(u => u.RoleDefinitionId != null)
            .GroupBy(u => u.RoleDefinitionId!.Value)
            .Select(g => new { g.Key, All = g.Count(), Active = g.Count(u => u.IsActive) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.Key, r => (r.All, r.Active));
    }

    internal static StaffRoleDto Dto(StaffRoleDefinition d, (int All, int Active) members)
    {
        var held = Perms.Decode(d.Permissions);
        var areas = Perms.Catalogue.Count(a => a.Features.Any(f => held.Any(p => Perms.FeatureOf(p) == f.Key)));
        return new StaffRoleDto(d.Id, d.Name, d.Description, d.IsBuiltIn, held, members.All, members.Active, areas,
            Perms.Catalogue.Length, Perms.AccessLevel(held.Length), d.UpdatedUtc,
            d.IsBuiltIn && Standard(d) is { } standard && !standard.SequenceEqual(held), LockedFor(d));
    }

    private static async Task<IResult> Detail(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        var d = await db.StaffRoles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (d is null) return RoleNotFound();
        var members = await db.StaffUsers.AsNoTracking().Where(u => u.RoleDefinitionId == id).OrderBy(u => u.Name)
            .Select(u => new RoleMemberDto(u.Id, u.Name, u.Email, u.IsActive, u.LastSignInUtc)).ToArrayAsync(ct);
        return Results.Ok(new StaffRoleDetailDto(Dto(d, (members.Length, members.Count(m => m.IsActive))), members));
    }

    private static async Task<IResult> History(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.StaffRoles.AnyAsync(r => r.Id == id, ct)) return RoleNotFound();
        var target = HistoryTarget(id);
        var rows = await db.AuditEvents.AsNoTracking().Where(e => e.Target == target)
            .OrderByDescending(e => e.OccurredUtc).Take(100)
            .Select(e => new RoleHistoryDto(e.OccurredUtc, e.ActorName, e.Action, e.Detail)).ToListAsync(ct);
        return Results.Ok(new { items = rows });
    }

    // ---------- Changes ----------

    private static async Task<IResult> Create(CreateStaffRoleRequest? request, ClaimsPrincipal actor, BackOfficeDbContext db,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var invalid = ValidateText(request?.Name, request?.Description, out var name, out var description);
        if (invalid is not null) return invalid;
        if (await NameTakenAsync(db, name, null, ct)) return Problem(StatusCodes.Status409Conflict, "There's already a role with that name.");

        string[] start = [];
        string from = "blank";
        if (request?.CopyFromId is { } copyId)
        {
            var source = await db.StaffRoles.AsNoTracking().FirstOrDefaultAsync(r => r.Id == copyId, ct);
            if (source is null) return Problem(StatusCodes.Status400BadRequest, "The role to copy wasn't found.");
            start = Perms.Decode(source.Permissions);
            from = $"a copy of {source.Name}";
        }
        else if (request?.Permissions is { } given)
        {
            if (given.FirstOrDefault(k => !Perms.IsKnown(k)) is { } unknown)
                return Problem(StatusCodes.Status400BadRequest, $"\"{unknown}\" isn't a permission.");
            start = given;
        }

        var permissions = Perms.Closure(start);
        if (Escalation(actor, [], permissions) is { } denied) return denied;

        var now = clock.GetUtcNow().UtcDateTime;
        var role = new StaffRoleDefinition
        {
            Name = name,
            Description = description,
            Permissions = Perms.Encode(permissions),
            Access = StaffAccess.Encode(Perms.Responsibilities(permissions)),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        db.StaffRoles.Add(role);
        await db.SaveChangesAsync(ct);
        await WriteHistoryAsync(audit, actor, AuditActions.RoleCreate, role,
            $"Created {role.Name} from {from} with {permissions.Length} permissions.");
        return Results.Created($"/api/staff/roles/{role.Id}", Dto(role, (0, 0)));
    }

    private static async Task<IResult> Update(Guid id, UpdateStaffRoleRequest? request, ClaimsPrincipal actor,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var role = await db.StaffRoles.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return RoleNotFound();
        var invalid = ValidateText(request?.Name, request?.Description, out var name, out var description);
        if (invalid is not null) return invalid;
        if (await NameTakenAsync(db, name, id, ct)) return Problem(StatusCodes.Status409Conflict, "There's already a role with that name.");

        var changes = new List<string>();
        if (name != role.Name) changes.Add($"name \"{role.Name}\" to \"{name}\"");
        if (description != role.Description) changes.Add("description");
        if (changes.Count > 0)
        {
            role.Name = name;
            role.Description = description;
            role.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await WriteHistoryAsync(audit, actor, AuditActions.RoleUpdate, role, "Changed " + string.Join("; ", changes) + ".");
        }

        return Results.Ok(Dto(role, (await MemberCountsAsync(db, ct)).GetValueOrDefault(id)));
    }

    private static async Task<IResult> SetPermissions(Guid id, RolePermissionsRequest? request, ClaimsPrincipal actor,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var role = await db.StaffRoles.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return RoleNotFound();
        var asked = request?.Permissions ?? [];
        if (asked.FirstOrDefault(k => !Perms.IsKnown(k)) is { } unknown)
            return Problem(StatusCodes.Status400BadRequest, $"\"{unknown}\" isn't a permission.");
        return await ApplyAsync(role, Perms.Closure(asked), asked, actor, db, audit, clock, "Changed permissions", ct);
    }

    private static async Task<IResult> Reset(Guid id, ClaimsPrincipal actor, BackOfficeDbContext db, AuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        var role = await db.StaffRoles.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return RoleNotFound();
        if (Standard(role) is not { } standard)
            return Problem(StatusCodes.Status400BadRequest, "Only a standard role can be reset to standard.");
        return await ApplyAsync(role, standard, standard, actor, db, audit, clock, "Reset to standard", ct);
    }

    private static async Task<IResult> ApplyAsync(StaffRoleDefinition role, string[] next, string[] asked,
        ClaimsPrincipal actor, BackOfficeDbContext db, AuditLog audit, TimeProvider clock, string what, CancellationToken ct)
    {
        var before = Perms.Decode(role.Permissions);
        var missingLocked = LockedFor(role).Where(k => !next.Contains(k)).ToList();
        if (missingLocked.Count > 0)
            return Problem(StatusCodes.Status400BadRequest,
                $"{role.Name} always keeps {string.Join(", ", missingLocked.Select(Perms.Label))}, so nobody is locked out.");
        if (Escalation(actor, before, next) is { } denied) return denied;

        var holders = await db.StaffUsers.Where(u => u.RoleDefinitionId == role.Id).ToListAsync(ct);
        if (RunsStaff(before) && !RunsStaff(next) && holders.Any(h => h.IsActive) &&
            !await OtherActiveAdminAsync(db, holders.Select(h => h.Id).ToList(), ct))
            return Problem(StatusCodes.Status409Conflict,
                "Someone active must always be able to manage staff and roles. Give that to another role first.");

        var turnedOn = next.Except(before).ToArray();
        var turnedOff = before.Except(next).ToArray();
        var alsoOn = Perms.Order(next.Except(asked).Except(before));
        if (turnedOn.Length > 0 || turnedOff.Length > 0)
        {
            role.Permissions = Perms.Encode(next);
            if (!role.IsBuiltIn) role.Access = StaffAccess.Encode(Perms.Responsibilities(next));
            role.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            // Takes effect on everyone's next request: permissions are read live, so nobody needs to sign in again.
            foreach (var h in holders)
            {
                h.Permissions = role.Permissions;
                h.Access = role.Access;
            }

            await db.SaveChangesAsync(ct);
            var detail = $"{what}." +
                         (turnedOn.Length > 0 ? $" Turned on: {string.Join(", ", turnedOn.Select(Perms.Label))}." : "") +
                         (turnedOff.Length > 0 ? $" Turned off: {string.Join(", ", turnedOff.Select(Perms.Label))}." : "") +
                         (holders.Count > 0 ? $" Applies to {holders.Count} {(holders.Count == 1 ? "person" : "people")}." : "");
            await WriteHistoryAsync(audit, actor, AuditActions.RoleUpdate, role, detail);
        }

        return Results.Ok(new RolePermissionsResponse(Dto(role, (holders.Count, holders.Count(h => h.IsActive))), alsoOn));
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal actor, BackOfficeDbContext db, AuditLog audit,
        CancellationToken ct)
    {
        var role = await db.StaffRoles.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (role is null) return RoleNotFound();
        if (role.IsBuiltIn) return Problem(StatusCodes.Status400BadRequest, "Standard roles can't be removed. You can reset them instead.");
        var members = await db.StaffUsers.CountAsync(u => u.RoleDefinitionId == id, ct);
        if (members > 0)
            return Problem(StatusCodes.Status409Conflict,
                $"{members} staff {(members == 1 ? "member has" : "members have")} this role. Give them another role first.");

        db.StaffRoles.Remove(role);
        await db.SaveChangesAsync(ct);
        await WriteHistoryAsync(audit, actor, AuditActions.RoleDelete, role, $"Removed the role {role.Name}.");
        return Results.NoContent();
    }

    // ---------- Rules ----------

    /// <summary>The standard permissions of a built-in role, or null for a role an Admin defined.</summary>
    internal static string[]? Standard(StaffRoleDefinition role) =>
        role.IsBuiltIn && StaffAccess.Decode(role.Access) is [var only] ? Perms.Defaults(only) : null;

    /// <summary>The standard Admin and Platform owner roles always keep staff and role management.</summary>
    internal static string[] LockedFor(StaffRoleDefinition role) =>
        role.IsBuiltIn && StaffAccess.Decode(role.Access) is [StaffRole.Admin or StaffRole.PlatformOwner] ? Perms.Locked : [];

    /// <summary>Nobody can give a role a permission they don't hold themselves (for example prices, or approving own work).</summary>
    private static IResult? Escalation(ClaimsPrincipal actor, IEnumerable<string> before, IEnumerable<string> next)
    {
        var added = next.Except(before).Where(p => !Perms.Can(actor, p)).ToList();
        return added.Count == 0
            ? null
            : Problem(StatusCodes.Status403Forbidden,
                $"You can only give permissions you have yourself. You don't have: {string.Join(", ", added.Select(Perms.Label))}.");
    }

    internal static bool RunsStaff(IEnumerable<string> permissions)
    {
        var set = permissions.ToHashSet();
        return set.Contains(Perms.StaffEdit) && set.Contains(Perms.RolesEdit);
    }

    /// <summary>Someone other than <paramref name="except"/> who is active and can manage staff and roles.</summary>
    internal static Task<bool> OtherActiveAdminAsync(BackOfficeDbContext db, IReadOnlyCollection<Guid> except, CancellationToken ct) =>
        db.StaffUsers.Where(Perms.Any(Perms.StaffEdit)).Where(Perms.Any(Perms.RolesEdit))
            .AnyAsync(u => u.IsActive && !except.Contains(u.Id), ct);

    private static IResult? ValidateText(string? nameIn, string? descriptionIn, out string name, out string description)
    {
        name = (nameIn ?? "").Trim();
        description = (descriptionIn ?? "").Trim();
        if (name.Length is 0 or > StaffRoleDefinition.NameMax)
            return Problem(StatusCodes.Status400BadRequest, $"Give the role a name (up to {StaffRoleDefinition.NameMax} characters).");
        if (description.Length > StaffRoleDefinition.DescriptionMax)
            return Problem(StatusCodes.Status400BadRequest, $"Keep the description to {StaffRoleDefinition.DescriptionMax} characters.");
        return null;
    }

    private static Task<bool> NameTakenAsync(BackOfficeDbContext db, string name, Guid? except, CancellationToken ct)
    {
        var lower = name.ToLower();
        return db.StaffRoles.AnyAsync(r => r.Name.ToLower() == lower && r.Id != except, ct);
    }

    internal static string HistoryTarget(Guid roleId) => $"role:{roleId}";

    private static Task WriteHistoryAsync(AuditLog audit, ClaimsPrincipal actor, string action, StaffRoleDefinition role,
        string detail) =>
        audit.WriteStaffAsync(actor, action, HistoryTarget(role.Id), AuditStatus.Success,
            detail.Length > 990 ? detail[..987] + "..." : detail);

    private static IResult RoleNotFound() => Problem(StatusCodes.Status404NotFound, "That role wasn't found.");

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);
}
