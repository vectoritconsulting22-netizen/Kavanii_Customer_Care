using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// A marketing campaign brief (shown as "Campaign" in the app; the older <see cref="MarketingCampaign"/> is an email
/// send). Lifecycle: draft, submitted, approved or rejected, and archived (kept for history). <see cref="Paused"/> is
/// separate from the status: a paused campaign keeps its approval but no new content, scheduling or queueing happens.
/// <para>
/// Approval rule: someone other than the person who submitted it must approve it, unless the approver is an Admin or
/// Platform Owner. Editing the brief after it's submitted or approved sends it back to draft (it must be approved again).
/// </para>
/// </summary>
public sealed class MarketingProgram
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Objective { get; set; }

    /// <summary>The product or offer being promoted.</summary>
    public string? Offer { get; set; }

    /// <summary>Audience or segment, free text (businesses only, never patient data).</summary>
    public string? Audience { get; set; }

    /// <summary>Budget in AUD, zero or more.</summary>
    public decimal? Budget { get; set; }

    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string? TargetConversion { get; set; }
    public string? CallToAction { get; set; }

    /// <summary>http or https only.</summary>
    public string? LandingUrl { get; set; }

    public Guid? OwnerId { get; set; }

    /// <summary>Comma-separated <see cref="StudioChannels"/>.</summary>
    public string Channels { get; set; } = "";

    /// <summary>One of <see cref="ProgramStatuses"/>.</summary>
    public string Status { get; set; } = ProgramStatuses.Draft;

    public bool Paused { get; set; }
    public string? PausedReason { get; set; }
    public DateTime? PausedUtc { get; set; }

    /// <summary>The graphic shared by the campaign's content package.</summary>
    public Guid? ImageId { get; set; }

    /// <summary>
    /// How the campaign's content is made, one of <see cref="ContentModes"/>; null = chosen each time a package is made.
    /// </summary>
    public string? ContentMode { get; set; }

    /// <summary>The campaign plan (key messages, timeline, ideas per channel). AI-drafted campaigns start with one.</summary>
    public string? Plan { get; set; }

    /// <summary>What the AI graphic should show (used for "Fully AI" packages).</summary>
    public string? ImagePrompt { get; set; }

    /// <summary>AI drafted the brief from a goal. It still has to be reviewed, submitted and approved like any other.</summary>
    public bool AiDrafted { get; set; }

    public Guid? SubmittedById { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTime? SubmittedUtc { get; set; }
    public Guid? ApprovedById { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? RejectedReason { get; set; }
    public DateTime? ArchivedUtc { get; set; }
    public Guid CreatedById { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public IReadOnlyList<string> ChannelList() =>
        Channels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

public static class ProgramStatuses
{
    public const string Draft = "draft";
    public const string Submitted = "submitted";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Archived = "archived";
    public static readonly string[] All = [Draft, Submitted, Approved, Rejected, Archived];
}

public static class StudioChannels
{
    public const string LinkedIn = "linkedin";
    public const string Facebook = "facebook";
    public const string Instagram = "instagram";
    public const string Email = "email";
    public const string LandingPage = "landing-page";
    public const string Ads = "ads";
    public const string SeoArticle = "seo-article";
    public const string Sms = "sms";
    public static readonly string[] All = [LinkedIn, Facebook, Instagram, Email, LandingPage, Ads, SeoArticle, Sms];

    public static string Label(string channel) => channel switch
    {
        LinkedIn => "LinkedIn",
        Facebook => "Facebook",
        Instagram => "Instagram",
        Email => "email",
        LandingPage => "landing page",
        Ads => "ads",
        SeoArticle => "SEO article",
        Sms => "SMS",
        _ => channel,
    };
}

/// <summary>Who wrote the copy.</summary>
public static class CopySources
{
    public const string User = "user";
    public const string Ai = "ai";
    public static readonly string[] All = [User, Ai];
}

/// <summary>Where the graphic came from.</summary>
public static class ImageSources
{
    public const string User = "user";
    public const string Ai = "ai";
    public const string Default = "default";
    public const string None = "none";
    public static readonly string[] All = [User, Ai, Default, None];
}

/// <summary>How a campaign's content is made.</summary>
public static class ContentModes
{
    /// <summary>AI writes the copy and makes the graphic.</summary>
    public const string AiFull = "ai-full";

    /// <summary>You supply the graphic (media library); AI writes the copy.</summary>
    public const string AiText = "ai-text";

    /// <summary>You write the copy and bring the graphic (or use the default one). No AI.</summary>
    public const string Manual = "manual";

    public static readonly string[] All = [AiFull, AiText, Manual];

    public static string Label(string? mode) => mode switch
    {
        AiFull => "Fully AI (copy and graphics)",
        AiText => "Your graphics, AI copy",
        Manual => "Fully manual",
        _ => "Choose each time",
    };

    /// <summary>The copy and image sources a mode gives, or why a requested pair doesn't fit the mode.</summary>
    public static (string Copy, string Image, string? Problem) Resolve(string? mode, string? copy, string? image, bool hasImage)
    {
        switch (mode)
        {
            case AiFull:
                if ((copy ?? CopySources.Ai) != CopySources.Ai || (image ?? ImageSources.Ai) != ImageSources.Ai)
                    return ("", "", "This campaign is set to Fully AI: AI writes the copy and makes the graphic. Change the campaign's content mode to do it another way.");
                return (CopySources.Ai, ImageSources.Ai, null);
            case AiText:
                if ((copy ?? CopySources.Ai) != CopySources.Ai || (image ?? ImageSources.User) != ImageSources.User)
                    return ("", "", "This campaign is set to Your graphics, AI copy: choose a graphic from the media library and AI writes the copy.");
                return (CopySources.Ai, ImageSources.User, null);
            case Manual:
                if ((copy ?? CopySources.User) != CopySources.User || image == ImageSources.Ai)
                    return ("", "", "This campaign is set to Fully manual: you write the copy and bring the graphic. No AI is used.");
                return (CopySources.User, image ?? (hasImage ? ImageSources.User : ImageSources.Default), null);
            default:
                return (copy ?? CopySources.User, image ?? ImageSources.Default, null);
        }
    }
}

public static class StudioModes
{
    public const string User = "user";
    public const string Hybrid = "hybrid";
    public const string FullAi = "full-ai";

    /// <summary>User: you write and bring the graphic. Full AI: AI writes and designs. Hybrid: anything in between.</summary>
    public static string For(string copySource, string imageSource) =>
        copySource == CopySources.Ai
            ? imageSource == ImageSources.Ai ? FullAi : Hybrid
            : imageSource == ImageSources.Ai ? Hybrid : User;
}

/// <summary>One channel's draft in a campaign's content package.</summary>
public sealed class StudioItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProgramId { get; set; }

    /// <summary>One of <see cref="StudioChannels"/>.</summary>
    public string Channel { get; set; } = StudioChannels.LinkedIn;

    /// <summary>One of <see cref="CopySources"/>. User copy is stored verbatim and never replaced by AI.</summary>
    public string CopySource { get; set; } = CopySources.User;

    /// <summary>One of <see cref="ImageSources"/>.</summary>
    public string ImageSource { get; set; } = ImageSources.None;

    /// <summary>The person asked AI for suggestions on their own copy.</summary>
    public bool AiSuggest { get; set; }

    /// <summary>AI's suggestions for user-written copy (never applied automatically).</summary>
    public string? AiSuggestion { get; set; }

    public string? Headline { get; set; }
    public string? Body { get; set; }
    public string? ShortBody { get; set; }

    /// <summary>Space-separated hashtags, each starting with #.</summary>
    public string? Hashtags { get; set; }

    public string? Cta { get; set; }

    /// <summary>Overrides the campaign's landing URL. Tracking parameters are added when shown or queued.</summary>
    public string? LandingUrl { get; set; }

    /// <summary>Boosted or paid placement (changes utm_medium for social).</summary>
    public bool Paid { get; set; }

    // SEO article
    public string? TargetKeyword { get; set; }
    public string? PageTitle { get; set; }
    public string? MetaDescription { get; set; }

    /// <summary>Headings, one per line.</summary>
    public string? Headings { get; set; }

    /// <summary>Internal links, one per line.</summary>
    public string? InternalLinks { get; set; }

    public Guid? ImageId { get; set; }

    /// <summary>One of <see cref="StudioItemStatuses"/>.</summary>
    public string Status { get; set; } = StudioItemStatuses.Draft;

    public int Version { get; set; } = 1;
    public Guid? SubmittedById { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTime? SubmittedUtc { get; set; }
    public Guid? ApprovedById { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? RejectedReason { get; set; }
    public DateTime? ScheduledUtc { get; set; }
    public DateTime? QueuedUtc { get; set; }
    public string? QueuedBy { get; set; }

    /// <summary>Blog posts and landing pages: where it went live on the website (or its pull request), once published.</summary>
    public string? PublishedUrl { get; set; }

    /// <summary>The GitHub commit or pull request.</summary>
    public string? PublishedChangeUrl { get; set; }

    public DateTime? PublishedUtc { get; set; }

    /// <summary>The blog post this social draft was made from ("Make social posts"), if any.</summary>
    public Guid? SourceItemId { get; set; }

    /// <summary>Why the last publish attempt failed (shown on the item; cleared when it works).</summary>
    public string? PublishError { get; set; }
    public Guid CreatedById { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class StudioItemStatuses
{
    public const string Draft = "draft";
    public const string InReview = "in-review";
    public const string Approved = "approved";
    public const string Rejected = "rejected";

    /// <summary>Simulated: an outbound event was recorded in the audit log. Nothing is posted or sent.</summary>
    public const string Queued = "queued";

    /// <summary>Its campaign was archived before it was approved.</summary>
    public const string Cancelled = "cancelled";

    public static readonly string[] All = [Draft, InReview, Approved, Rejected, Queued, Cancelled];
}

/// <summary>An immutable snapshot of a <see cref="StudioItem"/>'s content (generated, created, each edit, submitted, approved).</summary>
public sealed class StudioItemVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ItemId { get; set; }
    public int Version { get; set; }

    /// <summary>"created", "generated", "edited", "regenerated", "image", "submitted" or "approved".</summary>
    public string Kind { get; set; } = "created";

    /// <summary>JSON of <see cref="StudioSnapshot"/>.</summary>
    public string Snapshot { get; set; } = "{}";

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>An image in the media library. Stored in the database; type checked from the bytes.</summary>
public sealed class MarketingImage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string FileName { get; set; } = "";

    /// <summary>Sniffed from the bytes: image/png, image/jpeg, image/gif or image/webp.</summary>
    public string ContentType { get; set; } = "";

    public byte[] Data { get; set; } = [];

    /// <summary>Lower-case hex SHA-256 of <see cref="Data"/>. Unique: identical files are stored once.</summary>
    public string Sha256 { get; set; } = "";

    public long SizeBytes { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public string AltText { get; set; } = "";

    /// <summary>"upload", "ai" or "default".</summary>
    public string Source { get; set; } = MediaSources.Upload;

    /// <summary>For AI images, the prompt used.</summary>
    public string? Prompt { get; set; }

    /// <summary>Made by the demo sample generator, not a real AI model.</summary>
    public bool IsSample { get; set; }

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class MediaSources
{
    public const string Upload = "upload";
    public const string Ai = "ai";
    public const string Default = "default";
}

/// <summary>Content governance for the studio (one row, Id 1), editable by marketing managers.</summary>
public sealed class StudioSettings
{
    public int Id { get; set; } = 1;

    /// <summary>Text every piece of copy must include (except SMS and ads, which are too short). Null = none required.</summary>
    public string? Disclaimer { get; set; }

    /// <summary>Words or phrases that must never appear, one per line.</summary>
    public string? ForbiddenTerms { get; set; }

    /// <summary>More hashtags than this is a warning.</summary>
    public int MaxHashtags { get; set; } = 5;

    /// <summary>The default campaign image. Null = the built-in placeholder.</summary>
    public Guid? DefaultImageId { get; set; }

    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }

    /// <summary>The brand profile the checks also apply (loaded with the settings; not stored here).</summary>
    public BrandProfile? Brand { get; set; }

    public IReadOnlyList<string> ForbiddenList() =>
        (ForbiddenTerms ?? "").Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

// ---------- EF configuration ----------

public sealed class MarketingProgramConfiguration : IEntityTypeConfiguration<MarketingProgram>
{
    public void Configure(EntityTypeBuilder<MarketingProgram> e)
    {
        e.ToTable("MarketingProgram");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Objective).HasMaxLength(2000);
        e.Property(x => x.Offer).HasMaxLength(500);
        e.Property(x => x.Audience).HasMaxLength(1000);
        e.Property(x => x.Budget).HasPrecision(18, 2);
        e.Property(x => x.TargetConversion).HasMaxLength(500);
        e.Property(x => x.CallToAction).HasMaxLength(200);
        e.Property(x => x.LandingUrl).HasMaxLength(500);
        e.Property(x => x.ContentMode).HasMaxLength(20);
        e.Property(x => x.Plan).HasMaxLength(8000);
        e.Property(x => x.ImagePrompt).HasMaxLength(1000);
        e.Property(x => x.Channels).HasMaxLength(200).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.PausedReason).HasMaxLength(500);
        e.Property(x => x.SubmittedByName).HasMaxLength(200);
        e.Property(x => x.ApprovedByName).HasMaxLength(200);
        e.Property(x => x.RejectedReason).HasMaxLength(1000);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.Status, x.UpdatedUtc });
    }
}

public sealed class StudioItemConfiguration : IEntityTypeConfiguration<StudioItem>
{
    public void Configure(EntityTypeBuilder<StudioItem> e)
    {
        e.ToTable("MarketingStudioItem");
        e.HasKey(x => x.Id);
        e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
        e.Property(x => x.CopySource).HasMaxLength(10).IsRequired();
        e.Property(x => x.ImageSource).HasMaxLength(10).IsRequired();
        e.Property(x => x.AiSuggestion).HasMaxLength(4000);
        e.Property(x => x.Headline).HasMaxLength(300);
        e.Property(x => x.Body).HasMaxLength(100000);
        e.Property(x => x.ShortBody).HasMaxLength(1000);
        e.Property(x => x.Hashtags).HasMaxLength(1000);
        e.Property(x => x.Cta).HasMaxLength(200);
        e.Property(x => x.LandingUrl).HasMaxLength(500);
        e.Property(x => x.TargetKeyword).HasMaxLength(200);
        e.Property(x => x.PageTitle).HasMaxLength(300);
        e.Property(x => x.MetaDescription).HasMaxLength(1000);
        e.Property(x => x.Headings).HasMaxLength(4000);
        e.Property(x => x.InternalLinks).HasMaxLength(4000);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.SubmittedByName).HasMaxLength(200);
        e.Property(x => x.ApprovedByName).HasMaxLength(200);
        e.Property(x => x.RejectedReason).HasMaxLength(1000);
        e.Property(x => x.QueuedBy).HasMaxLength(200);
        e.Property(x => x.PublishedUrl).HasMaxLength(500);
        e.Property(x => x.PublishedChangeUrl).HasMaxLength(500);
        e.Property(x => x.PublishError).HasMaxLength(500);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.ProgramId);
        e.HasIndex(x => x.ImageId);
        e.HasIndex(x => x.SourceItemId);
        e.HasIndex(x => new { x.Status, x.UpdatedUtc });
    }
}

public sealed class StudioItemVersionConfiguration : IEntityTypeConfiguration<StudioItemVersion>
{
    public void Configure(EntityTypeBuilder<StudioItemVersion> e)
    {
        e.ToTable("MarketingStudioItemVersion");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
        e.Property(x => x.Snapshot).HasMaxLength(120000).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.ItemId, x.Version, x.Kind });
    }
}

public sealed class MarketingImageConfiguration : IEntityTypeConfiguration<MarketingImage>
{
    public void Configure(EntityTypeBuilder<MarketingImage> e)
    {
        e.ToTable("MarketingImage");
        e.HasKey(x => x.Id);
        e.Property(x => x.FileName).HasMaxLength(200).IsRequired();
        e.Property(x => x.ContentType).HasMaxLength(20).IsRequired();
        e.Property(x => x.Data).IsRequired();
        e.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        e.HasIndex(x => x.Sha256).IsUnique();
        e.Property(x => x.AltText).HasMaxLength(300).IsRequired();
        e.Property(x => x.Source).HasMaxLength(10).IsRequired();
        e.Property(x => x.Prompt).HasMaxLength(1000);
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class StudioSettingsConfiguration : IEntityTypeConfiguration<StudioSettings>
{
    public void Configure(EntityTypeBuilder<StudioSettings> e)
    {
        e.ToTable("MarketingStudioSettings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).ValueGeneratedNever();
        e.Property(x => x.Disclaimer).HasMaxLength(500);
        e.Property(x => x.ForbiddenTerms).HasMaxLength(4000);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
        e.Ignore(x => x.Brand);
    }
}
