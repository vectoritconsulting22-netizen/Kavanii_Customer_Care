using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class GrowthGapBuild : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "SourceItemId",
                table: "MarketingStudioItem",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Feature",
                table: "MarketingSeoDataCall",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WeeklyReportLastWeek",
                table: "MarketingAutomation",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WeeklyReportRecipients",
                table: "MarketingAutomation",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "WeeklyReportSentUtc",
                table: "MarketingAutomation",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AiOverviewCheck",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PromptId = table.Column<Guid>(type: "uuid", nullable: false),
                    Engine = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SourceLabel = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    HasOverview = table.Column<bool>(type: "boolean", nullable: false),
                    OverviewText = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SourcesJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    KavaniiMentioned = table.Column<bool>(type: "boolean", nullable: false),
                    KavaniiCited = table.Column<bool>(type: "boolean", nullable: false),
                    CompetitorsMentioned = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CompetitorsCited = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiOverviewCheck", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingDraftRankingCheck",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemVersion = table.Column<int>(type: "integer", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    ComparisonUsed = table.Column<bool>(type: "boolean", nullable: false),
                    ComparisonNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ChecksJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    FixesJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    CompareJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    SerpAnalysisId = table.Column<Guid>(type: "uuid", nullable: true),
                    Auto = table.Column<bool>(type: "boolean", nullable: false),
                    CheckedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingDraftRankingCheck", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingJourney",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TriggerKind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    TriggerValue = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExitOnCustomer = table.Column<bool>(type: "boolean", nullable: false),
                    StartKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CopiedFromId = table.Column<Guid>(type: "uuid", nullable: true),
                    TemplateKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingJourney", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingJourneyEnrolment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uuid", nullable: false),
                    CurrentKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    StepEnteredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextRunUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ExitReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Logged = table.Column<int>(type: "integer", nullable: false),
                    EnrolledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingJourneyEnrolment", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingJourneyEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EnrolmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Seq = table.Column<int>(type: "integer", nullable: false),
                    StepKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingJourneyEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingJourneyStep",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JourneyId = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: true),
                    WaitHours = table.Column<int>(type: "integer", nullable: false),
                    TimeoutHours = table.Column<int>(type: "integer", nullable: false),
                    ConditionKind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    ConditionValue = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    RefKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    TaskTitle = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    NextKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    YesKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    NoKey = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingJourneyStep", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingLeadForm",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    Fields = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    ConsentEmailText = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ConsentSmsText = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ThanksMessage = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    RedirectUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Tag = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLeadForm", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingLeadFormSubmission",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FormId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    PageUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    EmailConsent = table.Column<bool>(type: "boolean", nullable: false),
                    SmsConsent = table.Column<bool>(type: "boolean", nullable: false),
                    SubmittedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLeadFormSubmission", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSerpAnalysis",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResultsFound = table.Column<int>(type: "integer", nullable: false),
                    PagesRead = table.Column<int>(type: "integer", nullable: false),
                    MedianWords = table.Column<int>(type: "integer", nullable: true),
                    FaqPages = table.Column<int>(type: "integer", nullable: false),
                    ResultsJson = table.Column<string>(type: "character varying(12000)", maxLength: 12000, nullable: false),
                    TopicsJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSerpAnalysis", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoBacklinkDomain",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SnapshotId = table.Column<Guid>(type: "uuid", nullable: false),
                    Domain = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: true),
                    Backlinks = table.Column<long>(type: "bigint", nullable: false),
                    SpamScore = table.Column<int>(type: "integer", nullable: true),
                    FirstSeen = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LostDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoBacklinkDomain", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoBacklinkSnapshot",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Host = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    TotalBacklinks = table.Column<long>(type: "bigint", nullable: false),
                    ReferringDomains = table.Column<int>(type: "integer", nullable: false),
                    Rank = table.Column<int>(type: "integer", nullable: true),
                    SpamScore = table.Column<int>(type: "integer", nullable: true),
                    NewDomains30 = table.Column<int>(type: "integer", nullable: true),
                    LostDomains30 = table.Column<int>(type: "integer", nullable: true),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoBacklinkSnapshot", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingStudioItem_SourceItemId",
                table: "MarketingStudioItem",
                column: "SourceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_AiOverviewCheck_PromptId_Engine_CheckedUtc",
                table: "AiOverviewCheck",
                columns: new[] { "PromptId", "Engine", "CheckedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingDraftRankingCheck_ItemId",
                table: "MarketingDraftRankingCheck",
                column: "ItemId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourney_Status",
                table: "MarketingJourney",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourneyEnrolment_JourneyId_SubscriberId",
                table: "MarketingJourneyEnrolment",
                columns: new[] { "JourneyId", "SubscriberId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourneyEnrolment_Status_NextRunUtc",
                table: "MarketingJourneyEnrolment",
                columns: new[] { "Status", "NextRunUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourneyEvent_EnrolmentId_Seq",
                table: "MarketingJourneyEvent",
                columns: new[] { "EnrolmentId", "Seq" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourneyEvent_JourneyId_StepKey",
                table: "MarketingJourneyEvent",
                columns: new[] { "JourneyId", "StepKey" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingJourneyStep_JourneyId_Key",
                table: "MarketingJourneyStep",
                columns: new[] { "JourneyId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLeadFormSubmission_FormId_SubmittedUtc",
                table: "MarketingLeadFormSubmission",
                columns: new[] { "FormId", "SubmittedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSerpAnalysis_Keyword",
                table: "MarketingSerpAnalysis",
                column: "Keyword",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeoBacklinkDomain_SnapshotId",
                table: "SeoBacklinkDomain",
                column: "SnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_SeoBacklinkSnapshot_SiteId_Date",
                table: "SeoBacklinkSnapshot",
                columns: new[] { "SiteId", "Date" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiOverviewCheck");

            migrationBuilder.DropTable(
                name: "MarketingDraftRankingCheck");

            migrationBuilder.DropTable(
                name: "MarketingJourney");

            migrationBuilder.DropTable(
                name: "MarketingJourneyEnrolment");

            migrationBuilder.DropTable(
                name: "MarketingJourneyEvent");

            migrationBuilder.DropTable(
                name: "MarketingJourneyStep");

            migrationBuilder.DropTable(
                name: "MarketingLeadForm");

            migrationBuilder.DropTable(
                name: "MarketingLeadFormSubmission");

            migrationBuilder.DropTable(
                name: "MarketingSerpAnalysis");

            migrationBuilder.DropTable(
                name: "SeoBacklinkDomain");

            migrationBuilder.DropTable(
                name: "SeoBacklinkSnapshot");

            migrationBuilder.DropIndex(
                name: "IX_MarketingStudioItem_SourceItemId",
                table: "MarketingStudioItem");

            migrationBuilder.DropColumn(
                name: "SourceItemId",
                table: "MarketingStudioItem");

            migrationBuilder.DropColumn(
                name: "Feature",
                table: "MarketingSeoDataCall");

            migrationBuilder.DropColumn(
                name: "WeeklyReportLastWeek",
                table: "MarketingAutomation");

            migrationBuilder.DropColumn(
                name: "WeeklyReportRecipients",
                table: "MarketingAutomation");

            migrationBuilder.DropColumn(
                name: "WeeklyReportSentUtc",
                table: "MarketingAutomation");
        }
    }
}
