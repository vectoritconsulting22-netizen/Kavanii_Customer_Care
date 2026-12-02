using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MarketingEngageResults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "SourceCampaignId",
                table: "MarketingLead",
                newName: "CampaignId");

            migrationBuilder.AddColumn<DateTime>(
                name: "EngagedUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CampaignId",
                table: "ContentDraft",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "MarketingAdCampaignLink",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AdCampaign = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAdCampaignLink", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingAdSpend",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Platform = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    AdCampaign = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Spend = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    Impressions = table.Column<long>(type: "bigint", nullable: true),
                    Clicks = table.Column<long>(type: "bigint", nullable: true),
                    Source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingAdSpend", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingBatch",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Tag = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Sent = table.Column<int>(type: "integer", nullable: false),
                    Skipped = table.Column<int>(type: "integer", nullable: false),
                    Simulated = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBatch", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingConsentEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Given = table.Column<bool>(type: "boolean", nullable: false),
                    Source = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EffectiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RecordedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingConsentEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingMessage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uuid", nullable: false),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: true),
                    SequenceId = table.Column<Guid>(type: "uuid", nullable: true),
                    StepId = table.Column<Guid>(type: "uuid", nullable: true),
                    DedupeKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Token = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Links = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    Segments = table.Column<int>(type: "integer", nullable: false),
                    ProviderId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FirstOpenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Opens = table.Column<int>(type: "integer", nullable: false),
                    FirstClickUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Clicks = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingMessage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingReviewSnapshot",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaceId = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Rating = table.Column<double>(type: "double precision", nullable: true),
                    ReviewCount = table.Column<int>(type: "integer", nullable: true),
                    ReviewsJson = table.Column<string>(type: "character varying(50000)", maxLength: 50000, nullable: false),
                    CheckedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingReviewSnapshot", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSequence",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EnrolTag = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    EnrolLeadStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CampaignId = table.Column<Guid>(type: "uuid", nullable: true),
                    CampaignName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSequence", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSequenceEnrolment",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SequenceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SubscriberId = table.Column<Guid>(type: "uuid", nullable: false),
                    NextPosition = table.Column<int>(type: "integer", nullable: false),
                    NextDueUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StopReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    EnrolledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSequenceEnrolment", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSequenceStep",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SequenceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Position = table.Column<int>(type: "integer", nullable: false),
                    DelayDays = table.Column<int>(type: "integer", nullable: false),
                    ContentDraftId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSequenceStep", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MarketingSubscriber",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PracticeName = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Mobile = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Tags = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    EmailConsent = table.Column<bool>(type: "boolean", nullable: false),
                    EmailConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EmailConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SmsConsent = table.Column<bool>(type: "boolean", nullable: false),
                    SmsConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SmsConsentSource = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    FirstClickUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastOpenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastClickUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingSubscriber", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_CampaignId",
                table: "MarketingLead",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_ContentDraft_CampaignId",
                table: "ContentDraft",
                column: "CampaignId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAdCampaignLink_Platform_AdCampaign",
                table: "MarketingAdCampaignLink",
                columns: new[] { "Platform", "AdCampaign" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingAdSpend_Platform_Date",
                table: "MarketingAdSpend",
                columns: new[] { "Platform", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingBatch_CreatedUtc",
                table: "MarketingBatch",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingConsentEvent_SubscriberId_RecordedUtc",
                table: "MarketingConsentEvent",
                columns: new[] { "SubscriberId", "RecordedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMessage_BatchId",
                table: "MarketingMessage",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMessage_CampaignId_CreatedUtc",
                table: "MarketingMessage",
                columns: new[] { "CampaignId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMessage_DedupeKey",
                table: "MarketingMessage",
                column: "DedupeKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMessage_SubscriberId_Kind_CreatedUtc",
                table: "MarketingMessage",
                columns: new[] { "SubscriberId", "Kind", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingMessage_Token",
                table: "MarketingMessage",
                column: "Token");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingReviewSnapshot_CheckedUtc",
                table: "MarketingReviewSnapshot",
                column: "CheckedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSequenceEnrolment_SequenceId_SubscriberId",
                table: "MarketingSequenceEnrolment",
                columns: new[] { "SequenceId", "SubscriberId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSequenceEnrolment_Status_NextDueUtc",
                table: "MarketingSequenceEnrolment",
                columns: new[] { "Status", "NextDueUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSequenceStep_SequenceId_Position",
                table: "MarketingSequenceStep",
                columns: new[] { "SequenceId", "Position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSubscriber_Email",
                table: "MarketingSubscriber",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSubscriber_LeadId",
                table: "MarketingSubscriber",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingSubscriber_Mobile",
                table: "MarketingSubscriber",
                column: "Mobile");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketingAdCampaignLink");

            migrationBuilder.DropTable(
                name: "MarketingAdSpend");

            migrationBuilder.DropTable(
                name: "MarketingBatch");

            migrationBuilder.DropTable(
                name: "MarketingConsentEvent");

            migrationBuilder.DropTable(
                name: "MarketingMessage");

            migrationBuilder.DropTable(
                name: "MarketingReviewSnapshot");

            migrationBuilder.DropTable(
                name: "MarketingSequence");

            migrationBuilder.DropTable(
                name: "MarketingSequenceEnrolment");

            migrationBuilder.DropTable(
                name: "MarketingSequenceStep");

            migrationBuilder.DropTable(
                name: "MarketingSubscriber");

            migrationBuilder.DropIndex(
                name: "IX_MarketingLead_CampaignId",
                table: "MarketingLead");

            migrationBuilder.DropIndex(
                name: "IX_ContentDraft_CampaignId",
                table: "ContentDraft");

            migrationBuilder.DropColumn(
                name: "EngagedUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "CampaignId",
                table: "ContentDraft");

            migrationBuilder.RenameColumn(
                name: "CampaignId",
                table: "MarketingLead",
                newName: "SourceCampaignId");
        }
    }
}
