using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Technical;

/// <summary>The technical team's record on a ticket: how to reproduce it, what was found, and the fix. One per ticket.</summary>
public sealed class TechnicalRecord
{
    public Guid TicketId { get; set; }

    public string? ReproductionSteps { get; set; }

    public string? InvestigationNotes { get; set; }

    public string? RootCause { get; set; }

    public string? PermanentFix { get; set; }

    /// <summary>The release the fix ships in (for example 2026.12).</summary>
    public string? Release { get; set; }

    public string? UpdatedBy { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class TechnicalLimits
{
    public const int Text = 10_000;
    public const int Release = 40;
}

internal sealed class TechnicalRecordConfiguration : IEntityTypeConfiguration<TechnicalRecord>
{
    public void Configure(EntityTypeBuilder<TechnicalRecord> e)
    {
        e.ToTable("TechnicalRecord");
        e.HasKey(x => x.TicketId);
        e.Property(x => x.ReproductionSteps).HasMaxLength(TechnicalLimits.Text);
        e.Property(x => x.InvestigationNotes).HasMaxLength(TechnicalLimits.Text);
        e.Property(x => x.RootCause).HasMaxLength(TechnicalLimits.Text);
        e.Property(x => x.PermanentFix).HasMaxLength(TechnicalLimits.Text);
        e.Property(x => x.Release).HasMaxLength(TechnicalLimits.Release);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
        e.HasOne<SupportTicket>().WithMany().HasForeignKey(x => x.TicketId).OnDelete(DeleteBehavior.Restrict);
    }
}
