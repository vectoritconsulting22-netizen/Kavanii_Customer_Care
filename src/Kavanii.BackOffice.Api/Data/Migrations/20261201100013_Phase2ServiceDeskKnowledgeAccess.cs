using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase2ServiceDeskKnowledgeAccess : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "SupportTicket",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AddColumn<string>(
                name: "AssignedTeam",
                table: "SupportTicket",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CsatComment",
                table: "SupportTicket",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CsatInvitedUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "CsatScore",
                table: "SupportTicket",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CsatUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeskCategory",
                table: "SupportTicket",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DuplicateOfId",
                table: "SupportTicket",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Environment",
                table: "SupportTicket",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "production");

            migrationBuilder.AddColumn<DateTime>(
                name: "FirstResponseUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "SupportTicket",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReopenedCount",
                table: "SupportTicket",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolvedUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Severity",
                table: "SupportTicket",
                type: "character varying(2)",
                maxLength: 2,
                nullable: false,
                defaultValue: "s3");

            migrationBuilder.AddColumn<int>(
                name: "SlaPausedMinutes",
                table: "SupportTicket",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "SlaPausedUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SlaResolveDueUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "SlaResponseDueUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TriageReviewedUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "SetStatus",
                table: "SupportMacro",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.CreateTable(
                name: "KbArticle",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Audience = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Module = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReviewDueUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    CurrentVersion = table.Column<int>(type: "integer", nullable: false),
                    PublishedVersion = table.Column<int>(type: "integer", nullable: true),
                    PublishedTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReviewRequestedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ExternalHelpUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Tags = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UsableByAi = table.Column<bool>(type: "boolean", nullable: false),
                    IssueState = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    IsAiDraft = table.Column<bool>(type: "boolean", nullable: false),
                    AiSourceTicketCount = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KbArticle", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PasswordResetRequest",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    KavaniiUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TargetEmail = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    MfaEnabled = table.Column<bool>(type: "boolean", nullable: false),
                    LastLoginUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailedLoginsToday = table.Column<int>(type: "integer", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: true),
                    CallRef = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    RequestedById = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ChecksPassed = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ChecksPassedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EmailCodeHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    EmailCodeExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailedCodeTries = table.Column<int>(type: "integer", nullable: false),
                    RiskFlags = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SignOutAllSessions = table.Column<bool>(type: "boolean", nullable: false),
                    ResetMfa = table.Column<bool>(type: "boolean", nullable: false),
                    EmailChange = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uuid", nullable: true),
                    ApprovedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LinkSentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LinkExpiresUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    KavaniiRequestId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResendOfId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReplacedById = table.Column<Guid>(type: "uuid", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PasswordResetRequest", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportAssignmentDecision",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    RuleId = table.Column<Guid>(type: "uuid", nullable: true),
                    RuleName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ChosenStaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChosenName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Candidates = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportAssignmentDecision", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupportAssignmentDecision_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupportAssignmentRule",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Severity = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Module = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    PlanCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Action = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Skill = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportAssignmentRule", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportCategory",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Keywords = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Order = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportCategory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportSlaPolicy",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Severity = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    RespondMinutes = table.Column<int>(type: "integer", nullable: false),
                    ResolveMinutes = table.Column<int>(type: "integer", nullable: false),
                    BusinessHoursOnly = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportSlaPolicy", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportStaffAvailability",
                columns: table => new
                {
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    OnLeaveUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MaxOpenTickets = table.Column<int>(type: "integer", nullable: true),
                    Team = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    IsTeamLead = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportStaffAvailability", x => x.StaffId);
                });

            migrationBuilder.CreateTable(
                name: "SupportStaffSkill",
                columns: table => new
                {
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    Skill = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportStaffSkill", x => new { x.StaffId, x.Skill });
                });

            migrationBuilder.CreateTable(
                name: "SupportTicketLink",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    RelatedTicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTicketLink", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupportTicketLink_SupportTicket_RelatedTicketId",
                        column: x => x.RelatedTicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SupportTicketLink_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupportTicketWorkItem",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ref = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    Release = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTicketWorkItem", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupportTicketWorkItem_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KbApproval",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedById = table.Column<Guid>(type: "uuid", nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Decision = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Comment = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KbApproval", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KbApproval_KbArticle_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "KbArticle",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KbArticleVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Body = table.Column<string>(type: "character varying(50000)", maxLength: 50000, nullable: false),
                    Summary = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ChangeNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KbArticleVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KbArticleVersion_KbArticle_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "KbArticle",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "KbTicketLink",
                columns: table => new
                {
                    ArticleId = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KbTicketLink", x => new { x.ArticleId, x.TicketId });
                    table.ForeignKey(
                        name: "FK_KbTicketLink_KbArticle_ArticleId",
                        column: x => x.ArticleId,
                        principalTable: "KbArticle",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "SupportCategory",
                columns: new[] { "Id", "IsActive", "Key", "Keywords", "Name", "Order" },
                values: new object[,]
                {
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000001"), true, "messaging", "sms,text message,message,messages,reminder,reminders,email reminder,notification,notifications,bulk sms,inbox", "Messaging", 1 },
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000002"), true, "billing", "invoice,invoices,payment,payments,charge,charged,refund,subscription,card,receipt,stripe,direct debit,plan", "Billing", 2 },
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000003"), true, "calendar", "appointment,appointments,calendar,booking,bookings,diary,schedule,roster,reschedule,availability", "Calendar", 3 },
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000004"), true, "integrations", "integration,xero,myob,api,sync,hicaps,tyro,healthengine,google calendar,outlook,import,export,webhook", "Integrations", 4 },
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000005"), true, "access", "login,log in,sign in,password,locked,locked out,mfa,2fa,access,permission,permissions,account", "Access", 5 },
                    { new Guid("6d1f0c4e-6c1a-4f43-9d1e-000000000006"), true, "other", null, "Other", 99 }
                });

            migrationBuilder.InsertData(
                table: "SupportSlaPolicy",
                columns: new[] { "Id", "BusinessHoursOnly", "PlanCode", "ResolveMinutes", "RespondMinutes", "Severity", "UpdatedUtc" },
                values: new object[,]
                {
                    { new Guid("8b0d6a52-0a4f-4a11-8d55-000000000001"), false, null, 240, 15, "s1", new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("8b0d6a52-0a4f-4a11-8d55-000000000002"), true, null, 600, 60, "s2", new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("8b0d6a52-0a4f-4a11-8d55-000000000003"), true, null, 1800, 240, "s3", new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("8b0d6a52-0a4f-4a11-8d55-000000000004"), true, null, 3000, 600, "s4", new DateTime(2026, 12, 1, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_DuplicateOfId",
                table: "SupportTicket",
                column: "DuplicateOfId");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_Reference",
                table: "SupportTicket",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_SlaResolveDueUtc",
                table: "SupportTicket",
                column: "SlaResolveDueUtc");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_SlaResponseDueUtc",
                table: "SupportTicket",
                column: "SlaResponseDueUtc");

            migrationBuilder.CreateIndex(
                name: "IX_KbApproval_ArticleId_Utc",
                table: "KbApproval",
                columns: new[] { "ArticleId", "Utc" });

            migrationBuilder.CreateIndex(
                name: "IX_KbArticle_Kind_Module",
                table: "KbArticle",
                columns: new[] { "Kind", "Module" });

            migrationBuilder.CreateIndex(
                name: "IX_KbArticle_ReviewDueUtc",
                table: "KbArticle",
                column: "ReviewDueUtc");

            migrationBuilder.CreateIndex(
                name: "IX_KbArticle_Slug",
                table: "KbArticle",
                column: "Slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KbArticle_Status_UpdatedUtc",
                table: "KbArticle",
                columns: new[] { "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_KbArticleVersion_ArticleId_Version",
                table: "KbArticleVersion",
                columns: new[] { "ArticleId", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KbTicketLink_TicketId",
                table: "KbTicketLink",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetRequest_AccountId_CreatedUtc",
                table: "PasswordResetRequest",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetRequest_PracticeId",
                table: "PasswordResetRequest",
                column: "PracticeId");

            migrationBuilder.CreateIndex(
                name: "IX_PasswordResetRequest_State",
                table: "PasswordResetRequest",
                column: "State");

            migrationBuilder.CreateIndex(
                name: "IX_SupportAssignmentDecision_ChosenStaffId_CreatedUtc",
                table: "SupportAssignmentDecision",
                columns: new[] { "ChosenStaffId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportAssignmentDecision_TicketId",
                table: "SupportAssignmentDecision",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_SupportAssignmentRule_Order",
                table: "SupportAssignmentRule",
                column: "Order");

            migrationBuilder.CreateIndex(
                name: "IX_SupportCategory_Key",
                table: "SupportCategory",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportSlaPolicy_Severity_PlanCode",
                table: "SupportSlaPolicy",
                columns: new[] { "Severity", "PlanCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportStaffSkill_Skill",
                table: "SupportStaffSkill",
                column: "Skill");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketLink_RelatedTicketId",
                table: "SupportTicketLink",
                column: "RelatedTicketId");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketLink_TicketId_RelatedTicketId",
                table: "SupportTicketLink",
                columns: new[] { "TicketId", "RelatedTicketId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketWorkItem_Ref",
                table: "SupportTicketWorkItem",
                column: "Ref");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketWorkItem_TicketId",
                table: "SupportTicketWorkItem",
                column: "TicketId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "KbApproval");

            migrationBuilder.DropTable(
                name: "KbArticleVersion");

            migrationBuilder.DropTable(
                name: "KbTicketLink");

            migrationBuilder.DropTable(
                name: "PasswordResetRequest");

            migrationBuilder.DropTable(
                name: "SupportAssignmentDecision");

            migrationBuilder.DropTable(
                name: "SupportAssignmentRule");

            migrationBuilder.DropTable(
                name: "SupportCategory");

            migrationBuilder.DropTable(
                name: "SupportSlaPolicy");

            migrationBuilder.DropTable(
                name: "SupportStaffAvailability");

            migrationBuilder.DropTable(
                name: "SupportStaffSkill");

            migrationBuilder.DropTable(
                name: "SupportTicketLink");

            migrationBuilder.DropTable(
                name: "SupportTicketWorkItem");

            migrationBuilder.DropTable(
                name: "KbArticle");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_DuplicateOfId",
                table: "SupportTicket");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_Reference",
                table: "SupportTicket");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_SlaResolveDueUtc",
                table: "SupportTicket");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_SlaResponseDueUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "AssignedTeam",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "CsatComment",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "CsatInvitedUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "CsatScore",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "CsatUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "DeskCategory",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "DuplicateOfId",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Environment",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "FirstResponseUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "ReopenedCount",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "ResolvedUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Severity",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "SlaPausedMinutes",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "SlaPausedUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "SlaResolveDueUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "SlaResponseDueUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "TriageReviewedUtc",
                table: "SupportTicket");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "SupportTicket",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30);

            migrationBuilder.AlterColumn<string>(
                name: "SetStatus",
                table: "SupportMacro",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30,
                oldNullable: true);
        }
    }
}
