using Kavanii.BackOffice.Api.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>The kinds of MRR movement in a month (<see cref="MrrSnapshot.Movement"/>).</summary>
public static class MrrMovements
{
    public const string None = "none";
    public const string New = "new";
    public const string Expansion = "expansion";
    public const string Contraction = "contraction";
    public const string Churned = "churned";
    public const string Reactivation = "reactivation";

    public static readonly string[] All = [New, Expansion, Contraction, Churned, Reactivation];

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        [None] = "No change",
        [New] = "New",
        [Expansion] = "Expansion",
        [Contraction] = "Contraction",
        [Churned] = "Churned",
        [Reactivation] = "Reactivation",
    };

    public static string Label(string movement) => Labels.TryGetValue(movement, out var l) ? l : movement;
}

/// <summary>
/// One account's MRR at the end of one month (Sydney calendar month), and how it moved from the month before. Written by
/// the revenue snapshot job (nightly, and backfilled from the subscription history). Only accounts with MRR this month or
/// last month have a row. Rebuilt whenever the job reruns that month; nothing else edits it.
/// </summary>
public sealed class MrrSnapshot
{
    public long Id { get; set; }

    /// <summary>The first day of the month (the label; months are Sydney calendar months).</summary>
    public DateTime Month { get; set; }

    public Guid AccountId { get; set; }

    /// <summary>The status at the month end (as best the history shows).</summary>
    public string? Status { get; set; }

    public string? PlanCode { get; set; }

    public string Interval { get; set; } = BillingIntervals.Month;

    /// <summary>MRR at the month end, cents ex GST.</summary>
    public long MrrCents { get; set; }

    /// <summary>MRR at the end of the month before, cents ex GST.</summary>
    public long PreviousMrrCents { get; set; }

    /// <summary><see cref="MrrMovements"/>.</summary>
    public string Movement { get; set; } = MrrMovements.None;

    /// <summary>MRR minus previous MRR (negative for contraction and churn).</summary>
    public long MovementCents { get; set; }

    public DateTime ComputedUtc { get; set; }
}

/// <summary>
/// One month's revenue totals, kept with the account rows so the page loads fast and a month with no paying customers is
/// still known to have been worked out. Provisional while the month is still running.
/// </summary>
public sealed class MrrMonth
{
    public DateTime Month { get; set; }

    public long OpeningMrrCents { get; set; }

    public long NewMrrCents { get; set; }

    public long ExpansionMrrCents { get; set; }

    /// <summary>Positive: how much MRR was lost to downgrades.</summary>
    public long ContractionMrrCents { get; set; }

    /// <summary>Positive: how much MRR was lost to cancellations.</summary>
    public long ChurnedMrrCents { get; set; }

    public long ReactivationMrrCents { get; set; }

    public long ClosingMrrCents { get; set; }

    public int CustomersStart { get; set; }

    public int CustomersEnd { get; set; }

    public int NewCustomers { get; set; }

    public int ChurnedCustomers { get; set; }

    public int ReactivatedCustomers { get; set; }

    public bool Provisional { get; set; }

    /// <summary>"job" (nightly or on request) or "backfill" (worked out from history the first time).</summary>
    public string Source { get; set; } = "job";

    public DateTime ComputedUtc { get; set; }
}

public sealed class MrrSnapshotConfiguration : IEntityTypeConfiguration<MrrSnapshot>
{
    public void Configure(EntityTypeBuilder<MrrSnapshot> e)
    {
        e.ToTable("MrrSnapshot");
        e.HasKey(x => x.Id);
        e.Property(x => x.Status).HasMaxLength(30);
        e.Property(x => x.PlanCode).HasMaxLength(20);
        e.Property(x => x.Interval).HasMaxLength(10).IsRequired();
        e.Property(x => x.Movement).HasMaxLength(20).IsRequired();
        e.HasIndex(x => new { x.Month, x.AccountId }).IsUnique();
        e.HasIndex(x => new { x.AccountId, x.Month });
        e.HasOne<BillingAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class MrrMonthConfiguration : IEntityTypeConfiguration<MrrMonth>
{
    public void Configure(EntityTypeBuilder<MrrMonth> e)
    {
        e.ToTable("MrrMonth");
        e.HasKey(x => x.Month);
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
    }
}
