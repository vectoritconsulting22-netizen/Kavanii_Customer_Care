using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// A practice found by research for a campaign, waiting for a person to review it. Every prospect records where it
/// came from (<see cref="SourceUrl"/>) and when (<see cref="RetrievedUtc"/>); rows without a source are never stored.
/// Only approved prospects with an email or phone can be pushed to the leads list. Businesses only, never patients.
/// </summary>
public sealed class Prospect
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }

    /// <summary>Google's Place ID (null for sample rows).</summary>
    public string? PlaceId { get; set; }

    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? Suburb { get; set; }
    public string? State { get; set; }
    public string? Postcode { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Phone { get; set; }

    /// <summary>Business email, lower case. Typed by a reviewer or found on the practice's own website.</summary>
    public string? Email { get; set; }

    public string? Website { get; set; }
    public string? Specialty { get; set; }
    public double? Rating { get; set; }
    public int? ReviewCount { get; set; }

    // ---------- Provenance ----------

    /// <summary>"google-places" or "sample".</summary>
    public string SourceName { get; set; } = ProspectSources.GooglePlaces;

    /// <summary>Where the row came from (the Google Maps link for the place). Required.</summary>
    public string SourceUrl { get; set; } = "";

    public DateTime RetrievedUtc { get; set; }

    /// <summary>Made-up practice rows for trying the screen out. Labelled "sample" and never pushed to leads.</summary>
    public bool IsSample { get; set; }

    // ---------- Review ----------

    /// <summary>One of <see cref="ProspectStatuses"/>.</summary>
    public string Status { get; set; } = ProspectStatuses.Pending;

    public string? ReviewedBy { get; set; }
    public DateTime? ReviewedUtc { get; set; }
    public string? RejectReason { get; set; }
    public Guid? LeadId { get; set; }
    public DateTime? PushedUtc { get; set; }

    // ---------- Contact finder ----------

    /// <summary>One of <see cref="ContactCheckOutcomes"/>, null when never checked.</summary>
    public string? ContactCheck { get; set; }

    /// <summary>Plain-English summary of the last check.</summary>
    public string? ContactCheckNote { get; set; }

    /// <summary>Every email published on the pages read, comma separated.</summary>
    public string? FoundEmails { get; set; }

    /// <summary>Every Australian phone number published on the pages read, comma separated.</summary>
    public string? FoundPhones { get; set; }

    /// <summary>The pages read, one URL per line.</summary>
    public string? PagesRead { get; set; }

    public DateTime? ContactCheckedUtc { get; set; }

    /// <summary>Which fields were filled from the website ("email", "phone"), comma separated.</summary>
    public string? FilledFromWebsite { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class ProspectSources
{
    public const string GooglePlaces = "google-places";
    public const string Sample = "sample";
}

public static class ProspectStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Pushed = "pushed";
    public static readonly string[] All = [Pending, Approved, Rejected, Pushed];
}

public static class ContactCheckOutcomes
{
    public const string Found = "found";
    public const string NothingFound = "nothing-found";
    public const string NoWebsite = "no-website";
    public const string Blocked = "blocked";
    public const string Failed = "failed";
}

public sealed class ProspectConfiguration : IEntityTypeConfiguration<Prospect>
{
    public void Configure(EntityTypeBuilder<Prospect> e)
    {
        e.ToTable("MarketingProspect");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlaceId).HasMaxLength(300);
        e.Property(x => x.Name).HasMaxLength(300).IsRequired();
        e.Property(x => x.Address).HasMaxLength(500);
        e.Property(x => x.Suburb).HasMaxLength(100);
        e.Property(x => x.State).HasMaxLength(10);
        e.Property(x => x.Postcode).HasMaxLength(10);
        e.Property(x => x.Phone).HasMaxLength(40);
        e.Property(x => x.Email).HasMaxLength(254);
        e.Property(x => x.Website).HasMaxLength(500);
        e.Property(x => x.Specialty).HasMaxLength(60);
        e.Property(x => x.SourceName).HasMaxLength(40).IsRequired();
        e.Property(x => x.SourceUrl).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ReviewedBy).HasMaxLength(200);
        e.Property(x => x.RejectReason).HasMaxLength(500);
        e.Property(x => x.ContactCheck).HasMaxLength(20);
        e.Property(x => x.ContactCheckNote).HasMaxLength(1000);
        e.Property(x => x.FoundEmails).HasMaxLength(2000);
        e.Property(x => x.FoundPhones).HasMaxLength(1000);
        e.Property(x => x.PagesRead).HasMaxLength(4000);
        e.Property(x => x.FilledFromWebsite).HasMaxLength(40);
        e.HasIndex(x => new { x.CampaignId, x.Status });
        e.HasIndex(x => new { x.CampaignId, x.PlaceId });
    }
}
