using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Knowledge;

/// <summary>
/// A knowledge base article. The words live in <see cref="KbArticleVersion"/> rows; every edit makes a new version and
/// an owner (or an Admin) approves a version before it's published. A published version keeps being served while a
/// newer draft is written and reviewed.
/// </summary>
public sealed class KbArticle
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Unique, lower case, for links (and the customer portal later).</summary>
    public string Slug { get; set; } = "";

    /// <summary>The current version's title, kept here for lists and search.</summary>
    public string Title { get; set; } = "";

    /// <summary>One of <see cref="KbKinds"/>.</summary>
    public string Kind { get; set; } = KbKinds.Guide;

    /// <summary>One of <see cref="KbAudiences"/>. Public articles may be shown on Kavanii's customer portal later.</summary>
    public string Audience { get; set; } = KbAudiences.Staff;

    /// <summary>The part of Kavanii it's about (for a known issue, the module it affects).</summary>
    public string? Module { get; set; }

    public Guid? OwnerId { get; set; }

    public DateTime? ReviewDueUtc { get; set; }

    /// <summary>One of <see cref="KbStatuses"/>: where the latest version is in review.</summary>
    public string Status { get; set; } = KbStatuses.Draft;

    public int CurrentVersion { get; set; }

    /// <summary>The version readers see, or null before the first approval.</summary>
    public int? PublishedVersion { get; set; }

    /// <summary>The published version's title (what Technical staff and, later, customers see).</summary>
    public string? PublishedTitle { get; set; }

    /// <summary>Who submitted the current version for review, while it's in review.</summary>
    public string? ReviewRequestedBy { get; set; }

    /// <summary>A link to Kavanii's existing help guide, instead of copying it.</summary>
    public string? ExternalHelpUrl { get; set; }

    /// <summary>Lower case, comma separated.</summary>
    public string? Tags { get; set; }

    /// <summary>The owner's choice. The AI support agent uses an article only when this is set and it's published.</summary>
    public bool UsableByAi { get; set; }

    /// <summary>For known issues: active or resolved (null for other kinds).</summary>
    public string? IssueState { get; set; }

    /// <summary>Drafted from resolved tickets by <see cref="IKnowledgeDrafter"/>; needs the owner's approval.</summary>
    public bool IsAiDraft { get; set; }

    public int AiSourceTicketCount { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

public sealed class KbArticleVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ArticleId { get; set; }

    public int Version { get; set; }

    public string Title { get; set; } = "";

    /// <summary>Markdown, up to <see cref="KbLimits.Body"/> characters.</summary>
    public string Body { get; set; } = "";

    public string? Summary { get; set; }

    public string? ChangeNote { get; set; }

    public Guid AuthorId { get; set; }

    public string AuthorName { get; set; } = "";

    public DateTime CreatedUtc { get; set; }
}

/// <summary>A decision on one version: approved (and published) or changes requested.</summary>
public sealed class KbApproval
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ArticleId { get; set; }

    public int Version { get; set; }

    /// <summary>Who submitted it for review (null when approved straight from a draft).</summary>
    public string? RequestedBy { get; set; }

    public Guid ApprovedById { get; set; }

    public string ApprovedBy { get; set; } = "";

    /// <summary>approved or changes-requested.</summary>
    public string Decision { get; set; } = KbDecisions.Approved;

    public string? Comment { get; set; }

    public DateTime Utc { get; set; }
}

/// <summary>"This article answered that ticket."</summary>
public sealed class KbTicketLink
{
    public Guid ArticleId { get; set; }

    public Guid TicketId { get; set; }

    public DateTime CreatedUtc { get; set; }
}

public static class KbKinds
{
    public const string Guide = "guide";
    public const string Faq = "faq";
    public const string Troubleshooting = "troubleshooting";
    public const string Video = "video";
    public const string Configuration = "configuration";
    public const string Integration = "integration";
    public const string ReleaseNotes = "release-notes";
    public const string KnownIssue = "known-issue";
    public const string InternalProcedure = "internal-procedure";
    public const string Sales = "sales";
    public const string AiAnswer = "ai-answer";

    public static readonly string[] All =
        [Guide, Faq, Troubleshooting, Video, Configuration, Integration, ReleaseNotes, KnownIssue, InternalProcedure, Sales, AiAnswer];
}

public static class KbAudiences
{
    public const string Public = "public";
    public const string Customers = "customers";
    public const string Staff = "staff";

    public static readonly string[] All = [Public, Customers, Staff];
}

public static class KbStatuses
{
    public const string Draft = "draft";
    public const string InReview = "in-review";
    public const string Published = "published";
    public const string Archived = "archived";

    public static readonly string[] All = [Draft, InReview, Published, Archived];
}

public static class KbIssueStates
{
    public const string Active = "active";
    public const string Resolved = "resolved";
}

public static class KbDecisions
{
    public const string Approved = "approved";
    public const string ChangesRequested = "changes-requested";
}

public static class KbLimits
{
    public const int Title = 200;
    public const int Body = 50_000;
    public const int Summary = 500;
    public const int ChangeNote = 500;
    public const int Module = 100;
    public const int Url = 500;
    public const int Comment = 2000;
    public const int Tags = 500;
    public const int Slug = 120;
}

public static class KbAuditActions
{
    public const string Create = "knowledge.create";
    public const string Edit = "knowledge.edit";
    public const string Submit = "knowledge.submit";
    public const string Approve = "knowledge.approve";
    public const string RequestChanges = "knowledge.request-changes";
    public const string Archive = "knowledge.archive";
    public const string Issue = "knowledge.issue";
    public const string Link = "knowledge.link";
    public const string Draft = "knowledge.draft-from-tickets";
}

public sealed class KbArticleConfiguration : IEntityTypeConfiguration<KbArticle>
{
    public void Configure(EntityTypeBuilder<KbArticle> e)
    {
        e.ToTable("KbArticle");
        e.HasKey(x => x.Id);
        e.Property(x => x.Slug).HasMaxLength(KbLimits.Slug).IsRequired();
        e.HasIndex(x => x.Slug).IsUnique();
        e.Property(x => x.Title).HasMaxLength(KbLimits.Title).IsRequired();
        e.Property(x => x.PublishedTitle).HasMaxLength(KbLimits.Title);
        e.Property(x => x.ReviewRequestedBy).HasMaxLength(200);
        e.Property(x => x.Kind).HasMaxLength(32).IsRequired();
        e.Property(x => x.Audience).HasMaxLength(16).IsRequired();
        e.Property(x => x.Module).HasMaxLength(KbLimits.Module);
        e.Property(x => x.Status).HasMaxLength(16).IsRequired();
        e.Property(x => x.ExternalHelpUrl).HasMaxLength(KbLimits.Url);
        e.Property(x => x.Tags).HasMaxLength(KbLimits.Tags);
        e.Property(x => x.IssueState).HasMaxLength(16);
        e.HasIndex(x => new { x.Status, x.UpdatedUtc });
        e.HasIndex(x => new { x.Kind, x.Module });
        e.HasIndex(x => x.ReviewDueUtc);
    }
}

public sealed class KbArticleVersionConfiguration : IEntityTypeConfiguration<KbArticleVersion>
{
    public void Configure(EntityTypeBuilder<KbArticleVersion> e)
    {
        e.ToTable("KbArticleVersion");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.ArticleId, x.Version }).IsUnique();
        e.Property(x => x.Title).HasMaxLength(KbLimits.Title).IsRequired();
        e.Property(x => x.Body).HasMaxLength(KbLimits.Body).IsRequired();
        e.Property(x => x.Summary).HasMaxLength(KbLimits.Summary);
        e.Property(x => x.ChangeNote).HasMaxLength(KbLimits.ChangeNote);
        e.Property(x => x.AuthorName).HasMaxLength(200).IsRequired();
        e.HasOne<KbArticle>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class KbApprovalConfiguration : IEntityTypeConfiguration<KbApproval>
{
    public void Configure(EntityTypeBuilder<KbApproval> e)
    {
        e.ToTable("KbApproval");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.ArticleId, x.Utc });
        e.Property(x => x.RequestedBy).HasMaxLength(200);
        e.Property(x => x.ApprovedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.Decision).HasMaxLength(32).IsRequired();
        e.Property(x => x.Comment).HasMaxLength(KbLimits.Comment);
        e.HasOne<KbArticle>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class KbTicketLinkConfiguration : IEntityTypeConfiguration<KbTicketLink>
{
    public void Configure(EntityTypeBuilder<KbTicketLink> e)
    {
        e.ToTable("KbTicketLink");
        e.HasKey(x => new { x.ArticleId, x.TicketId });
        e.HasIndex(x => x.TicketId);
        e.HasOne<KbArticle>().WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
    }
}
