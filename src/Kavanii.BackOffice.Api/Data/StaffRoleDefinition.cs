using System.Linq.Expressions;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Data;

/// <summary>
/// A role staff can be given, such as "Support team" or "Marketing team": a name, a short description and a set of
/// permissions (<see cref="Perms"/>), which is what every security check looks at. Built-in ("standard") roles can be
/// changed and reset to standard, but not removed; Admins can define their own.
/// </summary>
public sealed class StaffRoleDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    public string Description { get; set; } = "";

    /// <summary>
    /// The responsibilities this role amounts to, encoded with <see cref="StaffAccess.Encode"/>. Fixed for built-in
    /// roles; worked out from <see cref="Permissions"/> for roles Admins define. Not a security check.
    /// </summary>
    public string Access { get; set; } = "";

    /// <summary>What the role can do: permission keys encoded with <see cref="Perms.Encode"/>.</summary>
    public string Permissions { get; set; } = "";

    public bool IsBuiltIn { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public const int NameMax = 60;
    public const int DescriptionMax = 500;

    /// <summary>The built-in role for each access area. The ids are fixed so existing staff can be linked without a lookup.</summary>
    public static Guid BuiltInId(StaffRole role) => role switch
    {
        StaffRole.Admin => new("6b1c0f0e-0000-4000-8000-000000000001"),
        StaffRole.PlatformOwner => new("6b1c0f0e-0000-4000-8000-000000000002"),
        StaffRole.Billing => new("6b1c0f0e-0000-4000-8000-000000000003"),
        StaffRole.Support => new("6b1c0f0e-0000-4000-8000-000000000004"),
        StaffRole.Sales => new("6b1c0f0e-0000-4000-8000-000000000005"),
        StaffRole.Technical => new("6b1c0f0e-0000-4000-8000-000000000006"),
        StaffRole.Marketing => new("6b1c0f0e-0000-4000-8000-000000000007"),
        _ => throw new ArgumentOutOfRangeException(nameof(role)),
    };

    public static StaffRoleDefinition[] Seed { get; } =
    [
        BuiltIn(StaffRole.Admin, "Admin", "Runs the Back Office: adds staff, sets up roles and can work every area except prices."),
        BuiltIn(StaffRole.PlatformOwner, "Platform owner", "Everything an Admin can do, plus prices, plans and promotions."),
        BuiltIn(StaffRole.Support, "Support team", "Looks after practices: tickets, chats, calls and the knowledge base."),
        BuiltIn(StaffRole.Marketing, "Marketing team", "Finds and nurtures new practices: research, leads, content and campaigns."),
        BuiltIn(StaffRole.Billing, "Billing team", "Keeps subscriptions paid: invoices, refunds and failed payments."),
        BuiltIn(StaffRole.Sales, "Sales team", "Turns trials into customers: trials, follow-ups and sales calls."),
        BuiltIn(StaffRole.Technical, "Technical team", "Fixes product problems raised by Support, without seeing customer details."),
        .. Perms.JobRoles.Select(j => new StaffRoleDefinition
        {
            Id = j.Id, Name = j.Name, Description = j.Description, Access = StaffAccess.Encode([j.Responsibility]),
            Permissions = Perms.Encode(Perms.Closure(j.Permissions)), IsBuiltIn = true,
            CreatedUtc = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
            UpdatedUtc = new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Utc),
        }),
        .. Perms.FinanceJobRoles.Select(j => new StaffRoleDefinition
        {
            Id = j.Id, Name = j.Name, Description = j.Description, Access = StaffAccess.Encode([j.Responsibility]),
            Permissions = Perms.Encode(Perms.Closure(j.Permissions)), IsBuiltIn = true,
            CreatedUtc = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc),
            UpdatedUtc = new DateTime(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc),
        }),
    ];

    private static StaffRoleDefinition BuiltIn(StaffRole role, string name, string description) => new()
    {
        Id = BuiltInId(role),
        Name = name,
        Description = description,
        Access = StaffAccess.Encode([role]),
        Permissions = Perms.Encode(Perms.Defaults(role)),
        IsBuiltIn = true,
        CreatedUtc = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
        UpdatedUtc = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
    };
}

/// <summary>Reading and checking a staff member's responsibilities (access areas).</summary>
public static class StaffAccess
{
    /// <summary>Highest first. A person's main role (<see cref="StaffUser.Role"/>) is the first one they hold.</summary>
    public static readonly StaffRole[] Precedence =
    [
        StaffRole.PlatformOwner, StaffRole.Admin, StaffRole.Billing, StaffRole.Support, StaffRole.Sales,
        StaffRole.Technical, StaffRole.Marketing,
    ];

    public static string Encode(IEnumerable<StaffRole> roles)
    {
        var set = roles.ToHashSet();
        var ordered = Precedence.Where(set.Contains).ToList();
        return ordered.Count == 0 ? "" : "," + string.Join(',', ordered) + ",";
    }

    public static StaffRole[] Decode(string? access) =>
        (access ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Enum.TryParse<StaffRole>(s, out var r) && Enum.IsDefined(r) ? (StaffRole?)r : null)
            .OfType<StaffRole>()
            .OrderBy(r => Array.IndexOf(Precedence, r))
            .Distinct()
            .ToArray();

    public static StaffRole Primary(IEnumerable<StaffRole> roles)
    {
        var set = roles.ToHashSet();
        return Precedence.First(set.Contains); // a role always holds at least one responsibility
    }

    /// <summary>What a person holds. Falls back to their main role for rows written before roles existed.</summary>
    public static StaffRole[] Of(StaffUser user)
    {
        var roles = Decode(user.Access);
        return roles.Length > 0 ? roles : [user.Role];
    }

    public static bool Has(StaffUser user, params StaffRole[] any) => Of(user).Any(any.Contains);

    /// <summary>True when the signed-in person holds any of <paramref name="any"/>.</summary>
    public static bool Has(ClaimsPrincipal user, params StaffRole[] any) => any.Any(r => user.IsInRole(r.ToString()));

    /// <summary>The signed-in person's main role: the highest responsibility they hold.</summary>
    public static StaffRole? PrimaryOf(ClaimsPrincipal user)
    {
        var held = user.FindAll(StaffClaims.Role)
            .Select(c => Enum.TryParse<StaffRole>(c.Value, out var r) ? (StaffRole?)r : null).OfType<StaffRole>().ToList();
        return held.Count == 0 ? null : Primary(held);
    }

    /// <summary>A database filter: staff holding any of <paramref name="roles"/>.</summary>
    public static Expression<Func<StaffUser, bool>> Any(params StaffRole[] roles)
    {
        var s = Expression.Parameter(typeof(StaffUser), "s");
        var access = Expression.Property(s, nameof(StaffUser.Access));
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        Expression? body = null;
        foreach (var role in roles.Distinct())
        {
            Expression test = Expression.Call(access, contains, Expression.Constant($",{role},"));
            body = body is null ? test : Expression.OrElse(body, test);
        }

        return Expression.Lambda<Func<StaffUser, bool>>(body ?? Expression.Constant(false), s);
    }
}
