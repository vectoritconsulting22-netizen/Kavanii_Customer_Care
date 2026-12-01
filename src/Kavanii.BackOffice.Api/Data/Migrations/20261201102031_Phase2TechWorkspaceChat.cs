using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase2TechWorkspaceChat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SupportCallbackRequest",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    PreferredTime = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    RequestedById = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    AssigneeId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DoneUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoneBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportCallbackRequest", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupportCallbackRequest_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupportChatSession",
                columns: table => new
                {
                    ChatId = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Handler = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    AiAnswers = table.Column<int>(type: "integer", nullable: false),
                    HandedOverUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HandoverReason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    VisitorName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    VisitorEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportChatSession", x => x.ChatId);
                    table.ForeignKey(
                        name: "FK_SupportChatSession_SupportChat_ChatId",
                        column: x => x.ChatId,
                        principalTable: "SupportChat",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TechnicalRecord",
                columns: table => new
                {
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReproductionSteps = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    InvestigationNotes = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    RootCause = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    PermanentFix = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    Release = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TechnicalRecord", x => x.TicketId);
                    table.ForeignKey(
                        name: "FK_TechnicalRecord_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportCallbackRequest_DoneUtc_CreatedUtc",
                table: "SupportCallbackRequest",
                columns: new[] { "DoneUtc", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportCallbackRequest_TicketId",
                table: "SupportCallbackRequest",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_SupportChatSession_TicketId",
                table: "SupportChatSession",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_SupportChatSession_TokenHash",
                table: "SupportChatSession",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupportCallbackRequest");

            migrationBuilder.DropTable(
                name: "SupportChatSession");

            migrationBuilder.DropTable(
                name: "TechnicalRecord");
        }
    }
}
