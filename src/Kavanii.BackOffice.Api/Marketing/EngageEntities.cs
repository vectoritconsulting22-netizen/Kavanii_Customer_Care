using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Someone on our marketing list: a business contact with recorded consent per channel (Spam Act 2003). Never patient
/// data. Unsubscribes live in <see cref="MarketingSuppression"/> (by address), so they also cover leads and imports.
/// </summary>
public sealed class MarketingSubscriber
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? Name { get; set; }
    public string? PracticeName { get; set; }

    /// <summary>Lower case. Unique among subscribers (checked in code).</summary>
    public string? Email { get; set; }

    /// <summary>Australian mobile, digits only (04xxxxxxxx). Unique among subscribers (checked in code).</summary>
    public string? Mobile { get; set; }

    /// <summary>Tags, lower case, stored as ",tag-one,tag-two," so one tag can be matched with Contains(",tag,").</summary>
    public string Tags { get; set; } = ",";

    /// <summary>The lead this person is the contact for, if any (results, engagement and stage enrolment).</summary>
    public Guid? LeadId { get; set; }

    /// <summary>How they reached the list: one of <see cref="SubscriberSources"/>.</summary>
    public string Source { get; set; } = SubscriberSources.Staff;

    public bool EmailConsent { get; set; }
    public DateTime? EmailConsentUtc { get; set; }
    public string? EmailConsentSource { get; set; }
    public bool SmsConsent { get; set; }
    public DateTime? SmsConsentUtc { get; set; }
    public string? SmsConsentSource { get; set; }

    public DateTime? FirstClickUtc { get; set; }
    public DateTime? LastOpenUtc { get; set; }
    public DateTime? LastClickUtc { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class SubscriberSources
{
    public const string Staff = "staff";
    public const string Import = "import";
    public const string Lead = "lead";
    public static readonly string[] All = [Staff, Import, Lead];
}

/// <summary>Every consent given or withdrawn, with who recorded it and how they agreed. Never edited.</summary>
public sealed class MarketingConsentEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SubscriberId { get; set; }

    /// <summary>"email" or "sms".</summary>
    public string Channel { get; set; } = "email";

    public bool Given { get; set; }

    /// <summary>How they agreed (or how they withdrew: "unsubscribe link", "STOP reply", "staff").</summary>
    public string Source { get; set; } = "";

    /// <summary>When they agreed or withdrew (may be earlier than <see cref="RecordedUtc"/> for an import).</summary>
    public DateTime EffectiveUtc { get; set; }

    public string RecordedBy { get; set; } = "";
    public DateTime RecordedUtc { get; set; }
}

/// <summary>A nurture sequence: approved emails sent a number of days apart to people who join by tag or lead stage.</summary>
public sealed class NurtureSequence
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>Subscribers with this tag are enrolled.</summary>
    public string? EnrolTag { get; set; }

    /// <summary>Contacts of leads at this status (with email consent) are enrolled.</summary>
    public string? EnrolLeadStatus { get; set; }

    /// <summary>A trial state (Trials.TrialStates) that enrols the practice's contacts: the trial lifecycle sequences.</summary>
    public string? EnrolTrialState { get; set; }

    public Guid? CampaignId { get; set; }

    /// <summary>The campaign's name when it was last checked (for results).</summary>
    public string? CampaignName { get; set; }

    /// <summary>One of <see cref="SequenceStatuses"/>.</summary>
    public string Status { get; set; } = SequenceStatuses.Draft;

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class SequenceStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Paused = "paused";
    public static readonly string[] All = [Draft, Active, Paused];
}

public sealed class NurtureStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SequenceId { get; set; }

    /// <summary>1, 2, 3... in sending order.</summary>
    public int Position { get; set; }

    /// <summary>Days after the previous step (or after joining, for the first step). 0 = straight away.</summary>
    public int DelayDays { get; set; }

    public Guid ContentDraftId { get; set; }
}

/// <summary>One person in a sequence. Nobody is enrolled in the same sequence twice.</summary>
public sealed class NurtureEnrolment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SequenceId { get; set; }
    public Guid SubscriberId { get; set; }

    /// <summary>The step to send next (its <see cref="NurtureStep.Position"/>).</summary>
    public int NextPosition { get; set; } = 1;

    public DateTime NextDueUtc { get; set; }

    /// <summary>One of <see cref="EnrolmentStatuses"/>.</summary>
    public string Status { get; set; } = EnrolmentStatuses.Active;

    public string? StopReason { get; set; }
    public DateTime EnrolledUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class EnrolmentStatuses
{
    public const string Active = "active";
    public const string Completed = "completed";
    public const string Stopped = "stopped";
}

/// <summary>A one-off send to a tag (email, SMS) or a review request. The recipients are <see cref="MarketingMessage"/> rows.</summary>
public sealed class MarketingBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>One of <see cref="MessageKinds"/>.</summary>
    public string Kind { get; set; } = MessageKinds.Broadcast;

    /// <summary>"email" or "sms".</summary>
    public string Channel { get; set; } = "email";

    public string Tag { get; set; } = "";
    public Guid ContentDraftId { get; set; }
    public Guid? CampaignId { get; set; }
    public string? CampaignName { get; set; }
    public int Sent { get; set; }
    public int Skipped { get; set; }

    /// <summary>True when no email or SMS provider is connected: messages were recorded, not delivered.</summary>
    public bool Simulated { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// One email or SMS to one subscriber. Holds who, when, the outcome and engagement, never the message text.
/// <see cref="DedupeKey"/> is unique, so the same step or content can never go to the same person twice.
/// </summary>
public sealed class MarketingMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>"email" or "sms".</summary>
    public string Channel { get; set; } = "email";

    /// <summary>One of <see cref="MessageKinds"/>.</summary>
    public string Kind { get; set; } = MessageKinds.Broadcast;

    public Guid SubscriberId { get; set; }

    /// <summary>The email address or mobile digits it went to.</summary>
    public string Address { get; set; } = "";

    public Guid ContentDraftId { get; set; }
    public Guid? CampaignId { get; set; }
    public Guid? BatchId { get; set; }
    public Guid? SequenceId { get; set; }
    public Guid? StepId { get; set; }

    /// <summary>"seq:{step}:{subscriber}", "content:{draft}:{channel}:{subscriber}" or "review:{batch}:{subscriber}".</summary>
    public string DedupeKey { get; set; } = "";

    /// <summary>One of <see cref="MessageStatuses"/>.</summary>
    public string Status { get; set; } = MessageStatuses.Pending;

    public string? Error { get; set; }

    /// <summary>Random, for the open pixel and click links. Email only.</summary>
    public string? Token { get; set; }

    /// <summary>The links that were in this email, one per line: clicks may only go to these.</summary>
    public string? Links { get; set; }

    /// <summary>SMS parts (1 or 2).</summary>
    public int Segments { get; set; }

    public string? ProviderId { get; set; }
    public DateTime? FirstOpenUtc { get; set; }
    public int Opens { get; set; }
    public DateTime? FirstClickUtc { get; set; }
    public int Clicks { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? SentUtc { get; set; }
}

public static class MessageKinds
{
    public const string Broadcast = "broadcast";
    public const string Sequence = "sequence";
    public const string ReviewRequest = "review-request";
}

public static class MessageStatuses
{
    public const string Pending = "pending";
    public const string Sent = "sent";

    /// <summary>No provider connected: everything was checked and recorded, nothing left the server.</summary>
    public const string Simulated = "simulated";

    public const string Failed = "failed";

    /// <summary>Counted as gone out (sent or simulated) for "never twice" and results.</summary>
    public static readonly string[] Delivered = [Sent, Simulated];
}

/// <summary>The latest Google rating and reviews for Kavanii's own Google Business Profile, checked daily.</summary>
public sealed class GoogleReviewSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string PlaceId { get; set; } = "";
    public double? Rating { get; set; }
    public int? ReviewCount { get; set; }

    /// <summary>Up to 5 recent reviews as JSON (author, rating, text, when, link), as Places returns them.</summary>
    public string ReviewsJson { get; set; } = "[]";

    public DateTime CheckedUtc { get; set; }
}

/// <summary>One day's spend for one ad campaign on one platform, imported from a CSV export or added by hand. A$.</summary>
public sealed class AdSpendDay
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>One of <see cref="AdPlatforms"/>.</summary>
    public string Platform { get; set; } = AdPlatforms.GoogleAds;

    public DateOnly Date { get; set; }

    /// <summary>The campaign's name in the ad platform.</summary>
    public string AdCampaign { get; set; } = "";

    public decimal Spend { get; set; }
    public long? Impressions { get; set; }
    public long? Clicks { get; set; }

    /// <summary>"import" or "manual". A re-import replaces only imported rows.</summary>
    public string Source { get; set; } = "import";

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Links an ad platform's campaign (by name) to one of our marketing campaigns, so re-imports keep the link.</summary>
public sealed class AdCampaignLink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Platform { get; set; } = AdPlatforms.GoogleAds;
    public string AdCampaign { get; set; } = "";
    public Guid CampaignId { get; set; }
    public string? CampaignName { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

public static class AdPlatforms
{
    public const string GoogleAds = "google-ads";
    public const string LinkedIn = "linkedin";
    public const string Meta = "meta";
    public const string Other = "other";
    public const string Microsoft = "microsoft";
    public static readonly string[] All = [GoogleAds, LinkedIn, Meta, Other, Microsoft];
}

// ---------- EF configuration ----------

public sealed class MarketingSubscriberConfiguration : IEntityTypeConfiguration<MarketingSubscriber>
{
    public void Configure(EntityTypeBuilder<MarketingSubscriber> e)
    {
        e.ToTable("MarketingSubscriber");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200);
        e.Property(x => x.PracticeName).HasMaxLength(300);
        e.Property(x => x.Email).HasMaxLength(254);
        e.Property(x => x.Mobile).HasMaxLength(20);
        e.Property(x => x.Tags).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.EmailConsentSource).HasMaxLength(200);
        e.Property(x => x.SmsConsentSource).HasMaxLength(200);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Email);
        e.HasIndex(x => x.Mobile);
        e.HasIndex(x => x.LeadId);
    }
}

public sealed class MarketingConsentEventConfiguration : IEntityTypeConfiguration<MarketingConsentEvent>
{
    public void Configure(EntityTypeBuilder<MarketingConsentEvent> e)
    {
        e.ToTable("MarketingConsentEvent");
        e.HasKey(x => x.Id);
        e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        e.Property(x => x.Source).HasMaxLength(200).IsRequired();
        e.Property(x => x.RecordedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.SubscriberId, x.RecordedUtc });
    }
}

public sealed class NurtureSequenceConfiguration : IEntityTypeConfiguration<NurtureSequence>
{
    public void Configure(EntityTypeBuilder<NurtureSequence> e)
    {
        e.ToTable("MarketingSequence");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.EnrolTrialState).HasMaxLength(30);
        e.Property(x => x.EnrolTag).HasMaxLength(60);
        e.Property(x => x.EnrolLeadStatus).HasMaxLength(20);
        e.Property(x => x.CampaignName).HasMaxLength(200);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class NurtureStepConfiguration : IEntityTypeConfiguration<NurtureStep>
{
    public void Configure(EntityTypeBuilder<NurtureStep> e)
    {
        e.ToTable("MarketingSequenceStep");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.SequenceId, x.Position }).IsUnique();
    }
}

public sealed class NurtureEnrolmentConfiguration : IEntityTypeConfiguration<NurtureEnrolment>
{
    public void Configure(EntityTypeBuilder<NurtureEnrolment> e)
    {
        e.ToTable("MarketingSequenceEnrolment");
        e.HasKey(x => x.Id);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.StopReason).HasMaxLength(200);
        e.HasIndex(x => new { x.SequenceId, x.SubscriberId }).IsUnique();
        e.HasIndex(x => new { x.Status, x.NextDueUtc });
    }
}

public sealed class MarketingBatchConfiguration : IEntityTypeConfiguration<MarketingBatch>
{
    public void Configure(EntityTypeBuilder<MarketingBatch> e)
    {
        e.ToTable("MarketingBatch");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        e.Property(x => x.Tag).HasMaxLength(60).IsRequired();
        e.Property(x => x.CampaignName).HasMaxLength(200);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.CreatedUtc);
    }
}

public sealed class MarketingMessageConfiguration : IEntityTypeConfiguration<MarketingMessage>
{
    public void Configure(EntityTypeBuilder<MarketingMessage> e)
    {
        e.ToTable("MarketingMessage");
        e.HasKey(x => x.Id);
        e.Property(x => x.Channel).HasMaxLength(10).IsRequired();
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Address).HasMaxLength(254).IsRequired();
        e.Property(x => x.DedupeKey).HasMaxLength(200).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Error).HasMaxLength(500);
        e.Property(x => x.Token).HasMaxLength(64);
        e.Property(x => x.Links).HasMaxLength(20000);
        e.Property(x => x.ProviderId).HasMaxLength(100);
        e.HasIndex(x => x.DedupeKey).IsUnique();
        e.HasIndex(x => x.Token);
        e.HasIndex(x => new { x.SubscriberId, x.Kind, x.CreatedUtc });
        e.HasIndex(x => new { x.CampaignId, x.CreatedUtc });
        e.HasIndex(x => x.BatchId);
    }
}

public sealed class GoogleReviewSnapshotConfiguration : IEntityTypeConfiguration<GoogleReviewSnapshot>
{
    public void Configure(EntityTypeBuilder<GoogleReviewSnapshot> e)
    {
        e.ToTable("MarketingReviewSnapshot");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlaceId).HasMaxLength(300).IsRequired();
        e.Property(x => x.ReviewsJson).HasMaxLength(50000).IsRequired();
        e.HasIndex(x => x.CheckedUtc);
    }
}

public sealed class AdSpendDayConfiguration : IEntityTypeConfiguration<AdSpendDay>
{
    public void Configure(EntityTypeBuilder<AdSpendDay> e)
    {
        e.ToTable("MarketingAdSpend");
        e.HasKey(x => x.Id);
        e.Property(x => x.Platform).HasMaxLength(20).IsRequired();
        e.Property(x => x.AdCampaign).HasMaxLength(300).IsRequired();
        e.Property(x => x.Spend).HasPrecision(14, 2);
        e.Property(x => x.Source).HasMaxLength(10).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Platform, x.Date });
    }
}

public sealed class AdCampaignLinkConfiguration : IEntityTypeConfiguration<AdCampaignLink>
{
    public void Configure(EntityTypeBuilder<AdCampaignLink> e)
    {
        e.ToTable("MarketingAdCampaignLink");
        e.HasKey(x => x.Id);
        e.Property(x => x.Platform).HasMaxLength(20).IsRequired();
        e.Property(x => x.AdCampaign).HasMaxLength(300).IsRequired();
        e.Property(x => x.CampaignName).HasMaxLength(200);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Platform, x.AdCampaign }).IsUnique();
    }
}
