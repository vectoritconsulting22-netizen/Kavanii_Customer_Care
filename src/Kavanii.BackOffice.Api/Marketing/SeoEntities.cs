using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

// The SEO agent (advise-only): registered sites, site audits and findings, AI-drafted page changes for staff to
// approve and export, keyword suggestions, backlink tracking, settings and alerts. Nothing is ever published.

/// <summary>A website staff may audit (the allow-list). Only manage roles add sites.</summary>
public sealed class SeoSite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>Scheme and host, for example https://kavanii.com.au (no path).</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Lower-case host, without a leading "www.".</summary>
    public string Host { get; set; } = "";

    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime? LastAuditUtc { get; set; }
}

public sealed class SeoAuditRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }

    /// <summary>"running", "done" or "failed".</summary>
    public string Status { get; set; } = "running";

    /// <summary>"staff" or "auto".</summary>
    public string Trigger { get; set; } = "staff";

    public string StartedBy { get; set; } = "";
    public bool IsSample { get; set; }
    public int PagesCrawled { get; set; }
    public int FindingsOpen { get; set; }
    public int NewFindings { get; set; }
    public string? Error { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? FinishedUtc { get; set; }
}

/// <summary>What the crawler saw on one page in one run (the "Now" values for recommendations).</summary>
public sealed class SeoPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public Guid SiteId { get; set; }
    public string Url { get; set; } = "";
    public int StatusCode { get; set; }
    public string? Title { get; set; }
    public string? MetaDescription { get; set; }
    public string? H1 { get; set; }
    public int H1Count { get; set; }
    public string? Canonical { get; set; }
    public int WordCount { get; set; }

    /// <summary>The start of the page's visible text, for AI drafts (untrusted).</summary>
    public string? TextSample { get; set; }

    /// <summary>Clicks from the home page (null when no crawled link reaches it).</summary>
    public int? Depth { get; set; }

    /// <summary>Crawled pages that link here.</summary>
    public int Inlinks { get; set; }

    public bool InSitemap { get; set; }
    public bool IsSample { get; set; }
    public DateTime CrawledUtc { get; set; }
}

public static class SeoSeverities
{
    public const string High = "high";
    public const string Medium = "medium";
    public const string Low = "low";
    public static readonly string[] All = [High, Medium, Low];
}

public static class SeoFindingStatuses
{
    public const string Open = "open";
    public const string Dismissed = "dismissed";
    public const string Resolved = "resolved";
    public static readonly string[] All = [Open, Dismissed, Resolved];
}

/// <summary>One problem the audit found. Kept across runs (by <see cref="Key"/>); resolved when it's no longer seen.</summary>
public sealed class SeoFinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }
    public Guid LastRunId { get; set; }

    /// <summary>Check code plus page (and target, for links): one finding per problem.</summary>
    public string Key { get; set; } = "";

    /// <summary>One of <see cref="SeoChecks"/> codes.</summary>
    public string Check { get; set; } = "";

    public string Severity { get; set; } = SeoSeverities.Low;
    public string PageUrl { get; set; } = "";
    public string Message { get; set; } = "";

    /// <summary>What the problem costs the site (from <see cref="SeoCheckGuide"/>).</summary>
    public string? Impact { get; set; }

    /// <summary>How to fix it.</summary>
    public string? Fix { get; set; }

    public string Status { get; set; } = SeoFindingStatuses.Open;
    public string? DismissNote { get; set; }
    public string? DismissedBy { get; set; }
    public DateTime? DismissedUtc { get; set; }
    public bool IsSample { get; set; }
    public DateTime FirstSeenUtc { get; set; }
    public DateTime LastSeenUtc { get; set; }
}

public static class SeoFields
{
    public const string Title = "title";
    public const string MetaDescription = "meta-description";
    public const string H1 = "h1";

    /// <summary>The page's canonical link. Drafted without AI: the fix is always the page's own address.</summary>
    public const string Canonical = "canonical";

    public static readonly string[] All = [Title, MetaDescription, H1, Canonical];
}

public static class SeoRecommendationStatuses
{
    public const string ToReview = "to-review";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public const string Exported = "exported";
    public static readonly string[] All = [ToReview, Approved, Rejected, Exported];
}

/// <summary>A drafted replacement for a page's title, meta description, H1 or canonical link. Advice only: never published.</summary>
public sealed class SeoRecommendation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }
    public string PageUrl { get; set; } = "";

    /// <summary>One of <see cref="SeoFields"/>.</summary>
    public string Field { get; set; } = SeoFields.Title;

    public string? Current { get; set; }
    public string Proposed { get; set; } = "";
    public string? Reason { get; set; }
    public string Status { get; set; } = SeoRecommendationStatuses.ToReview;
    public bool IsSample { get; set; }
    public bool AutoApproved { get; set; }
    public bool Edited { get; set; }
    public string CreatedBy { get; set; } = "";
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime? ExportedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class SeoSuggestionStatuses
{
    public const string Suggested = "suggested";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
    public static readonly string[] All = [Suggested, Approved, Rejected];
}

/// <summary>A keyword idea from brand info or real Search Console queries. Never carries a search volume.</summary>
public sealed class SeoKeywordSuggestion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Lower case, unique.</summary>
    public string Keyword { get; set; } = "";

    /// <summary>"search-console" or "brand".</summary>
    public string Source { get; set; } = "brand";

    public string? Reason { get; set; }
    public string Status { get; set; } = SeoSuggestionStatuses.Suggested;
    public string? DecidedBy { get; set; }
    public DateTime? DecidedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public static class SeoBacklinkStatuses
{
    public const string Idea = "idea";
    public const string Pursuing = "pursuing";
    public const string Live = "live";
    public const string Lost = "lost";
    public const string Skipped = "skipped";
    public static readonly string[] All = [Idea, Pursuing, Live, Lost, Skipped];
}

/// <summary>A place a link to one of our sites could come from, and what we last saw there.</summary>
public sealed class SeoBacklink
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SiteId { get; set; }

    /// <summary>For generic ideas, the idea code (see SeoBacklinkIdeas); "import" or "staff" otherwise.</summary>
    public string Kind { get; set; } = "staff";

    public string Title { get; set; } = "";
    public string? Guidance { get; set; }

    /// <summary>Lower-case domain of the linking site, when known (dedupe key for imports).</summary>
    public string? Domain { get; set; }

    /// <summary>The page that links (or should link) to us.</summary>
    public string? PageUrl { get; set; }

    public string Status { get; set; } = SeoBacklinkStatuses.Idea;

    /// <summary>"follow", "nofollow", "sponsored", "ugc" (comma separated) when found.</summary>
    public string? Rel { get; set; }

    public string? AnchorText { get; set; }
    public string? LinkTarget { get; set; }

    /// <summary>We paid for (or sponsored) this link: it must be marked rel="sponsored".</summary>
    public bool Paid { get; set; }

    public string? Notes { get; set; }
    public string? LastCheckResult { get; set; }
    public DateTime? FirstSeenUtc { get; set; }
    public DateTime? LastCheckedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class SeoModes
{
    public const string Manual = "manual";
    public const string Auto = "auto";
}

public static class SeoFrequencies
{
    public const string Daily = "daily";
    public const string Weekly = "weekly";
}

public static class SeoDraftPolicies
{
    public const string DraftOnly = "draft-only";

    /// <summary>Only fills titles and meta descriptions that are missing.</summary>
    public const string AutoApproveGaps = "auto-approve-gaps";
}

/// <summary>The SEO agent's switches (one row).</summary>
public sealed class SeoAgentSettings
{
    public static readonly Guid SingletonId = new("5e0a9e17-0000-4000-8000-000000000001");

    public Guid Id { get; set; } = SingletonId;
    public bool Paused { get; set; }
    public string Mode { get; set; } = SeoModes.Manual;
    public string Frequency { get; set; } = SeoFrequencies.Weekly;
    public string DraftPolicy { get; set; } = SeoDraftPolicies.DraftOnly;

    /// <summary>A few lines about the brand (services, who it's for, where), for keyword suggestions.</summary>
    public string? BrandInfo { get; set; }

    public DateTime? LastAutoRunUtc { get; set; }
    public string? LastAutoRunSummary { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime? UpdatedUtc { get; set; }
}

public static class SeoAlertKinds
{
    public const string HighFinding = "high-finding";
    public const string BrokenLink = "broken-link";
    public const string LostBacklink = "lost-backlink";
}

/// <summary>An in-app alert on the SEO overview. Never emailed.</summary>
public sealed class SeoAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = SeoAlertKinds.HighFinding;
    public Guid? SiteId { get; set; }
    public string Message { get; set; } = "";
    public string? Url { get; set; }
    public bool IsSample { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? ReadUtc { get; set; }
    public string? ReadBy { get; set; }
}

// ---------- EF configuration ----------

public sealed class SeoSiteConfiguration : IEntityTypeConfiguration<SeoSite>
{
    public void Configure(EntityTypeBuilder<SeoSite> e)
    {
        e.ToTable("SeoSite");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.BaseUrl).HasMaxLength(300).IsRequired();
        e.Property(x => x.Host).HasMaxLength(253).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.Host).IsUnique();
    }
}

public sealed class SeoAuditRunConfiguration : IEntityTypeConfiguration<SeoAuditRun>
{
    public void Configure(EntityTypeBuilder<SeoAuditRun> e)
    {
        e.ToTable("SeoAuditRun");
        e.HasKey(x => x.Id);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Trigger).HasMaxLength(20).IsRequired();
        e.Property(x => x.StartedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.Error).HasMaxLength(1000);
        e.HasIndex(x => new { x.SiteId, x.StartedUtc });
    }
}

public sealed class SeoPageConfiguration : IEntityTypeConfiguration<SeoPage>
{
    public void Configure(EntityTypeBuilder<SeoPage> e)
    {
        e.ToTable("SeoPage");
        e.HasKey(x => x.Id);
        e.Property(x => x.Url).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Title).HasMaxLength(1000);
        e.Property(x => x.MetaDescription).HasMaxLength(2000);
        e.Property(x => x.H1).HasMaxLength(1000);
        e.Property(x => x.Canonical).HasMaxLength(2000);
        e.Property(x => x.TextSample).HasMaxLength(4000);
        e.HasIndex(x => x.RunId);
        e.HasIndex(x => new { x.SiteId, x.Url });
    }
}

public sealed class SeoFindingConfiguration : IEntityTypeConfiguration<SeoFinding>
{
    public void Configure(EntityTypeBuilder<SeoFinding> e)
    {
        e.ToTable("SeoFinding");
        e.HasKey(x => x.Id);
        e.Property(x => x.Key).HasMaxLength(600).IsRequired();
        e.Property(x => x.Check).HasMaxLength(60).IsRequired();
        e.Property(x => x.Severity).HasMaxLength(10).IsRequired();
        e.Property(x => x.PageUrl).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Message).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Impact).HasMaxLength(400);
        e.Property(x => x.Fix).HasMaxLength(400);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.DismissNote).HasMaxLength(1000);
        e.Property(x => x.DismissedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.SiteId, x.Key }).IsUnique();
        e.HasIndex(x => new { x.SiteId, x.Status, x.Severity });
    }
}

public sealed class SeoRecommendationConfiguration : IEntityTypeConfiguration<SeoRecommendation>
{
    public void Configure(EntityTypeBuilder<SeoRecommendation> e)
    {
        e.ToTable("SeoRecommendation");
        e.HasKey(x => x.Id);
        e.Property(x => x.PageUrl).HasMaxLength(2000).IsRequired();
        e.Property(x => x.Field).HasMaxLength(30).IsRequired();
        e.Property(x => x.Current).HasMaxLength(1000);
        e.Property(x => x.Proposed).HasMaxLength(300).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(1000);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.Property(x => x.DecidedBy).HasMaxLength(200);
        e.HasIndex(x => new { x.SiteId, x.Status });
        e.HasIndex(x => new { x.SiteId, x.PageUrl, x.Field });
    }
}

public sealed class SeoKeywordSuggestionConfiguration : IEntityTypeConfiguration<SeoKeywordSuggestion>
{
    public void Configure(EntityTypeBuilder<SeoKeywordSuggestion> e)
    {
        e.ToTable("SeoKeywordSuggestion");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.Property(x => x.Source).HasMaxLength(30).IsRequired();
        e.Property(x => x.Reason).HasMaxLength(500);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.DecidedBy).HasMaxLength(200);
        e.HasIndex(x => x.Keyword).IsUnique();
    }
}

public sealed class SeoBacklinkConfiguration : IEntityTypeConfiguration<SeoBacklink>
{
    public void Configure(EntityTypeBuilder<SeoBacklink> e)
    {
        e.ToTable("SeoBacklink");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(40).IsRequired();
        e.Property(x => x.Title).HasMaxLength(300).IsRequired();
        e.Property(x => x.Guidance).HasMaxLength(1000);
        e.Property(x => x.Domain).HasMaxLength(253);
        e.Property(x => x.PageUrl).HasMaxLength(2000);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.Rel).HasMaxLength(100);
        e.Property(x => x.AnchorText).HasMaxLength(500);
        e.Property(x => x.LinkTarget).HasMaxLength(2000);
        e.Property(x => x.Notes).HasMaxLength(4000);
        e.Property(x => x.LastCheckResult).HasMaxLength(500);
        e.HasIndex(x => new { x.SiteId, x.Status });
        e.HasIndex(x => new { x.SiteId, x.Domain });
    }
}

public sealed class SeoAgentSettingsConfiguration : IEntityTypeConfiguration<SeoAgentSettings>
{
    public void Configure(EntityTypeBuilder<SeoAgentSettings> e)
    {
        e.ToTable("SeoAgentSettings");
        e.HasKey(x => x.Id);
        e.Property(x => x.Mode).HasMaxLength(20).IsRequired();
        e.Property(x => x.Frequency).HasMaxLength(20).IsRequired();
        e.Property(x => x.DraftPolicy).HasMaxLength(30).IsRequired();
        e.Property(x => x.BrandInfo).HasMaxLength(2000);
        e.Property(x => x.LastAutoRunSummary).HasMaxLength(1000);
        e.Property(x => x.UpdatedBy).HasMaxLength(200);
    }
}

public sealed class SeoAlertConfiguration : IEntityTypeConfiguration<SeoAlert>
{
    public void Configure(EntityTypeBuilder<SeoAlert> e)
    {
        e.ToTable("SeoAlert");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(30).IsRequired();
        e.Property(x => x.Message).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Url).HasMaxLength(2000);
        e.Property(x => x.ReadBy).HasMaxLength(200);
        e.HasIndex(x => new { x.ReadUtc, x.CreatedUtc });
    }
}
