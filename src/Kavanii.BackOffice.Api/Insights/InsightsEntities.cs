using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Insights;

/// <summary>A customer's health score as the nightly job last worked it out (one row per account, replaced each night).</summary>
public sealed class CustomerHealthSnapshot
{
    /// <summary>The <see cref="Billing.BillingAccount"/> id.</summary>
    public Guid AccountId { get; set; }

    public int Score { get; set; }

    public string Band { get; set; } = HealthBands.Healthy;

    /// <summary>The score before this one, for "change since last time".</summary>
    public int? PreviousScore { get; set; }

    /// <summary>The reasons as "label|points" lines (our own words; no customer text).</summary>
    public string Reasons { get; set; } = "";

    public DateTime ComputedUtc { get; set; }
}

/// <summary>
/// The revenue forecast's editable assumptions. One row (Id 1). A null value means "use what the data shows".
/// </summary>
public sealed class ForecastAssumptions
{
    public int Id { get; set; } = 1;

    public decimal? MonthlyChurnPercent { get; set; }

    public decimal? TrialConversionPercent { get; set; }

    public decimal? NewTrialsPerMonth { get; set; }

    public long? AverageNewMrrCents { get; set; }

    /// <summary>A price change reaching existing customers, as a percentage (for example 5 for a 5% rise). 0 = none.</summary>
    public decimal? PriceChangePercent { get; set; }

    /// <summary>The forecast month (1 to 12) the price change applies from. Null or 0 = none.</summary>
    public int? PriceChangeMonth { get; set; }

    public string? UpdatedBy { get; set; }

    public DateTime? UpdatedUtc { get; set; }
}

/// <summary>
/// A suggested sales email for a person to edit and send themselves. The Back Office never sends these.
/// </summary>
public sealed class SalesFollowUpDraft
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The customer (billing account), when it's about one.</summary>
    public Guid? AccountId { get; set; }

    /// <summary>The Marketing lead, when it's about one.</summary>
    public Guid? LeadId { get; set; }

    /// <summary><see cref="FollowUpKinds"/>.</summary>
    public string Kind { get; set; } = FollowUpKinds.Trial;

    public string PracticeName { get; set; } = "";

    /// <summary>Who it's addressed to (a business contact's name), when known.</summary>
    public string? ContactName { get; set; }

    /// <summary>Why it was suggested and the next action (our words).</summary>
    public string Reason { get; set; } = "";

    public string Subject { get; set; } = "";

    public string Body { get; set; } = "";

    /// <summary>"ai" (Claude wrote the first version) or "template" (AI wasn't available).</summary>
    public string Source { get; set; } = "template";

    /// <summary>draft, done (the person sent it themselves) or dismissed.</summary>
    public string Status { get; set; } = FollowUpStatuses.Draft;

    public Guid CreatedById { get; set; }

    public string CreatedByName { get; set; } = "";

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public static class HealthBands
{
    public const string Healthy = "healthy";
    public const string Watch = "watch";
    public const string AtRisk = "at-risk";

    public static string For(int score) => score >= 70 ? Healthy : score >= 40 ? Watch : AtRisk;
}

public static class FollowUpKinds
{
    public const string Trial = "trial";
    public const string AtRisk = "at-risk";
    public const string Lead = "lead";

    public static bool IsValid(string? v) => v is Trial or AtRisk or Lead;
}

public static class FollowUpStatuses
{
    public const string Draft = "draft";
    public const string Done = "done";
    public const string Dismissed = "dismissed";

    public static bool IsValid(string? v) => v is Draft or Done or Dismissed;
}

public sealed class CustomerHealthSnapshotConfiguration : IEntityTypeConfiguration<CustomerHealthSnapshot>
{
    public void Configure(EntityTypeBuilder<CustomerHealthSnapshot> e)
    {
        e.ToTable("CustomerHealthSnapshot");
        e.HasKey(x => x.AccountId);
        e.Property(x => x.Band).HasMaxLength(20).IsRequired();
        e.Property(x => x.Reasons).HasMaxLength(2000).IsRequired();
        e.HasIndex(x => x.Score);
    }
}

public sealed class ForecastAssumptionsConfiguration : IEntityTypeConfiguration<ForecastAssumptions>
{
    public void Configure(EntityTypeBuilder<ForecastAssumptions> e)
    {
        e.ToTable("ForecastAssumptions");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.MonthlyChurnPercent).HasPrecision(6, 2);
        e.Property(x => x.TrialConversionPercent).HasPrecision(6, 2);
        e.Property(x => x.NewTrialsPerMonth).HasPrecision(8, 2);
        e.Property(x => x.PriceChangePercent).HasPrecision(6, 2);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class SalesFollowUpDraftConfiguration : IEntityTypeConfiguration<SalesFollowUpDraft>
{
    public void Configure(EntityTypeBuilder<SalesFollowUpDraft> e)
    {
        e.ToTable("SalesFollowUpDraft");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.PracticeName).HasMaxLength(300).IsRequired();
        e.Property(x => x.ContactName).HasMaxLength(200);
        e.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        e.Property(x => x.Subject).HasMaxLength(200).IsRequired();
        e.Property(x => x.Body).HasMaxLength(4000).IsRequired();
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedByName).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Status, x.CreatedUtc });
        e.HasIndex(x => x.AccountId);
    }
}
