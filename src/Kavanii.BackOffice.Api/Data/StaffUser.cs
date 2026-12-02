namespace Kavanii.BackOffice.Api.Data;

/// <summary>A Kavanii staff member who can sign in to the Back Office.</summary>
public sealed class StaffUser
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Stored trimmed and lower-case, so the unique index is case-insensitive on every provider.</summary>
    public string Email { get; set; } = "";

    public string Name { get; set; } = "";

    public string PasswordHash { get; set; } = "";

    /// <summary>
    /// The person's main responsibility: the highest one in <see cref="Access"/> (see <see cref="StaffAccess.Precedence"/>).
    /// Kept in step with <see cref="Access"/> when saved; older code that sets only this still works.
    /// </summary>
    public StaffRole Role { get; set; }

    /// <summary>The role they were given (built-in or one an Admin defined).</summary>
    public Guid? RoleDefinitionId { get; set; }

    /// <summary>Every responsibility they hold, copied from their role, for example ",Support,Technical,".</summary>
    public string Access { get; set; } = "";

    /// <summary>Every permission they hold, copied from their role (see <see cref="Security.Perms"/>).</summary>
    public string Permissions { get; set; } = "";

    /// <summary>Base32 TOTP secret, encrypted with ASP.NET Core Data Protection. Null until enrolment starts.</summary>
    public string? MfaSecret { get; set; }

    public bool MfaEnabled { get; set; }

    public bool IsActive { get; set; } = true;

    public int FailedSignIns { get; set; }

    public DateTime? LockedUntilUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? LastSignInUtc { get; set; }

    /// <summary>
    /// Set when an Admin issues a temporary password. After MFA the person must choose their own password
    /// (POST /api/auth/change-password) before anything else works.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>When the temporary password stops working for sign-in (72 hours after it was issued).</summary>
    public DateTime? TemporaryPasswordExpiresUtc { get; set; }

    /// <summary>The 30-second TOTP step of the last code accepted. A code from that step or earlier is refused.</summary>
    public long? LastTotpStep { get; set; }

    /// <summary>
    /// Random value carried in the session cookie and the MFA token. Changing it (sign-out, MFA reset, role or
    /// active change) ends every session for this person.
    /// </summary>
    public string SecurityStamp { get; set; } = NewStamp();

    public static string NewStamp() => Guid.NewGuid().ToString("N");

    public static string NormaliseEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();
}

/// <summary>
/// Stored as text. PlatformOwner can do everything an Admin can, plus prices, plans and promotions. Sales works customers
/// and trials. Technical works the technical workspace (sanitised tickets only). Marketing works market research,
/// leads, SEO and campaigns.
/// </summary>
public enum StaffRole
{
    Admin,
    Billing,
    Support,
    PlatformOwner,
    Sales,
    Technical,
    Marketing,
}
