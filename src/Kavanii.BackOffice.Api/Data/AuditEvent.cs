namespace Kavanii.BackOffice.Api.Data;

/// <summary>One row in the audit log. Never holds passwords, secrets, tokens or request bodies.</summary>
public sealed class AuditEvent
{
    /// <summary>Increasing number, so "newest first" is stable even when two rows share a timestamp.</summary>
    public long Id { get; set; }

    /// <summary>One of <see cref="AuditActorTypes"/>: staff, service or system.</summary>
    public string ActorType { get; set; } = AuditActorTypes.System;

    public string? ActorId { get; set; }

    public string? ActorName { get; set; }

    public string Action { get; set; } = "";

    public string? Target { get; set; }

    public string? Detail { get; set; }

    public string? Ip { get; set; }

    public string Status { get; set; } = "";

    public DateTime OccurredUtc { get; set; }

    /// <summary>The row's place in the tamper-evident chain (1, 2, 3 ...). Null until sealed (straight after it's written).</summary>
    public long? ChainIndex { get; set; }

    /// <summary>The hash of the row before it in the chain (null for the first).</summary>
    public string? PrevHash { get; set; }

    /// <summary>SHA-256 (hex) over this row's fields, its chain place and <see cref="PrevHash"/>. See Audit.AuditChain.</summary>
    public string? Hash { get; set; }
}

public static class AuditActorTypes
{
    public const string Staff = "staff";
    public const string Service = "service";
    public const string System = "system";

    public static readonly string[] All = [Staff, Service, System];
}
