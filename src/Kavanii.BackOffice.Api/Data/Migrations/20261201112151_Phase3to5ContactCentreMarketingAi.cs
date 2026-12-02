using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase3to5ContactCentreMarketingAi : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiUsage",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Purpose = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Provider = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    InputTokens = table.Column<int>(type: "integer", nullable: false),
                    OutputTokens = table.Column<int>(type: "integer", nullable: false),
                    Ok = table.Column<bool>(type: "boolean", nullable: false),
                    Error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    Utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiUsage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiVisibilityCheck",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PromptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Engine = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ResultText = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    KavaniiMentioned = table.Column<bool>(type: "boolean", nullable: false),
                    CompetitorsMentioned = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Source = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    RecordedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiVisibilityCheck", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AiVisibilityPrompt",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Specialty = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiVisibilityPrompt", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CallConsent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PhoneDigits = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Consent = table.Column<bool>(type: "boolean", nullable: false),
                    ConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DoNotCall = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallConsent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CallRecord",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TwilioCallSid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AgentCallSid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Direction = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    From = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    To = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeadRef = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RelatedType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    RelatedId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    StaffName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Queue = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    State = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Handler = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    OnHold = table.Column<bool>(type: "boolean", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AnsweredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DurationSeconds = table.Column<int>(type: "integer", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    RecordingSid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    RecordingUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    TranscriptText = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    AiSummary = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: true),
                    Verified = table.Column<bool>(type: "boolean", nullable: false),
                    VerifiedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    MissedSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Competitor",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Website = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Segments = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PricingNotes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Strengths = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Weaknesses = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SourceLinks = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ResearchBrief = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    BriefUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastReviewedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Competitor", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContentDraft",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Brief = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Body = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    TargetKeyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ApproverId = table.Column<Guid>(type: "uuid", nullable: true),
                    ApproverName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PublishedUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PublishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AiDrafted = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentDraft", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ContentVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Body = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentVersion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CustomerHealthSnapshot",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    Band = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PreviousScore = table.Column<int>(type: "integer", nullable: true),
                    Reasons = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    ComputedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerHealthSnapshot", x => x.AccountId);
                });

            migrationBuilder.CreateTable(
                name: "ForecastAssumptions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    MonthlyChurnPercent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    TrialConversionPercent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    NewTrialsPerMonth = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true),
                    AverageNewMrrCents = table.Column<long>(type: "bigint", nullable: true),
                    PriceChangePercent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: true),
                    PriceChangeMonth = table.Column<int>(type: "integer", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ForecastAssumptions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketPlace",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaceId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Suburb = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Postcode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Latitude = table.Column<double>(type: "double precision", nullable: true),
                    Longitude = table.Column<double>(type: "double precision", nullable: true),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Website = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Rating = table.Column<double>(type: "double precision", nullable: true),
                    ReviewCount = table.Column<int>(type: "integer", nullable: true),
                    Types = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SpecialtyGuess = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    LastRefreshedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    MatchedAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    MatchedBy = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketPlace", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingCampaign",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AudienceKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    LeadStatuses = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Specialty = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Suburb = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ScheduledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingCampaign", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingCampaignSend",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    RecipientType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RecipientId = table.Column<Guid>(type: "uuid", nullable: false),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ConsentBasis = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingCampaignSend", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingKeyword",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TargetPage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CurrentPosition = table.Column<double>(type: "double precision", nullable: true),
                    Clicks = table.Column<int>(type: "integer", nullable: true),
                    Impressions = table.Column<int>(type: "integer", nullable: true),
                    LastCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingKeyword", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingKeywordSnapshot",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    KeywordId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Position = table.Column<double>(type: "double precision", nullable: true),
                    Clicks = table.Column<int>(type: "integer", nullable: false),
                    Impressions = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingKeywordSnapshot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingLead",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PlaceId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    PracticeName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContactEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    ContactPhone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PhoneDigits = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Website = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Specialty = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Suburb = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Postcode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Latitude = table.Column<double>(type: "double precision", nullable: true),
                    Longitude = table.Column<double>(type: "double precision", nullable: true),
                    Rating = table.Column<double>(type: "double precision", nullable: true),
                    ReviewCount = table.Column<int>(type: "integer", nullable: true),
                    SizeEstimate = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    ScoreReasons = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ScoreExplanation = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    EmailConsent = table.Column<bool>(type: "boolean", nullable: false),
                    EmailConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EmailConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SmsConsent = table.Column<bool>(type: "boolean", nullable: false),
                    SmsConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SmsConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CallConsent = table.Column<bool>(type: "boolean", nullable: false),
                    CallConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CallConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DoNotCall = table.Column<bool>(type: "boolean", nullable: false),
                    Notes = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    WonUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LinkedAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LastContactedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLead", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSuppression",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Value = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    Source = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSuppression", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesFollowUpDraft",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PracticeName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Subject = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedById = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesFollowUpDraft", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CallAiTurn",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    Turn = table.Column<int>(type: "integer", nullable: false),
                    CallerText = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    AgentText = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallAiTurn", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallAiTurn_CallRecord_CallId",
                        column: x => x.CallId,
                        principalTable: "CallRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CallEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallEvent_CallRecord_CallId",
                        column: x => x.CallId,
                        principalTable: "CallRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CallSms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: true),
                    To = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Body = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    State = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    MessageSid = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Error = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallSms", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallSms_CallRecord_CallId",
                        column: x => x.CallId,
                        principalTable: "CallRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CallVerification",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CallId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    NameConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    AbnConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    AbnUnavailable = table.Column<bool>(type: "boolean", nullable: false),
                    CodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CodeExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CodeTries = table.Column<int>(type: "integer", nullable: false),
                    CodeConfirmed = table.Column<bool>(type: "boolean", nullable: false),
                    CodeSentToMasked = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CallVerification", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CallVerification_CallRecord_CallId",
                        column: x => x.CallId,
                        principalTable: "CallRecord",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiUsage_Purpose_Utc",
                table: "AiUsage",
                columns: new[] { "Purpose", "Utc" });

            migrationBuilder.CreateIndex(
                name: "IX_AiUsage_Utc",
                table: "AiUsage",
                column: "Utc");

            migrationBuilder.CreateIndex(
                name: "IX_AiVisibilityCheck_PromptId_CheckedUtc",
                table: "AiVisibilityCheck",
                columns: new[] { "PromptId", "CheckedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CallAiTurn_CallId_Turn",
                table: "CallAiTurn",
                columns: new[] { "CallId", "Turn" });

            migrationBuilder.CreateIndex(
                name: "IX_CallConsent_PhoneDigits",
                table: "CallConsent",
                column: "PhoneDigits",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CallEvent_CallId_Id",
                table: "CallEvent",
                columns: new[] { "CallId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_AccountId",
                table: "CallRecord",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_AgentCallSid",
                table: "CallRecord",
                column: "AgentCallSid");

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_StaffId",
                table: "CallRecord",
                column: "StaffId");

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_StartedUtc",
                table: "CallRecord",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_State_StartedUtc",
                table: "CallRecord",
                columns: new[] { "State", "StartedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CallRecord_TwilioCallSid",
                table: "CallRecord",
                column: "TwilioCallSid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CallSms_CallId",
                table: "CallSms",
                column: "CallId");

            migrationBuilder.CreateIndex(
                name: "IX_CallVerification_CallId_AccountId",
                table: "CallVerification",
                columns: new[] { "CallId", "AccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ContentDraft_Status_UpdatedUtc",
                table: "ContentDraft",
                columns: new[] { "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ContentVersion_DraftId_Version",
                table: "ContentVersion",
                columns: new[] { "DraftId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CustomerHealthSnapshot_Score",
                table: "CustomerHealthSnapshot",
                column: "Score");

            migrationBuilder.CreateIndex(
                name: "IX_MarketPlace_PlaceId",
                table: "MarketPlace",
                column: "PlaceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketPlace_State_Suburb",
                table: "MarketPlace",
                columns: new[] { "State", "Suburb" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingCampaignSend_CampaignId",
                table: "MarketingCampaignSend",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingKeyword_Keyword",
                table: "MarketingKeyword",
                column: "Keyword",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingKeywordSnapshot_KeywordId_Date",
                table: "MarketingKeywordSnapshot",
                columns: new[] { "KeywordId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_ContactEmail",
                table: "MarketingLead",
                column: "ContactEmail");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_OwnerId",
                table: "MarketingLead",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_PhoneDigits",
                table: "MarketingLead",
                column: "PhoneDigits");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_PlaceId",
                table: "MarketingLead",
                column: "PlaceId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_Status_Score",
                table: "MarketingLead",
                columns: new[] { "Status", "Score" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSuppression_Kind_Value",
                table: "MarketingSuppression",
                columns: new[] { "Kind", "Value" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesFollowUpDraft_AccountId",
                table: "SalesFollowUpDraft",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesFollowUpDraft_Status_CreatedUtc",
                table: "SalesFollowUpDraft",
                columns: new[] { "Status", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiUsage");

            migrationBuilder.DropTable(
                name: "AiVisibilityCheck");

            migrationBuilder.DropTable(
                name: "AiVisibilityPrompt");

            migrationBuilder.DropTable(
                name: "CallAiTurn");

            migrationBuilder.DropTable(
                name: "CallConsent");

            migrationBuilder.DropTable(
                name: "CallEvent");

            migrationBuilder.DropTable(
                name: "CallSms");

            migrationBuilder.DropTable(
                name: "CallVerification");

            migrationBuilder.DropTable(
                name: "Competitor");

            migrationBuilder.DropTable(
                name: "ContentDraft");

            migrationBuilder.DropTable(
                name: "ContentVersion");

            migrationBuilder.DropTable(
                name: "CustomerHealthSnapshot");

            migrationBuilder.DropTable(
                name: "ForecastAssumptions");

            migrationBuilder.DropTable(
                name: "MarketPlace");

            migrationBuilder.DropTable(
                name: "MarketingCampaign");

            migrationBuilder.DropTable(
                name: "MarketingCampaignSend");

            migrationBuilder.DropTable(
                name: "MarketingKeyword");

            migrationBuilder.DropTable(
                name: "MarketingKeywordSnapshot");

            migrationBuilder.DropTable(
                name: "MarketingLead");

            migrationBuilder.DropTable(
                name: "MarketingSuppression");

            migrationBuilder.DropTable(
                name: "SalesFollowUpDraft");

            migrationBuilder.DropTable(
                name: "CallRecord");
        }
    }
}
