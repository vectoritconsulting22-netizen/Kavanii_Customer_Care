using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarketingStudioSeoProspects : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Channel",
                table: "MarketingLead",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CurrentSoftware",
                table: "MarketingLead",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "FirstTouchUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "HandedOverUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "IntentDemoRequests",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "IntentEmailClicks",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "IntentReplies",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "IntentWebsiteForms",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LandingPage",
                table: "MarketingLead",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastIntentUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MqlUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NextAction",
                table: "MarketingLead",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextActionDueUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Referrer",
                table: "MarketingLead",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceCampaignId",
                table: "MarketingLead",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SqlUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Stage",
                table: "MarketingLead",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "new");

            migrationBuilder.AddColumn<string>(
                name: "UtmCampaign",
                table: "MarketingLead",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UtmContent",
                table: "MarketingLead",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UtmMedium",
                table: "MarketingLead",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UtmSource",
                table: "MarketingLead",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UtmTerm",
                table: "MarketingLead",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MarketingImage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FileName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Data = table.Column<byte[]>(type: "bytea", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    AltText = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Prompt = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingImage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingLeadBriefing",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    Body = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    AiDrafted = table.Column<bool>(type: "boolean", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    NextAction = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    NextActionDueUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ScoreAtHandover = table.Column<int>(type: "integer", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLeadBriefing", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingLeadEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    LandingPage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Referrer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UtmSource = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmMedium = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmCampaign = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UtmTerm = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UtmContent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLeadEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingProgram",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Objective = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Offer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Audience = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Budget = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: true),
                    TargetConversion = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CallToAction = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LandingUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Channels = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    PausedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PausedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ImageId = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedById = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SubmittedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectedReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ArchivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingProgram", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingProspect",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaceId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Suburb = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Postcode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Latitude = table.Column<double>(type: "double precision", nullable: true),
                    Longitude = table.Column<double>(type: "double precision", nullable: true),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Website = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Specialty = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Rating = table.Column<double>(type: "double precision", nullable: true),
                    ReviewCount = table.Column<int>(type: "integer", nullable: true),
                    SourceName = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SourceUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    RetrievedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ReviewedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReviewedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    PushedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ContactCheck = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ContactCheckNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FoundEmails = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    FoundPhones = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    PagesRead = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ContactCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FilledFromWebsite = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingProspect", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingStudioItem",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CopySource = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    ImageSource = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AiSuggest = table.Column<bool>(type: "boolean", nullable: false),
                    AiSuggestion = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Headline = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Body = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: true),
                    ShortBody = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Hashtags = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Cta = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    LandingUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Paid = table.Column<bool>(type: "boolean", nullable: false),
                    TargetKeyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PageTitle = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    MetaDescription = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Headings = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    InternalLinks = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ImageId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    SubmittedById = table.Column<Guid>(type: "uuid", nullable: true),
                    SubmittedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SubmittedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectedReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ScheduledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QueuedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QueuedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingStudioItem", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingStudioItemVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Snapshot = table.Column<string>(type: "character varying(120000)", maxLength: 120000, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingStudioItemVersion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingStudioSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Disclaimer = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ForbiddenTerms = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    MaxHashtags = table.Column<int>(type: "integer", nullable: false),
                    DefaultImageId = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingStudioSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoAgentSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Frequency = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DraftPolicy = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BrandInfo = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    LastAutoRunUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastAutoRunSummary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoAgentSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoAlert",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: true),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReadUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReadBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoAlert", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoAuditRun",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StartedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    PagesCrawled = table.Column<int>(type: "integer", nullable: false),
                    FindingsOpen = table.Column<int>(type: "integer", nullable: false),
                    NewFindings = table.Column<int>(type: "integer", nullable: false),
                    Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoAuditRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoBacklink",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Guidance = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    PageUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Rel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AnchorText = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LinkTarget = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Paid = table.Column<bool>(type: "boolean", nullable: false),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    LastCheckResult = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoBacklink", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoFinding",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    LastRunId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: false),
                    Check = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    PageUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Message = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DismissNote = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DismissedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DismissedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoFinding", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoKeywordSuggestion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoKeywordSuggestion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoPage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    StatusCode = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    MetaDescription = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    H1 = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    H1Count = table.Column<int>(type: "integer", nullable: false),
                    Canonical = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    WordCount = table.Column<int>(type: "integer", nullable: false),
                    TextSample = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    CrawledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoPage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoRecommendation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageUrl = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Field = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Current = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Proposed = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsSample = table.Column<bool>(type: "boolean", nullable: false),
                    AutoApproved = table.Column<bool>(type: "boolean", nullable: false),
                    Edited = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExportedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoRecommendation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoSite",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastAuditUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoSite", x => x.Id);
                });

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_Stage",
                table: "MarketingLead",
                column: "Stage");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingImage_Sha256",
                table: "MarketingImage",
                column: "Sha256",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLeadBriefing_LeadId_CreatedUtc",
                table: "MarketingLeadBriefing",
                columns: new[] { "LeadId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLeadEvent_LeadId_OccurredUtc",
                table: "MarketingLeadEvent",
                columns: new[] { "LeadId", "OccurredUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingProgram_Status_UpdatedUtc",
                table: "MarketingProgram",
                columns: new[] { "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingProspect_CampaignId_PlaceId",
                table: "MarketingProspect",
                columns: new[] { "CampaignId", "PlaceId" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingProspect_CampaignId_Status",
                table: "MarketingProspect",
                columns: new[] { "CampaignId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingStudioItem_ImageId",
                table: "MarketingStudioItem",
                column: "ImageId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingStudioItem_ProgramId",
                table: "MarketingStudioItem",
                column: "ProgramId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingStudioItem_Status_UpdatedUtc",
                table: "MarketingStudioItem",
                columns: new[] { "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingStudioItemVersion_ItemId_Version_Kind",
                table: "MarketingStudioItemVersion",
                columns: new[] { "ItemId", "Version", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoAlert_ReadUtc_CreatedUtc",
                table: "SeoAlert",
                columns: new[] { "ReadUtc", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoAuditRun_SiteId_StartedUtc",
                table: "SeoAuditRun",
                columns: new[] { "SiteId", "StartedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoBacklink_SiteId_Domain",
                table: "SeoBacklink",
                columns: new[] { "SiteId", "Domain" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoBacklink_SiteId_Status",
                table: "SeoBacklink",
                columns: new[] { "SiteId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoFinding_SiteId_Key",
                table: "SeoFinding",
                columns: new[] { "SiteId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeoFinding_SiteId_Status_Severity",
                table: "SeoFinding",
                columns: new[] { "SiteId", "Status", "Severity" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoKeywordSuggestion_Keyword",
                table: "SeoKeywordSuggestion",
                column: "Keyword",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeoPage_RunId",
                table: "SeoPage",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_SeoPage_SiteId_Url",
                table: "SeoPage",
                columns: new[] { "SiteId", "Url" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoRecommendation_SiteId_PageUrl_Field",
                table: "SeoRecommendation",
                columns: new[] { "SiteId", "PageUrl", "Field" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoRecommendation_SiteId_Status",
                table: "SeoRecommendation",
                columns: new[] { "SiteId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoSite_Host",
                table: "SeoSite",
                column: "Host",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketingImage");

            migrationBuilder.DropTable(
                name: "MarketingLeadBriefing");

            migrationBuilder.DropTable(
                name: "MarketingLeadEvent");

            migrationBuilder.DropTable(
                name: "MarketingProgram");

            migrationBuilder.DropTable(
                name: "MarketingProspect");

            migrationBuilder.DropTable(
                name: "MarketingStudioItem");

            migrationBuilder.DropTable(
                name: "MarketingStudioItemVersion");

            migrationBuilder.DropTable(
                name: "MarketingStudioSettings");

            migrationBuilder.DropTable(
                name: "SeoAgentSettings");

            migrationBuilder.DropTable(
                name: "SeoAlert");

            migrationBuilder.DropTable(
                name: "SeoAuditRun");

            migrationBuilder.DropTable(
                name: "SeoBacklink");

            migrationBuilder.DropTable(
                name: "SeoFinding");

            migrationBuilder.DropTable(
                name: "SeoKeywordSuggestion");

            migrationBuilder.DropTable(
                name: "SeoPage");

            migrationBuilder.DropTable(
                name: "SeoRecommendation");

            migrationBuilder.DropTable(
                name: "SeoSite");

            migrationBuilder.DropIndex(
                name: "IX_MarketingLead_Stage",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "Channel",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "CurrentSoftware",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "FirstTouchUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "HandedOverUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentDemoRequests",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentEmailClicks",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentReplies",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentWebsiteForms",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "LandingPage",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "LastIntentUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "MqlUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "NextAction",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "NextActionDueUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "Referrer",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "SourceCampaignId",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "SqlUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "Stage",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "UtmCampaign",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "UtmContent",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "UtmMedium",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "UtmSource",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "UtmTerm",
                table: "MarketingLead");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");
        }
    }
}
