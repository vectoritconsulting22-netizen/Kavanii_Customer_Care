using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// A practice found through Google Places (market research). Businesses only.
/// <para>
/// Google Maps Platform terms: the Place ID may be stored indefinitely; latitude and longitude may be cached for at
/// most 30 consecutive calendar days; other Places content (name, address, phone, rating...) may be cached only as the
/// Service Specific Terms allow. So every field except <see cref="PlaceId"/> carries <see cref="LastRefreshedUtc"/>:
/// a view re-fetches rows older than <see cref="MarketingRules.PlaceCacheDays"/> days when Places is connected, and
/// the daily job clears the cached details of stale rows (keeping only the Place ID and our own customer match).
/// </para>
/// </summary>
public sealed class MarketPlace
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Google's Place ID. Unique. Storable indefinitely.</summary>
    public string PlaceId { get; set; } = "";

    // ---------- Cached Places content (refresh within 30 days) ----------
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? Suburb { get; set; }
    public string? State { get; set; }
    public string? Postcode { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Phone { get; set; }
    public string? Website { get; set; }
    public double? Rating { get; set; }
    public int? ReviewCount { get; set; }

    /// <summary>Google place types, comma separated.</summary>
    public string? Types { get; set; }

    /// <summary>Our guess (physiotherapy, chiropractic...), from the types and name.</summary>
    public string? SpecialtyGuess { get; set; }

    /// <summary>When the cached content was last fetched from Google. Null = cleared (only the Place ID is kept).</summary>
    public DateTime? LastRefreshedUtc { get; set; }

    // ---------- Ours ----------
    public DateTime FirstSeenUtc { get; set; }

    /// <summary>The existing customer (BillingAccount) this place matched, so we never prospect our own customers.</summary>
    public Guid? MatchedAccountId { get; set; }

    public string? MatchedBy { get; set; }

    public Guid? LeadId { get; set; }
}

/// <summary>A competitor of Kavanii, researched by hand. Nothing is browsed or scraped automatically.</summary>
public sealed class Competitor
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Website { get; set; }

    /// <summary>Segments they sell to (for example "physio, chiro, multi-site"), free text.</summary>
    public string? Segments { get; set; }

    public string? PricingNotes { get; set; }
    public string? Strengths { get; set; }
    public string? Weaknesses { get; set; }

    /// <summary>Source links, one per line.</summary>
    public string? SourceLinks { get; set; }

    /// <summary>The last AI research brief (summarised from text staff pasted in), Markdown.</summary>
    public string? ResearchBrief { get; set; }

    public DateTime? BriefUtc { get; set; }
    public DateTime? LastReviewedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>A sales lead: a business (practice) and its business contact. Never patient data.</summary>
public sealed partial class Lead
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>One of <see cref="LeadSources"/>.</summary>
    public string Source { get; set; } = LeadSources.Manual;

    public string? PlaceId { get; set; }
    public string PracticeName { get; set; } = "";
    public string? ContactName { get; set; }

    /// <summary>Business email only, lower case.</summary>
    public string? ContactEmail { get; set; }

    /// <summary>Business phone only, as typed.</summary>
    public string? ContactPhone { get; set; }

    public string? PhoneDigits { get; set; }
    public string? Website { get; set; }
    public string? Specialty { get; set; }
    public string? Suburb { get; set; }
    public string? State { get; set; }
    public string? Postcode { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public double? Rating { get; set; }
    public int? ReviewCount { get; set; }

    /// <summary>One of <see cref="LeadSizes"/>.</summary>
    public string? SizeEstimate { get; set; }

    /// <summary>One of <see cref="LeadStatuses"/>.</summary>
    public string Status { get; set; } = LeadStatuses.New;

    /// <summary>The Sales (or Admin/Platform Owner/Marketing) staff member who owns it.</summary>
    public Guid? OwnerId { get; set; }

    public int Score { get; set; }

    /// <summary>JSON array of {label, points}.</summary>
    public string? ScoreReasons { get; set; }

    public string? ScoreExplanation { get; set; }

    // ---------- Consent (Spam Act 2003 and the Do Not Call Register Act 2006) ----------
    public bool EmailConsent { get; set; }
    public DateTime? EmailConsentUtc { get; set; }
    public string? EmailConsentSource { get; set; }
    public bool SmsConsent { get; set; }
    public DateTime? SmsConsentUtc { get; set; }
    public string? SmsConsentSource { get; set; }
    public bool CallConsent { get; set; }
    public DateTime? CallConsentUtc { get; set; }
    public string? CallConsentSource { get; set; }

    /// <summary>Never call: on the Do Not Call Register or asked us not to.</summary>
    public bool DoNotCall { get; set; }

    public string? Notes { get; set; }

    /// <summary>Set when a sales rep marks the lead won: we wait for the practice to sign up to Kavanii.</summary>
    public DateTime? WonUtc { get; set; }

    /// <summary>The customer (BillingAccount) the lead became, once the sign-up is matched.</summary>
    public Guid? LinkedAccountId { get; set; }

    public DateTime? LastContactedUtc { get; set; }

    /// <summary>The marketing campaign (brief) this lead came from, for results. Null = not attributed.</summary>
    public Guid? CampaignId { get; set; }

    /// <summary>When a marketing email was first clicked by this lead (raises the score).</summary>
    public DateTime? EngagedUtc { get; set; }

    // NextAction / NextActionDueUtc (the owner's follow-up) live in LeadQualification.cs.

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class LeadSources
{
    public const string Places = "places";
    public const string Website = "website";
    public const string Referral = "referral";
    public const string Event = "event";
    public const string Manual = "manual";

    /// <summary>A website chat (made by Kavanii when the chat qualifies, never chosen by staff).</summary>
    public const string Chat = "chat";

    public static readonly string[] All = [Places, Website, Referral, Event, Manual, Chat];
}

public static class LeadStatuses
{
    public const string New = "new";
    public const string Researching = "researching";
    public const string Contacted = "contacted";
    public const string Interested = "interested";
    public const string FollowUp = "follow-up";
    public const string DemoBooked = "demo-booked";
    public const string DemoCompleted = "demo-completed";
    public const string Proposal = "proposal";

    /// <summary>Trial active: the practice has signed up and is trialling Kavanii.</summary>
    public const string Trial = "trial";
    public const string TrialExpired = "trial-expired";
    public const string Won = "won";
    public const string Lost = "lost";
    public const string NotInterested = "not-interested";
    public const string DoNotContact = "do-not-contact";

    /// <summary>In pipeline order.</summary>
    public static readonly string[] All =
    [
        New, Researching, Contacted, Interested, FollowUp, DemoBooked, DemoCompleted, Proposal, Trial, TrialExpired, Won,
        Lost, NotInterested, DoNotContact,
    ];

    /// <summary>Still being worked before a trial (shortlist and pipeline).</summary>
    public static readonly string[] Open = [New, Researching, Contacted, Interested, FollowUp, DemoBooked, DemoCompleted, Proposal, TrialExpired];
}

public static class LeadSizes
{
    public const string Solo = "solo";
    public const string Small = "small";
    public const string Medium = "medium";
    public const string Large = "large";
    public static readonly string[] All = [Solo, Small, Medium, Large];
}

/// <summary>An email address or phone number that has unsubscribed or asked not to be contacted. Never removed by code.</summary>
public sealed class MarketingSuppression
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>"email" or "phone".</summary>
    public string Kind { get; set; } = "email";

    /// <summary>Lower-case email or phone digits.</summary>
    public string Value { get; set; } = "";

    /// <summary>"unsubscribe-link", "staff", "reply".</summary>
    public string Source { get; set; } = "staff";

    public DateTime CreatedUtc { get; set; }
}

public sealed class KeywordTrack
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Keyword { get; set; } = "";
    public string? TargetPage { get; set; }
    public double? CurrentPosition { get; set; }
    public int? Clicks { get; set; }
    public int? Impressions { get; set; }
    public DateTime? LastCheckedUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>One day's Search Console figures for a tracked keyword (stored by MarketingJobs.RunDailyAsync).</summary>
public sealed class KeywordSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid KeywordId { get; set; }
    public DateOnly Date { get; set; }
    public double? Position { get; set; }
    public int Clicks { get; set; }
    public int Impressions { get; set; }
}

/// <summary>A question people might ask an AI assistant, for AI search visibility.</summary>
public sealed class VisibilityPrompt
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Text { get; set; } = "";
    public string? Specialty { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
}

/// <summary>One recorded answer to a prompt, recorded by hand (or later by an approved provider). We never call AI search engines.</summary>
public sealed class VisibilityCheck
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PromptId { get; set; }

    /// <summary>The assistant asked, for example "ChatGPT", "Gemini", "Perplexity", "Copilot".</summary>
    public string Engine { get; set; } = "";

    public string ResultText { get; set; } = "";
    public bool KavaniiMentioned { get; set; }

    /// <summary>Competitor names mentioned, comma separated.</summary>
    public string? CompetitorsMentioned { get; set; }

    /// <summary>"manual" or a provider name.</summary>
    public string Source { get; set; } = "manual";

    public string RecordedBy { get; set; } = "";
    public DateTime CheckedUtc { get; set; }
}

public sealed class ContentDraft
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>One of <see cref="ContentTypes"/>.</summary>
    public string Type { get; set; } = ContentTypes.Blog;

    public string Title { get; set; } = "";
    public string? Brief { get; set; }
    public string Body { get; set; } = "";
    public string? TargetKeyword { get; set; }

    /// <summary>One of <see cref="ContentStatuses"/>.</summary>
    public string Status { get; set; } = ContentStatuses.Draft;

    /// <summary>The author (the person who created it, or asked AI to draft it).</summary>
    public Guid OwnerId { get; set; }

    public string OwnerName { get; set; } = "";
    public Guid? ApproverId { get; set; }
    public string? ApproverName { get; set; }
    public DateTime? ApprovedUtc { get; set; }
    public string? PublishedUrl { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public bool AiDrafted { get; set; }

    /// <summary>The marketing campaign (brief) this content belongs to, for results. Null = not attributed.</summary>
    public Guid? CampaignId { get; set; }

    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Every saved version of a draft's title and body.</summary>
public sealed class ContentVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DraftId { get; set; }
    public int Version { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

public static class ContentTypes
{
    public const string Blog = "blog";
    public const string LandingPage = "landing-page";
    public const string Social = "social";
    public const string Email = "email";
    public const string AdCopy = "ad-copy";
    public const string Sms = "sms";
    public static readonly string[] All = [Blog, LandingPage, Social, Email, AdCopy, Sms];
}

public static class ContentStatuses
{
    public const string Draft = "draft";
    public const string InReview = "in-review";
    public const string Approved = "approved";
    public const string Published = "published";
    public const string Archived = "archived";
    public static readonly string[] All = [Draft, InReview, Approved, Published, Archived];
}

public sealed class MarketingCampaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>One of <see cref="CampaignChannels"/>.</summary>
    public string Channel { get; set; } = CampaignChannels.Email;

    /// <summary>"leads" or "customers".</summary>
    public string AudienceKind { get; set; } = "leads";

    /// <summary>Lead statuses, comma separated (leads audience).</summary>
    public string? LeadStatuses { get; set; }

    public string? Specialty { get; set; }
    public string? State { get; set; }
    public string? Suburb { get; set; }

    /// <summary>Plan code (customers audience).</summary>
    public string? PlanCode { get; set; }

    public DateTime? ScheduledUtc { get; set; }

    /// <summary>One of <see cref="CampaignStatuses"/>.</summary>
    public string Status { get; set; } = CampaignStatuses.Draft;

    public Guid? ContentDraftId { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public static class CampaignChannels
{
    public const string Email = "email";
    public const string Sms = "sms";
    public const string Ads = "ads";
    public const string Social = "social";
    public static readonly string[] All = [Email, Sms, Ads, Social];

    /// <summary>Electronic messages to individuals, covered by the Spam Act 2003.</summary>
    public static bool IsMessage(string channel) => channel is Email or Sms;
}

public static class CampaignStatuses
{
    public const string Draft = "draft";
    public const string Scheduled = "scheduled";

    /// <summary>Recipients recorded, but nothing sent because no sender is configured.</summary>
    public const string Recorded = "recorded";

    public const string Sent = "sent";
    public const string Cancelled = "cancelled";
    public static readonly string[] All = [Draft, Scheduled, Recorded, Sent, Cancelled];
}

/// <summary>One recipient of a campaign. Records who it went (or would have gone) to, never the message text.</summary>
public sealed class CampaignSend
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CampaignId { get; set; }

    /// <summary>"lead" or "contact".</summary>
    public string RecipientType { get; set; } = "lead";

    public Guid RecipientId { get; set; }
    public string Address { get; set; } = "";

    /// <summary>"sent", "not-sent" (no sender configured) or "failed".</summary>
    public string Status { get; set; } = "not-sent";

    public string ConsentBasis { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

// ---------- EF configuration ----------

public sealed class MarketPlaceConfiguration : IEntityTypeConfiguration<MarketPlace>
{
    public void Configure(EntityTypeBuilder<MarketPlace> e)
    {
        e.ToTable("MarketPlace");
        e.HasKey(x => x.Id);
        e.Property(x => x.PlaceId).HasMaxLength(300).IsRequired();
        e.HasIndex(x => x.PlaceId).IsUnique();
        e.Property(x => x.Name).HasMaxLength(300).IsRequired();
        e.Property(x => x.Address).HasMaxLength(500);
        e.Property(x => x.Suburb).HasMaxLength(100);
        e.Property(x => x.State).HasMaxLength(10);
        e.Property(x => x.Postcode).HasMaxLength(10);
        e.Property(x => x.Phone).HasMaxLength(40);
        e.Property(x => x.Website).HasMaxLength(500);
        e.Property(x => x.Types).HasMaxLength(1000);
        e.Property(x => x.SpecialtyGuess).HasMaxLength(60);
        e.Property(x => x.MatchedBy).HasMaxLength(40);
        e.HasIndex(x => new { x.State, x.Suburb });
    }
}

public sealed class CompetitorConfiguration : IEntityTypeConfiguration<Competitor>
{
    public void Configure(EntityTypeBuilder<Competitor> e)
    {
        e.ToTable("Competitor");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Website).HasMaxLength(500);
        e.Property(x => x.Segments).HasMaxLength(500);
        e.Property(x => x.PricingNotes).HasMaxLength(4000);
        e.Property(x => x.Strengths).HasMaxLength(4000);
        e.Property(x => x.Weaknesses).HasMaxLength(4000);
        e.Property(x => x.SourceLinks).HasMaxLength(4000);
        e.Property(x => x.ResearchBrief).HasMaxLength(20000);
    }
}

public sealed class LeadConfiguration : IEntityTypeConfiguration<Lead>
{
    public void Configure(EntityTypeBuilder<Lead> e)
    {
        e.ToTable("MarketingLead");
        e.HasKey(x => x.Id);
        e.Property(x => x.Source).HasMaxLength(20).IsRequired();
        e.Property(x => x.PlaceId).HasMaxLength(300);
        e.Property(x => x.PracticeName).HasMaxLength(300).IsRequired();
        e.Property(x => x.ContactName).HasMaxLength(200);
        e.Property(x => x.ContactEmail).HasMaxLength(254);
        e.Property(x => x.ContactPhone).HasMaxLength(40);
        e.Property(x => x.PhoneDigits).HasMaxLength(20);
        e.Property(x => x.Website).HasMaxLength(500);
        e.Property(x => x.Specialty).HasMaxLength(60);
        e.Property(x => x.Suburb).HasMaxLength(100);
        e.Property(x => x.State).HasMaxLength(10);
        e.Property(x => x.Postcode).HasMaxLength(10);
        e.Property(x => x.SizeEstimate).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ScoreReasons).HasMaxLength(4000);
        e.Property(x => x.ScoreExplanation).HasMaxLength(4000);
        e.Property(x => x.EmailConsentSource).HasMaxLength(200);
        e.Property(x => x.SmsConsentSource).HasMaxLength(200);
        e.Property(x => x.CallConsentSource).HasMaxLength(200);
        e.Property(x => x.Notes).HasMaxLength(4000);
        e.HasIndex(x => x.CampaignId);
        e.HasIndex(x => x.PlaceId);
        e.HasIndex(x => new { x.Status, x.Score });
        e.HasIndex(x => x.OwnerId);
        e.HasIndex(x => x.PhoneDigits);
        e.HasIndex(x => x.ContactEmail);
    }
}

public sealed class MarketingSuppressionConfiguration : IEntityTypeConfiguration<MarketingSuppression>
{
    public void Configure(EntityTypeBuilder<MarketingSuppression> e)
    {
        e.ToTable("MarketingSuppression");
        e.HasKey(x => x.Id);
        e.Property(x => x.Kind).HasMaxLength(10).IsRequired();
        e.Property(x => x.Value).HasMaxLength(254).IsRequired();
        e.Property(x => x.Source).HasMaxLength(40).IsRequired();
        e.HasIndex(x => new { x.Kind, x.Value }).IsUnique();
    }
}

public sealed class KeywordTrackConfiguration : IEntityTypeConfiguration<KeywordTrack>
{
    public void Configure(EntityTypeBuilder<KeywordTrack> e)
    {
        e.ToTable("MarketingKeyword");
        e.HasKey(x => x.Id);
        e.Property(x => x.Keyword).HasMaxLength(200).IsRequired();
        e.Property(x => x.TargetPage).HasMaxLength(500);
        e.HasIndex(x => x.Keyword).IsUnique();
    }
}

public sealed class KeywordSnapshotConfiguration : IEntityTypeConfiguration<KeywordSnapshot>
{
    public void Configure(EntityTypeBuilder<KeywordSnapshot> e)
    {
        e.ToTable("MarketingKeywordSnapshot");
        e.HasKey(x => x.Id);
        e.HasIndex(x => new { x.KeywordId, x.Date }).IsUnique();
    }
}

public sealed class VisibilityPromptConfiguration : IEntityTypeConfiguration<VisibilityPrompt>
{
    public void Configure(EntityTypeBuilder<VisibilityPrompt> e)
    {
        e.ToTable("AiVisibilityPrompt");
        e.HasKey(x => x.Id);
        e.Property(x => x.Text).HasMaxLength(500).IsRequired();
        e.Property(x => x.Specialty).HasMaxLength(60);
    }
}

public sealed class VisibilityCheckConfiguration : IEntityTypeConfiguration<VisibilityCheck>
{
    public void Configure(EntityTypeBuilder<VisibilityCheck> e)
    {
        e.ToTable("AiVisibilityCheck");
        e.HasKey(x => x.Id);
        e.Property(x => x.Engine).HasMaxLength(60).IsRequired();
        e.Property(x => x.ResultText).HasMaxLength(20000).IsRequired();
        e.Property(x => x.CompetitorsMentioned).HasMaxLength(1000);
        e.Property(x => x.Source).HasMaxLength(60).IsRequired();
        e.Property(x => x.RecordedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.PromptId, x.CheckedUtc });
    }
}

public sealed class ContentDraftConfiguration : IEntityTypeConfiguration<ContentDraft>
{
    public void Configure(EntityTypeBuilder<ContentDraft> e)
    {
        e.ToTable("ContentDraft");
        e.HasKey(x => x.Id);
        e.Property(x => x.Type).HasMaxLength(20).IsRequired();
        e.Property(x => x.Title).HasMaxLength(300).IsRequired();
        e.Property(x => x.Brief).HasMaxLength(4000);
        e.Property(x => x.Body).HasMaxLength(100000).IsRequired();
        e.Property(x => x.TargetKeyword).HasMaxLength(200);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.OwnerName).HasMaxLength(200).IsRequired();
        e.Property(x => x.ApproverName).HasMaxLength(200);
        e.Property(x => x.PublishedUrl).HasMaxLength(500);
        e.HasIndex(x => new { x.Status, x.UpdatedUtc });
        e.HasIndex(x => x.CampaignId);
    }
}

public sealed class ContentVersionConfiguration : IEntityTypeConfiguration<ContentVersion>
{
    public void Configure(EntityTypeBuilder<ContentVersion> e)
    {
        e.ToTable("ContentVersion");
        e.HasKey(x => x.Id);
        e.Property(x => x.Title).HasMaxLength(300).IsRequired();
        e.Property(x => x.Body).HasMaxLength(100000).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
        e.HasIndex(x => new { x.DraftId, x.Version }).IsUnique();
    }
}

public sealed class MarketingCampaignConfiguration : IEntityTypeConfiguration<MarketingCampaign>
{
    public void Configure(EntityTypeBuilder<MarketingCampaign> e)
    {
        e.ToTable("MarketingCampaign");
        e.HasKey(x => x.Id);
        e.Property(x => x.Name).HasMaxLength(200).IsRequired();
        e.Property(x => x.Channel).HasMaxLength(20).IsRequired();
        e.Property(x => x.AudienceKind).HasMaxLength(20).IsRequired();
        e.Property(x => x.LeadStatuses).HasMaxLength(200);
        e.Property(x => x.Specialty).HasMaxLength(60);
        e.Property(x => x.State).HasMaxLength(10);
        e.Property(x => x.Suburb).HasMaxLength(100);
        e.Property(x => x.PlanCode).HasMaxLength(20);
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.CreatedBy).HasMaxLength(200).IsRequired();
    }
}

public sealed class CampaignSendConfiguration : IEntityTypeConfiguration<CampaignSend>
{
    public void Configure(EntityTypeBuilder<CampaignSend> e)
    {
        e.ToTable("MarketingCampaignSend");
        e.HasKey(x => x.Id);
        e.Property(x => x.RecipientType).HasMaxLength(20).IsRequired();
        e.Property(x => x.Address).HasMaxLength(254).IsRequired();
        e.Property(x => x.Status).HasMaxLength(20).IsRequired();
        e.Property(x => x.ConsentBasis).HasMaxLength(200).IsRequired();
        e.HasIndex(x => x.CampaignId);
    }
}
