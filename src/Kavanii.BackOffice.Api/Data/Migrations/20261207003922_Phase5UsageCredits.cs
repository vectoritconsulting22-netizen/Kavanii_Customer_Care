using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase5UsageCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CreditNotice",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreditType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CycleReference = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Threshold = table.Column<int>(type: "integer", nullable: false),
                    NoticeId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Balance = table.Column<long>(type: "bigint", nullable: false),
                    CycleStartBalance = table.Column<long>(type: "bigint", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    DeliverySummary = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditNotice", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PracticeUsageDay",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    SmsSent = table.Column<int>(type: "integer", nullable: false),
                    PhoneMinutes = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    VideoMinutes = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    SmsUsed = table.Column<long>(type: "bigint", nullable: false),
                    SmsPurchased = table.Column<long>(type: "bigint", nullable: false),
                    SmsAutoTopUp = table.Column<long>(type: "bigint", nullable: false),
                    SmsPromotion = table.Column<long>(type: "bigint", nullable: false),
                    SmsAdjustment = table.Column<long>(type: "bigint", nullable: false),
                    SmsRefunded = table.Column<long>(type: "bigint", nullable: false),
                    SmsClosingBalance = table.Column<long>(type: "bigint", nullable: false),
                    AiUsed = table.Column<long>(type: "bigint", nullable: false),
                    AiPurchased = table.Column<long>(type: "bigint", nullable: false),
                    AiAutoTopUp = table.Column<long>(type: "bigint", nullable: false),
                    AiPromotion = table.Column<long>(type: "bigint", nullable: false),
                    AiAdjustment = table.Column<long>(type: "bigint", nullable: false),
                    AiRefunded = table.Column<long>(type: "bigint", nullable: false),
                    AiClosingBalance = table.Column<long>(type: "bigint", nullable: false),
                    AiNotes = table.Column<long>(type: "bigint", nullable: false),
                    AiDictation = table.Column<long>(type: "bigint", nullable: false),
                    AiReceptionist = table.Column<long>(type: "bigint", nullable: false),
                    AiTelehealthVideo = table.Column<long>(type: "bigint", nullable: false),
                    AiCopilot = table.Column<long>(type: "bigint", nullable: false),
                    AiOther = table.Column<long>(type: "bigint", nullable: false),
                    Purchases = table.Column<int>(type: "integer", nullable: false),
                    PurchaseSubtotalCents = table.Column<long>(type: "bigint", nullable: false),
                    PurchaseGstCents = table.Column<long>(type: "bigint", nullable: false),
                    PurchaseTotalCents = table.Column<long>(type: "bigint", nullable: false),
                    PurchaseRefundedCents = table.Column<long>(type: "bigint", nullable: false),
                    PulledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PracticeUsageDay", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UnitCost",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Value = table.Column<decimal>(type: "numeric(14,6)", precision: 14, scale: 6, nullable: false),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    Note = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitCost", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotice_PracticeId_CreditType_CycleReference_Threshold",
                table: "CreditNotice",
                columns: new[] { "PracticeId", "CreditType", "CycleReference", "Threshold" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditNotice_Status",
                table: "CreditNotice",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeUsageDay_Date",
                table: "PracticeUsageDay",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_PracticeUsageDay_PracticeId_Date",
                table: "PracticeUsageDay",
                columns: new[] { "PracticeId", "Date" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UnitCost_Key_EffectiveFrom",
                table: "UnitCost",
                columns: new[] { "Key", "EffectiveFrom" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CreditNotice");

            migrationBuilder.DropTable(
                name: "PracticeUsageDay");

            migrationBuilder.DropTable(
                name: "UnitCost");
        }
    }
}
