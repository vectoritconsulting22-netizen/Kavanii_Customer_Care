using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarketingOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Depth",
                table: "SeoPage",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "InSitemap",
                table: "SeoPage",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "Inlinks",
                table: "SeoPage",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "Fix",
                table: "SeoFinding",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Impact",
                table: "SeoFinding",
                type: "character varying(400)",
                maxLength: 400,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EnrolTrialState",
                table: "MarketingSequence",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ActivitySyncedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OnboardingSteps",
                table: "BillingAccount",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "JobRun",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Job = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Trigger = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StartedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Attempt = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    AlertSent = table.Column<bool>(type: "boolean", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    FinishedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAutomation",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    StopPublishing = table.Column<bool>(type: "boolean", nullable: false),
                    StopOutbound = table.Column<bool>(type: "boolean", nullable: false),
                    StopAds = table.Column<bool>(type: "boolean", nullable: false),
                    StopReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    StoppedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StoppedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WebsitePublishingMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EmailSequencesMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SeoAgentMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AlertEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAutomation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingContentRefresh",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    ContentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    BeforeClicks = table.Column<double>(type: "double precision", nullable: true),
                    BeforeImpressions = table.Column<double>(type: "double precision", nullable: true),
                    BeforePosition = table.Column<double>(type: "double precision", nullable: true),
                    BeforeFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    BeforeTo = table.Column<DateOnly>(type: "date", nullable: true),
                    PeakClicks = table.Column<double>(type: "double precision", nullable: true),
                    RefreshedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RefreshedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    AfterClicks = table.Column<double>(type: "double precision", nullable: true),
                    AfterImpressions = table.Column<double>(type: "double precision", nullable: true),
                    AfterPosition = table.Column<double>(type: "double precision", nullable: true),
                    AfterFrom = table.Column<DateOnly>(type: "date", nullable: true),
                    AfterTo = table.Column<DateOnly>(type: "date", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingContentRefresh", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingKeywordPage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Keyword = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TargetUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RankingUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Position = table.Column<double>(type: "double precision", nullable: true),
                    Impressions = table.Column<double>(type: "double precision", nullable: true),
                    Clicks = table.Column<double>(type: "double precision", nullable: true),
                    PagesShowing = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingKeywordPage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingRecommendation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SourceKey = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Area = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Action = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Evidence = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Impact = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Cost = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Priority = table.Column<int>(type: "integer", nullable: false),
                    AutomationEligible = table.Column<bool>(type: "boolean", nullable: false),
                    RequiresApproval = table.Column<bool>(type: "boolean", nullable: false),
                    Link = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ScheduledForUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingRecommendation", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSearchConsoleRow",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Query = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Page = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Clicks = table.Column<double>(type: "double precision", nullable: false),
                    Impressions = table.Column<double>(type: "double precision", nullable: false),
                    Ctr = table.Column<double>(type: "double precision", nullable: false),
                    Position = table.Column<double>(type: "double precision", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "date", nullable: false),
                    FetchedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSearchConsoleRow", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingUsageCosts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    AiInputPerMillion = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    AiOutputPerMillion = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    ImagePrice = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    SmsPerSegment = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    EmailPerThousand = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    AiCap = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    ImagesCap = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    SmsCap = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    EmailCap = table.Column<decimal>(type: "numeric(12,4)", precision: 12, scale: 4, nullable: true),
                    AlertPercent = table.Column<int>(type: "integer", nullable: false),
                    Alerted = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingUsageCosts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SeoPageSpeed",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SiteId = table.Column<Guid>(type: "uuid", nullable: false),
                    Url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Strategy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: true),
                    LcpMs = table.Column<int>(type: "integer", nullable: true),
                    InpMs = table.Column<int>(type: "integer", nullable: true),
                    Cls = table.Column<decimal>(type: "numeric(6,3)", precision: 6, scale: 3, nullable: true),
                    FieldData = table.Column<bool>(type: "boolean", nullable: false),
                    Overall = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeoPageSpeed", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "StaffRoleDefinition",
                columns: new[] { "Id", "Access", "CreatedUtc", "Description", "IsBuiltIn", "Name", "Permissions", "UpdatedUtc" },
                values: new object[,]
                {
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000008"), ",Marketing,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Runs marketing: approves campaigns and content, sets automation and spending caps, sees revenue.", true, "Marketing manager", ",customers.records:view,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000009"), ",Marketing,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Audits the website, approves SEO fixes and keeps the keyword register. Sees the rest of Marketing.", true, "SEO specialist", ",customers.records:view,knowledge.published:view,marketing.marketing:view,marketing.seo:edit,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000a"), ",Marketing,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Writes and refreshes content, runs the content studio and media library. Sees the rest of Marketing.", true, "Content manager", ",customers.records:view,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,marketing.content:edit,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000b"), ",Sales,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Leads the sales team: trials, the pipeline, assignments, sales calls and revenue.", true, "Sales manager", ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000c"), ",Sales,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Works leads and trials: follow-ups, demos and sales calls. No revenue figures.", true, "Sales rep", ",customers.records:view,customers.dashboard:view,trials.trials:view,trials.trials:edit,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,marketing.marketing:view,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000d"), ",Marketing,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc), "Sees customers, trials, the dashboard, marketing and the knowledge base. Changes nothing.", true, "Read-only", ",customers.records:view,customers.dashboard:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,", new DateTime(2026, 12, 4, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobRun_Job_StartedUtc",
                table: "JobRun",
                columns: new[] { "Job", "StartedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_JobRun_Status",
                table: "JobRun",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingContentRefresh_Status",
                table: "MarketingContentRefresh",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingContentRefresh_Url",
                table: "MarketingContentRefresh",
                column: "Url");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingKeywordPage_Keyword",
                table: "MarketingKeywordPage",
                column: "Keyword",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingRecommendation_SourceKey",
                table: "MarketingRecommendation",
                column: "SourceKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingRecommendation_Status_Priority",
                table: "MarketingRecommendation",
                columns: new[] { "Status", "Priority" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSearchConsoleRow_Period_Query",
                table: "MarketingSearchConsoleRow",
                columns: new[] { "Period", "Query" });

            migrationBuilder.CreateIndex(
                name: "IX_SeoPageSpeed_SiteId_Url",
                table: "SeoPageSpeed",
                columns: new[] { "SiteId", "Url" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobRun");

            migrationBuilder.DropTable(
                name: "MarketingAutomation");

            migrationBuilder.DropTable(
                name: "MarketingContentRefresh");

            migrationBuilder.DropTable(
                name: "MarketingKeywordPage");

            migrationBuilder.DropTable(
                name: "MarketingRecommendation");

            migrationBuilder.DropTable(
                name: "MarketingSearchConsoleRow");

            migrationBuilder.DropTable(
                name: "MarketingUsageCosts");

            migrationBuilder.DropTable(
                name: "SeoPageSpeed");

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000008"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000009"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000a"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000b"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000c"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000d"));

            migrationBuilder.DropColumn(
                name: "Depth",
                table: "SeoPage");

            migrationBuilder.DropColumn(
                name: "InSitemap",
                table: "SeoPage");

            migrationBuilder.DropColumn(
                name: "Inlinks",
                table: "SeoPage");

            migrationBuilder.DropColumn(
                name: "Fix",
                table: "SeoFinding");

            migrationBuilder.DropColumn(
                name: "Impact",
                table: "SeoFinding");

            migrationBuilder.DropColumn(
                name: "EnrolTrialState",
                table: "MarketingSequence");

            migrationBuilder.DropColumn(
                name: "ActivitySyncedUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "OnboardingSteps",
                table: "BillingAccount");
        }
    }
}
