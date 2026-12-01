using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Billing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillingAccount",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Interval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Places = table.Column<int>(type: "integer", nullable: false),
                    TrialEndsUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CurrentPeriodEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelAtPeriodEnd = table.Column<bool>(type: "boolean", nullable: false),
                    CancelledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StripeCustomerId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeSubscriptionId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PaymentMethodType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PaymentMethodLabel = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LegacyCouponId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    LegacyAmountOffCents = table.Column<long>(type: "bigint", nullable: true),
                    LegacyPercentOff = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    LegacyPriceUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastKavaniiSyncUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingAccount", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BillingSetting",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingSetting", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "KavaniiOutbox",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    PayloadJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KavaniiOutbox", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Plan",
                columns: table => new
                {
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Practitioners = table.Column<int>(type: "integer", nullable: false),
                    MonthlyExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    AnnualExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    StripeProductId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeMonthlyPriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeAnnualPriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeMonthlyCents = table.Column<long>(type: "bigint", nullable: true),
                    StripeAnnualCents = table.Column<long>(type: "bigint", nullable: true),
                    NeedsSync = table.Column<bool>(type: "boolean", nullable: false),
                    SyncedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Plan", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "StripeEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    EventId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ReceivedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProcessedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StripeEvent", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Plan",
                columns: new[] { "Code", "Active", "AnnualExGstCents", "MonthlyExGstCents", "Name", "NeedsSync", "Practitioners", "SortOrder", "StripeAnnualCents", "StripeAnnualPriceId", "StripeMonthlyCents", "StripeMonthlyPriceId", "StripeProductId", "SyncedUtc" },
                values: new object[,]
                {
                    { "KAV101", true, 40000L, 4000L, "1 practitioner", true, 1, 1, null, null, null, null, null, null },
                    { "KAV102", true, 85000L, 8500L, "Up to 5 practitioners", true, 5, 2, null, null, null, null, null, null },
                    { "KAV105", true, 130000L, 13000L, "Up to 8 practitioners", true, 8, 3, null, null, null, null, null, null },
                    { "KAV106", true, 175000L, 17500L, "Up to 12 practitioners", true, 12, 4, null, null, null, null, null, null },
                    { "KAV107", true, 265000L, 26500L, "Up to 15 practitioners", true, 15, 5, null, null, null, null, null, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_PracticeId",
                table: "BillingAccount",
                column: "PracticeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_Status",
                table: "BillingAccount",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_StripeCustomerId",
                table: "BillingAccount",
                column: "StripeCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_StripeSubscriptionId",
                table: "BillingAccount",
                column: "StripeSubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_KavaniiOutbox_PracticeId",
                table: "KavaniiOutbox",
                column: "PracticeId");

            migrationBuilder.CreateIndex(
                name: "IX_KavaniiOutbox_SentUtc_NextAttemptUtc",
                table: "KavaniiOutbox",
                columns: new[] { "SentUtc", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_StripeEvent_EventId",
                table: "StripeEvent",
                column: "EventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StripeEvent_ReceivedUtc",
                table: "StripeEvent",
                column: "ReceivedUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillingAccount");

            migrationBuilder.DropTable(
                name: "BillingSetting");

            migrationBuilder.DropTable(
                name: "KavaniiOutbox");

            migrationBuilder.DropTable(
                name: "Plan");

            migrationBuilder.DropTable(
                name: "StripeEvent");
        }
    }
}
