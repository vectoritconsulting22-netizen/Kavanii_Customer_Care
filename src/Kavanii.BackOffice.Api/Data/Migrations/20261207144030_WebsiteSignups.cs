using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class WebsiteSignups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InterestedPlanCode",
                table: "BillingAccount",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WebsiteSignup",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    FirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    LastName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    PracticeName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedInKavaniiUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FirstReminderUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SecondReminderUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ActivatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LandingPage = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UtmSource = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmMedium = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmCampaign = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebsiteSignup", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteSignup_AccountId",
                table: "WebsiteSignup",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteSignup_Email",
                table: "WebsiteSignup",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteSignup_IdempotencyKey",
                table: "WebsiteSignup",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteSignup_Status_NextAttemptUtc",
                table: "WebsiteSignup",
                columns: new[] { "Status", "NextAttemptUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WebsiteSignup");

            migrationBuilder.DropColumn(
                name: "InterestedPlanCode",
                table: "BillingAccount");
        }
    }
}
