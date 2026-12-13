using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StrategyScorecard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ClickAtUtc",
                table: "WebSession",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Fbclid",
                table: "WebSession",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Gclid",
                table: "WebSession",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PartnerId",
                table: "Promotion",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ActivatedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AdConversions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Event = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OccurredUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ValueDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    Gclid = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Fbclid = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ClickAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdConversions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingChannelPlan",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    SharePercent = table.Column<decimal>(type: "numeric(6,2)", precision: 6, scale: 2, nullable: false),
                    MonthlyBudgetDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingChannelPlan", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "MarketingCostEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Month = table.Column<DateOnly>(type: "date", nullable: false),
                    Channel = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    AmountDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingCostEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingPartners",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ContactEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: true),
                    Terms = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    PayoutCentsPerCustomer = table.Column<long>(type: "bigint", nullable: true),
                    AgreementStart = table.Column<DateOnly>(type: "date", nullable: true),
                    AgreementEnd = table.Column<DateOnly>(type: "date", nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingPartners", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingRoadmapItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Phase = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Owner = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    StartDate = table.Column<DateOnly>(type: "date", nullable: true),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingRoadmapItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingScorecardTargets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    TargetMrrDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    VisitorToTrialPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    ActivationPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    TrialToPaidPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    CostPerTrialMaxDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    CacMaxDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    PaybackMaxMonths = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    MonthlyChurnMaxPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    NrrMinPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    CreditRevenuePerPracticeDollars = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    SalesLedLeadToDemoPercent = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    SalesLedMinPractitioners = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingScorecardTargets", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingStrategyGates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kpi = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Threshold = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    CheckDate = table.Column<DateOnly>(type: "date", nullable: false),
                    OpensPhase = table.Column<int>(type: "integer", nullable: false),
                    Decision = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    DecisionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingStrategyGates", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeMigrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    PracticeName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    FromSystem = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Stage = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Practitioners = table.Column<int>(type: "integer", nullable: true),
                    ContactStaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    ContactName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TargetGoLive = table.Column<DateOnly>(type: "date", nullable: true),
                    Done = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    MigrationCentreUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeMigrations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SatisfactionRatings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    Comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ExternalId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RaterRole = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ReceivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SatisfactionRatings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdConversions_AccountId_Event_Platform",
                table: "AdConversions",
                columns: new[] { "AccountId", "Event", "Platform" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AdConversions_Status",
                table: "AdConversions",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingCostEntries_Month",
                table: "MarketingCostEntries",
                column: "Month");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingPartners_Code",
                table: "MarketingPartners",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PracticeMigrations_AccountId",
                table: "PracticeMigrations",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeMigrations_LeadId",
                table: "PracticeMigrations",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_SatisfactionRatings_AccountId",
                table: "SatisfactionRatings",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SatisfactionRatings_PracticeId_ExternalId",
                table: "SatisfactionRatings",
                columns: new[] { "PracticeId", "ExternalId" },
                unique: true,
                filter: "\"ExternalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SatisfactionRatings_RatedUtc",
                table: "SatisfactionRatings",
                column: "RatedUtc");

            // D1 (13 Dec 2026): plan with the marketing strategy's numbers: 300 paying practices by 31 Dec 2027 and 20% trial
            // to paying. A target someone already changed from the old default (100) is left alone.
            migrationBuilder.Sql(
                "UPDATE \"MarketingGrowthTarget\" SET \"TargetCustomers\" = 300, " +
                "\"TrialToPaidPercent\" = COALESCE(\"TrialToPaidPercent\", 20) WHERE \"Id\" = 1 AND \"TargetCustomers\" = 100;");
            migrationBuilder.Sql(
                "INSERT INTO \"MarketingGrowthTarget\" (\"Id\", \"TargetCustomers\", \"TargetDate\", \"TrialToPaidPercent\", \"UpdatedBy\") " +
                "SELECT 1, 300, '2027-12-31', 20, 'Marketing strategy (13 Dec 2026)' " +
                "WHERE NOT EXISTS (SELECT 1 FROM \"MarketingGrowthTarget\" WHERE \"Id\" = 1);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AdConversions");

            migrationBuilder.DropTable(
                name: "MarketingChannelPlan");

            migrationBuilder.DropTable(
                name: "MarketingCostEntries");

            migrationBuilder.DropTable(
                name: "MarketingPartners");

            migrationBuilder.DropTable(
                name: "MarketingRoadmapItems");

            migrationBuilder.DropTable(
                name: "MarketingScorecardTargets");

            migrationBuilder.DropTable(
                name: "MarketingStrategyGates");

            migrationBuilder.DropTable(
                name: "PracticeMigrations");

            migrationBuilder.DropTable(
                name: "SatisfactionRatings");

            migrationBuilder.DropColumn(
                name: "ClickAtUtc",
                table: "WebSession");

            migrationBuilder.DropColumn(
                name: "Fbclid",
                table: "WebSession");

            migrationBuilder.DropColumn(
                name: "Gclid",
                table: "WebSession");

            migrationBuilder.DropColumn(
                name: "PartnerId",
                table: "Promotion");

            migrationBuilder.DropColumn(
                name: "ActivatedUtc",
                table: "BillingAccount");
        }
    }
}
