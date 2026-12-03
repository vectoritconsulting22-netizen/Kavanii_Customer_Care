using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarketingPhase2 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AdsMode",
                table: "MarketingAutomation",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "approval");

            migrationBuilder.AddColumn<string>(
                name: "AiSalesCallsMode",
                table: "MarketingAutomation",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "advisory");

            migrationBuilder.AddColumn<string>(
                name: "BacklinkOutreachMode",
                table: "MarketingAutomation",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "approval");

            migrationBuilder.AddColumn<string>(
                name: "SocialPublishingMode",
                table: "MarketingAutomation",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "approval");

            migrationBuilder.CreateTable(
                name: "AiVisibilityCrawlerCheck",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Bot = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Allowed = table.Column<bool>(type: "boolean", nullable: true),
                    NamedGroup = table.Column<bool>(type: "boolean", nullable: false),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiVisibilityCrawlerCheck", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiVisibilityLlmsTxt",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Body = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EditedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EditedById = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PublishedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ChangeUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiVisibilityLlmsTxt", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DncrWashResult",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PhoneDigits = table.Column<string>(type: "character varying(15)", maxLength: 15, nullable: false),
                    Registered = table.Column<bool>(type: "boolean", nullable: false),
                    WashedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reference = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    WashedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DncrWashResult", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAbEvents",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TestId = table.Column<Guid>(type: "uuid", nullable: false),
                    VariantKey = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Visitor = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAbEvents", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAbTests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Slug = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Hypothesis = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StartedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WinnerKey = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    DeployedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DeployedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeployChangeUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAbTests", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAdChanges",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CampaignId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CampaignName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Target = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Before = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    After = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    DailyDelta = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Evidence = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    MonthlyEffect = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Origin = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    ProposedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ProposedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AppliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Result = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAdChanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAdsSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    MonthlyBudgetCap = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: true),
                    MinWastedSpend = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    MinWastedClicks = table.Column<int>(type: "integer", nullable: false),
                    AutopilotNegativesPerDay = table.Column<int>(type: "integer", nullable: false),
                    LookbackDays = table.Column<int>(type: "integer", nullable: false),
                    RefreshedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RefreshError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAdsSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingBacklinkOutreach",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BacklinkId = table.Column<Guid>(type: "uuid", nullable: false),
                    Domain = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ContactEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FollowUpsSent = table.Column<int>(type: "integer", nullable: false),
                    NextFollowUpUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RepliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReplyFrom = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    ReplySnippet = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ClosedReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBacklinkOutreach", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingBacklinkOutreachEmail",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OutreachId = table.Column<Guid>(type: "uuid", nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: false),
                    Subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Body = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MessageId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AutoSent = table.Column<bool>(type: "boolean", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBacklinkOutreachEmail", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingBusinessProfilePost",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Location = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Summary = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: false),
                    ActionType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ActionUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PublishedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PlatformName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBusinessProfilePost", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingBusinessProfileReview",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReviewName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Location = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Reviewer = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StarRating = table.Column<int>(type: "integer", nullable: true),
                    Comment = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ReviewedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExistingReply = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ReplyDraft = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ReplyStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    DraftedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DraftedById = table.Column<Guid>(type: "uuid", nullable: true),
                    DraftFromAi = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBusinessProfileReview", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingCompetitorKeyword",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompetitorId = table.Column<Guid>(type: "uuid", nullable: false),
                    Domain = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: true),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SearchVolume = table.Column<int>(type: "integer", nullable: true),
                    Cpc = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingCompetitorKeyword", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingKeywordMetric",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SearchVolume = table.Column<int>(type: "integer", nullable: true),
                    Cpc = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: true),
                    Competition = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    CompetitionIndex = table.Column<int>(type: "integer", nullable: true),
                    MonthlyJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Difficulty = table.Column<int>(type: "integer", nullable: true),
                    Intent = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingKeywordMetric", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingMailchimpCampaign",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    Tag = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    SubjectB = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    MailchimpId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    WebId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    SegmentId = table.Column<long>(type: "bigint", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Recipients = table.Column<int>(type: "integer", nullable: false),
                    EmailsSent = table.Column<int>(type: "integer", nullable: false),
                    Opens = table.Column<int>(type: "integer", nullable: false),
                    UniqueOpens = table.Column<int>(type: "integer", nullable: false),
                    Clicks = table.Column<int>(type: "integer", nullable: false),
                    UniqueClicks = table.Column<int>(type: "integer", nullable: false),
                    Bounces = table.Column<int>(type: "integer", nullable: false),
                    Unsubscribes = table.Column<int>(type: "integer", nullable: false),
                    ReportUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingMailchimpCampaign", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingMailchimpMember",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SyncedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingMailchimpMember", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingRankCheck",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KeywordId = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Device = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LocationCode = table.Column<int>(type: "integer", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: true),
                    RankAbsolute = table.Column<int>(type: "integer", nullable: true),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Features = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CompetitorsJson = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingRankCheck", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingReviewRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaceId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Rating = table.Column<int>(type: "integer", nullable: false),
                    Text = table.Column<string>(type: "character varying(5000)", maxLength: 5000, nullable: false),
                    When = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Link = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsNew = table.Column<bool>(type: "boolean", nullable: false),
                    Sentiment = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SentimentSource = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SentimentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Replied = table.Column<bool>(type: "boolean", nullable: false),
                    RepliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RepliedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingReviewRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSeoDataCall",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Endpoint = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false),
                    Ok = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSeoDataCall", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSocialComment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PublicationId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PlatformCommentId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Author = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CommentedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReplyStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReplyDraft = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    DraftedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DraftFromAi = table.Column<bool>(type: "boolean", nullable: false),
                    RepliedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RepliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReplyError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSocialComment", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSocialPublication",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StudioItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    PlatformPostId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CommentsCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSocialPublication", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesCallCampaign",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    LeadStatuses = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MaxAttempts = table.Column<int>(type: "integer", nullable: false),
                    RetryHours = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastDialUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesCallCampaign", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesCallSignOff",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SignedById = table.Column<Guid>(type: "uuid", nullable: false),
                    SignedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SignerRole = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SpamAct = table.Column<bool>(type: "boolean", nullable: false),
                    DoNotCallRegisterAct = table.Column<bool>(type: "boolean", nullable: false),
                    TelemarketingStandard = table.Column<bool>(type: "boolean", nullable: false),
                    CallingHours = table.Column<bool>(type: "boolean", nullable: false),
                    RecordingNotice = table.Column<bool>(type: "boolean", nullable: false),
                    ScriptReviewed = table.Column<bool>(type: "boolean", nullable: false),
                    ScriptVersion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SignedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevokedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    RevokeReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesCallSignOff", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAbVariants",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TestId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Body = table.Column<string>(type: "character varying(30000)", maxLength: 30000, nullable: false),
                    Path = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PublishedUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedChangeUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAbVariants", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MarketingAbVariants_MarketingAbTests_TestId",
                        column: x => x.TestId,
                        principalTable: "MarketingAbTests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SalesCallTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    BlockedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastCallId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Step = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Answers = table.Column<string>(type: "character varying(3000)", maxLength: 3000, nullable: true),
                    Summary = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    SummarisedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesCallTarget", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalesCallTarget_SalesCallCampaign_CampaignId",
                        column: x => x.CampaignId,
                        principalTable: "SalesCallCampaign",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiVisibilityCrawlerCheck_SiteUrl_Bot",
                table: "AiVisibilityCrawlerCheck",
                columns: new[] { "SiteUrl", "Bot" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiVisibilityLlmsTxt_UpdatedUtc",
                table: "AiVisibilityLlmsTxt",
                column: "UpdatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DncrWashResult_ExpiresUtc",
                table: "DncrWashResult",
                column: "ExpiresUtc");

            migrationBuilder.CreateIndex(
                name: "IX_DncrWashResult_PhoneDigits",
                table: "DncrWashResult",
                column: "PhoneDigits",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAbEvents_TestId_VariantKey_Kind",
                table: "MarketingAbEvents",
                columns: new[] { "TestId", "VariantKey", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAbEvents_TestId_Visitor_Kind",
                table: "MarketingAbEvents",
                columns: new[] { "TestId", "Visitor", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAbTests_Status",
                table: "MarketingAbTests",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAbVariants_TestId_Key",
                table: "MarketingAbVariants",
                columns: new[] { "TestId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAdChanges_SourceKey",
                table: "MarketingAdChanges",
                column: "SourceKey");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAdChanges_Status_ProposedUtc",
                table: "MarketingAdChanges",
                columns: new[] { "Status", "ProposedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBacklinkOutreach_BacklinkId",
                table: "MarketingBacklinkOutreach",
                column: "BacklinkId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBacklinkOutreach_ContactEmail",
                table: "MarketingBacklinkOutreach",
                column: "ContactEmail");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBacklinkOutreach_Status_NextFollowUpUtc",
                table: "MarketingBacklinkOutreach",
                columns: new[] { "Status", "NextFollowUpUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBacklinkOutreachEmail_MessageId",
                table: "MarketingBacklinkOutreachEmail",
                column: "MessageId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBacklinkOutreachEmail_OutreachId_Step",
                table: "MarketingBacklinkOutreachEmail",
                columns: new[] { "OutreachId", "Step" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBusinessProfilePost_Status_CreatedUtc",
                table: "MarketingBusinessProfilePost",
                columns: new[] { "Status", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBusinessProfileReview_ReviewName",
                table: "MarketingBusinessProfileReview",
                column: "ReviewName",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingCompetitorKeyword_CompetitorId_Keyword",
                table: "MarketingCompetitorKeyword",
                columns: new[] { "CompetitorId", "Keyword" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingKeywordMetric_Keyword",
                table: "MarketingKeywordMetric",
                column: "Keyword",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMailchimpCampaign_CreatedUtc",
                table: "MarketingMailchimpCampaign",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMailchimpCampaign_MailchimpId",
                table: "MarketingMailchimpCampaign",
                column: "MailchimpId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMailchimpMember_Email",
                table: "MarketingMailchimpMember",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMailchimpMember_SubscriberId",
                table: "MarketingMailchimpMember",
                column: "SubscriberId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingRankCheck_KeywordId_Device_Date",
                table: "MarketingRankCheck",
                columns: new[] { "KeywordId", "Device", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingReviewRecord_FirstSeenUtc",
                table: "MarketingReviewRecord",
                column: "FirstSeenUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingReviewRecord_PlaceId_Key",
                table: "MarketingReviewRecord",
                columns: new[] { "PlaceId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSeoDataCall_Utc",
                table: "MarketingSeoDataCall",
                column: "Utc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSocialComment_Channel_PlatformCommentId",
                table: "MarketingSocialComment",
                columns: new[] { "Channel", "PlatformCommentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSocialComment_ReplyStatus_CommentedUtc",
                table: "MarketingSocialComment",
                columns: new[] { "ReplyStatus", "CommentedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSocialPublication_StudioItemId",
                table: "MarketingSocialPublication",
                column: "StudioItemId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesCallCampaign_Status",
                table: "SalesCallCampaign",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_SalesCallSignOff_SignedUtc",
                table: "SalesCallSignOff",
                column: "SignedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_SalesCallTarget_CampaignId_LeadId",
                table: "SalesCallTarget",
                columns: new[] { "CampaignId", "LeadId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesCallTarget_LastCallId",
                table: "SalesCallTarget",
                column: "LastCallId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesCallTarget_State_NextAttemptUtc",
                table: "SalesCallTarget",
                columns: new[] { "State", "NextAttemptUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiVisibilityCrawlerCheck");

            migrationBuilder.DropTable(
                name: "AiVisibilityLlmsTxt");

            migrationBuilder.DropTable(
                name: "DncrWashResult");

            migrationBuilder.DropTable(
                name: "MarketingAbEvents");

            migrationBuilder.DropTable(
                name: "MarketingAbVariants");

            migrationBuilder.DropTable(
                name: "MarketingAdChanges");

            migrationBuilder.DropTable(
                name: "MarketingAdsSettings");

            migrationBuilder.DropTable(
                name: "MarketingBacklinkOutreach");

            migrationBuilder.DropTable(
                name: "MarketingBacklinkOutreachEmail");

            migrationBuilder.DropTable(
                name: "MarketingBusinessProfilePost");

            migrationBuilder.DropTable(
                name: "MarketingBusinessProfileReview");

            migrationBuilder.DropTable(
                name: "MarketingCompetitorKeyword");

            migrationBuilder.DropTable(
                name: "MarketingKeywordMetric");

            migrationBuilder.DropTable(
                name: "MarketingMailchimpCampaign");

            migrationBuilder.DropTable(
                name: "MarketingMailchimpMember");

            migrationBuilder.DropTable(
                name: "MarketingRankCheck");

            migrationBuilder.DropTable(
                name: "MarketingReviewRecord");

            migrationBuilder.DropTable(
                name: "MarketingSeoDataCall");

            migrationBuilder.DropTable(
                name: "MarketingSocialComment");

            migrationBuilder.DropTable(
                name: "MarketingSocialPublication");

            migrationBuilder.DropTable(
                name: "SalesCallSignOff");

            migrationBuilder.DropTable(
                name: "SalesCallTarget");

            migrationBuilder.DropTable(
                name: "MarketingAbTests");

            migrationBuilder.DropTable(
                name: "SalesCallCampaign");

            migrationBuilder.DropColumn(
                name: "AdsMode",
                table: "MarketingAutomation");

            migrationBuilder.DropColumn(
                name: "AiSalesCallsMode",
                table: "MarketingAutomation");

            migrationBuilder.DropColumn(
                name: "BacklinkOutreachMode",
                table: "MarketingAutomation");

            migrationBuilder.DropColumn(
                name: "SocialPublishingMode",
                table: "MarketingAutomation");
        }
    }
}
