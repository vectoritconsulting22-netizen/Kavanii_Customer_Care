using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Trials;

/// <summary>One trial extension (or reactivation) a staff member made, with their reason. Never deleted.</summary>
public sealed class TrialExtension
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The <see cref="Billing.BillingAccount"/> id.</summary>
    public Guid AccountId { get; set; }

    public int Days { get; set; }

    /// <summary>The business reason, as the staff member wrote it (up to 500 characters).</summary>
    public string Reason { get; set; } = "";

    public DateTime? OldEndUtc { get; set; }

    public DateTime NewEndUtc { get; set; }

    public Guid? StaffId { get; set; }

    public string StaffName { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A to-do for the sales team, usually about a trial (for example "Likely to convert: call ...").</summary>
public sealed class SalesTask
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AccountId { get; set; }

    /// <summary>The staff member it's for. Null = unassigned (anyone in Sales can pick it up).</summary>
    public Guid? AssigneeId { get; set; }

    /// <summary>What sort of task, so the system makes each kind once (<see cref="SalesTaskKinds"/>).</summary>
    public string Kind { get; set; } = SalesTaskKinds.Manual;

    public string Title { get; set; } = "";

    public DateTime? DueUtc { get; set; }

    public DateTime? DoneUtc { get; set; }

    /// <summary>"system", or the name of the staff member who made it.</summary>
    public string CreatedBy { get; set; } = SalesTaskKinds.System;

    public DateTime CreatedUtc { get; set; }
}

public static class SalesTaskKinds
{
    public const string LikelyToConvert = "likely-to-convert";
    public const string Manual = "manual";
    public const string System = "system";
}

public sealed class TrialExtensionConfiguration : IEntityTypeConfiguration<TrialExtension>
{
    public void Configure(EntityTypeBuilder<TrialExtension> e)
    {
        e.ToTable("TrialExtension");
        e.HasKey(x => x.Id);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.StaffName).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.AccountId, x.CreatedUtc });
    }
}

public sealed class SalesTaskConfiguration : IEntityTypeConfiguration<SalesTask>
{
    public void Configure(EntityTypeBuilder<SalesTask> e)
    {
        e.ToTable("SalesTask");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(40).IsRequired();
        e.Property(x => x.Title).HasMaxLength(300).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        // The system makes one "likely to convert" task per account, even if two checks run at once.
        e.HasIndex(x => new { x.AccountId, x.Kind }).IsUnique().HasFilter("\"Kind\" = 'likely-to-convert'");
        e.HasIndex(x => new { x.AssigneeId, x.DoneUtc });
    }
}
