using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BlogSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BlogScheduleSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Paused = table.Column<bool>(type: "boolean", nullable: false),
                    ProgramId = table.Column<Guid>(type: "uuid", nullable: true),
                    Days = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    TimeMinutes = table.Column<int>(type: "integer", nullable: false),
                    Cadence = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AnchorDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LeadDays = table.Column<int>(type: "integer", nullable: false),
                    ReminderDays = table.Column<int>(type: "integer", nullable: false),
                    ImageMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MonthlyCap = table.Column<int>(type: "integer", nullable: false),
                    ReminderEmails = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    WebsitePosts = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    WebsitePostsCheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlogScheduleSettings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BlogSlots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SlotUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TopicId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Skipped = table.Column<bool>(type: "boolean", nullable: false),
                    SkippedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Missed = table.Column<bool>(type: "boolean", nullable: false),
                    MovedToSlotId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    DraftedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReminderSentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlogSlots", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BlogTopics",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Keyword = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Notes = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    SimilarTo = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Why = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UsedSlotId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BlogTopics", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BlogSlots_ItemId",
                table: "BlogSlots",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_BlogSlots_SlotUtc",
                table: "BlogSlots",
                column: "SlotUtc",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BlogTopics_Status_Position",
                table: "BlogTopics",
                columns: new[] { "Status", "Position" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BlogScheduleSettings");

            migrationBuilder.DropTable(
                name: "BlogSlots");

            migrationBuilder.DropTable(
                name: "BlogTopics");
        }
    }
}
