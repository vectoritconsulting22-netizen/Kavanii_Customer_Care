using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>What the Back Office last pushed to (or heard from) Mailchimp about one subscriber.</summary>
public sealed class MailchimpMember
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubscriberId { get; set; }

    /// <summary>Lower-case email as Mailchimp knows it.</summary>
    public string Email { get; set; } = "";

    /// <summary>Mailchimp's status: subscribed, unsubscribed, cleaned, pending, transactional, archived.</summary>
    public string Status { get; set; } = "";

    public DateTime SyncedUtc { get; set; }
}

/// <summary>A broadcast sent through Mailchimp, with the report figures pulled back from it.</summary>
public sealed class MailchimpCampaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ContentDraftId { get; set; }
    public Guid? CampaignId { get; set; }
    public Guid? BatchId { get; set; }
    public string Tag { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subject { get; set; } = "";

    /// <summary>The second subject of an A/B (variate) test; null for a regular campaign.</summary>
    public string? SubjectB { get; set; }

    public string? MailchimpId { get; set; }
    public string? WebId { get; set; }
    public long? SegmentId { get; set; }

    /// <summary>"sending", "sent" or "failed".</summary>
    public string Status { get; set; } = MailchimpCampaignStatuses.Sending;

    public string? Error { get; set; }
    public int Recipients { get; set; }
    public int EmailsSent { get; set; }
    public int Opens { get; set; }
    public int UniqueOpens { get; set; }
    public int Clicks { get; set; }
    public int UniqueClicks { get; set; }
    public int Bounces { get; set; }
    public int Unsubscribes { get; set; }
    public DateTime? ReportUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}

public static class MailchimpCampaignStatuses
{
    public const string Sending = "sending";
    public const string Sent = "sent";
    public const string Failed = "failed";
}

public sealed class MailchimpMemberConfiguration : IEntityTypeConfiguration<MailchimpMember>
{
    public void Configure(EntityTypeBuilder<MailchimpMember> e)
    {
        e.ToTable("MarketingMailchimpMember");
        e.HasKey(x => x.Id);
        e.Property(x => x.Email).HasMaxLength(254).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.SubscriberId).IsUnique();
        e.HasIndex(x => x.Email);
    }
}

public sealed class MailchimpCampaignConfiguration : IEntityTypeConfiguration<MailchimpCampaign>
{
    public void Configure(EntityTypeBuilder<MailchimpCampaign> e)
    {
        e.ToTable("MarketingMailchimpCampaign");
        e.HasKey(x => x.Id);
        e.Property(x => x.Tag).HasMaxLength(50).IsRequired();
        e.Property(x => x.Title).HasMaxLength(300).IsRequired();
        e.Property(x => x.Subject).HasMaxLength(300).IsRequired();
        e.Property(x => x.SubjectB).HasMaxLength(300);
        e.Property(x => x.MailchimpId).HasMaxLength(50);
        e.Property(x => x.WebId).HasMaxLength(50);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Error).HasMaxLength(500);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.CreatedUtc);
        e.HasIndex(x => x.MailchimpId);
    }
}
