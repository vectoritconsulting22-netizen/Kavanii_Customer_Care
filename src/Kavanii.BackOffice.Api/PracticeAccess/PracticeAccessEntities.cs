using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.PracticeAccess;

/// <summary>
/// One support-led reset of a practice master's Kavanii password. Support never sees, sets or reads a password: Kavanii
/// emails a one-time link to the registered address. The emailed check code is kept only as a hash.
/// </summary>
public sealed class PasswordResetRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The <see cref="Billing.BillingAccount"/> (customer organisation).</summary>
    public Guid AccountId { get; set; }

    public Guid PracticeId { get; set; }

    /// <summary>The practice master's Kavanii user id.</summary>
    public Guid KavaniiUserId { get; set; }

    /// <summary>The master's name as Kavanii holds it (what staff compare the caller's answer against).</summary>
    public string OwnerName { get; set; } = "";

    /// <summary>The registered email, as Kavanii gave it. Only ever shown masked.</summary>
    public string TargetEmail { get; set; } = "";

    // Snapshot from Kavanii when the request was started (for the Reset column).
    public bool MfaEnabled { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    public int FailedLoginsToday { get; set; }

    public Guid? TicketId { get; set; }

    /// <summary>The contact centre's call reference, when the request came in by phone.</summary>
    public string? CallRef { get; set; }

    public Guid RequestedById { get; set; }

    public string RequestedByName { get; set; } = "";

    /// <summary>One of <see cref="ResetStates"/>.</summary>
    public string State { get; set; } = ResetStates.Verifying;

    /// <summary>Comma separated <see cref="ResetChecks"/> names, in the order passed.</summary>
    public string ChecksPassed { get; set; } = "";

    /// <summary>When the last check (the email code) passed. Resend reuses the checks for 30 minutes after this.</summary>
    public DateTime? ChecksPassedUtc { get; set; }

    /// <summary>HMAC-SHA256 of the 6-digit code, keyed by the request id. Cleared once used or locked.</summary>
    public string? EmailCodeHash { get; set; }

    public DateTime? EmailCodeExpiresUtc { get; set; }

    public int FailedCodeTries { get; set; }

    /// <summary>Comma separated <see cref="ResetRisks"/>; any flag means a team lead must approve.</summary>
    public string RiskFlags { get; set; } = "";

    public string? Reason { get; set; }

    public bool SignOutAllSessions { get; set; }

    public bool ResetMfa { get; set; }

    /// <summary>The new email for the master when it has changed (needs approval). Only ever shown masked.</summary>
    public string? EmailChange { get; set; }

    public Guid? ApprovedById { get; set; }

    public string? ApprovedByName { get; set; }

    public DateTime? ApprovedUtc { get; set; }

    public DateTime? LinkSentUtc { get; set; }

    public DateTime? LinkExpiresUtc { get; set; }

    /// <summary>The request id sent to Kavanii (this row's id): Kavanii handles it once.</summary>
    public Guid? KavaniiRequestId { get; set; }

    /// <summary>The request a resend came from, and the one that replaced this one.</summary>
    public Guid? ResendOfId { get; set; }

    public Guid? ReplacedById { get; set; }

    /// <summary>A plain message safe to show staff (never a link, code or password).</summary>
    public string? Error { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public IReadOnlyList<string> Checks() =>
        ChecksPassed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public bool Passed(string check) => Checks().Contains(check);

    public void Pass(string check)
    {
        if (!Passed(check)) ChecksPassed = string.Join(',', Checks().Append(check));
    }

    public IReadOnlyList<string> Risks() =>
        RiskFlags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public static class ResetStates
{
    public const string Verifying = "verifying";
    public const string Ready = "ready";
    public const string NeedsApproval = "needs-approval";
    public const string Sent = "sent";
    public const string Revoked = "revoked";
    public const string Failed = "failed";
    public const string Locked = "locked";
}

public static class ResetChecks
{
    public const string Name = "name";
    public const string AbnLast3 = "abn-last3";
    public const string EmailCode = "email-code";

    public static readonly string[] All = [Name, AbnLast3, EmailCode];
}

public static class ResetRisks
{
    /// <summary>The request came by phone from a number that matches none of the customer's contacts (or was withheld).</summary>
    public const string UnknownCaller = "unknown-caller";

    /// <summary>Kavanii saw 3 or more failed sign-ins for the master today.</summary>
    public const string FailedLogins = "failed-logins";
}

public sealed class PasswordResetRequestConfiguration : IEntityTypeConfiguration<PasswordResetRequest>
{
    public void Configure(EntityTypeBuilder<PasswordResetRequest> e)
    {
        e.ToTable("PasswordResetRequest");
        e.HasKey(x => x.Id);
        e.Property(x => x.OwnerName).HasMaxLength(200).IsRequired();
        e.Property(x => x.TargetEmail).HasMaxLength(254).IsRequired();
        e.Property(x => x.CallRef).HasMaxLength(100);
        e.Property(x => x.RequestedByName).HasMaxLength(200).IsRequired();
        e.Property(x => x.State).HasMaxLength(32).IsRequired();
        e.Property(x => x.ChecksPassed).HasMaxLength(100).IsRequired();
        e.Property(x => x.EmailCodeHash).HasMaxLength(64);
        e.Property(x => x.RiskFlags).HasMaxLength(100).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(PracticeAccessEndpoints.MaxReason);
        e.Property(x => x.EmailChange).HasMaxLength(254);
        e.Property(x => x.ApprovedByName).HasMaxLength(200);
        e.Property(x => x.Error).HasMaxLength(500);
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
        e.HasIndex(x => x.PracticeId);
        e.HasIndex(x => x.State);
    }
}
