using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SupportCommandCentre : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastCustomerActivityUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SupportAgentSettings",
                columns: table => new
                {
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReadAllBeforeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PreferencesJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportAgentSettings", x => x.StaffId);
                });

            migrationBuilder.CreateTable(
                name: "SupportTicketEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    Detail = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTicketEvent", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportTicketRead",
                columns: table => new
                {
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReadUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTicketRead", x => new { x.StaffId, x.TicketId });
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_Source_Status_UpdatedUtc",
                table: "SupportTicket",
                columns: new[] { "Source", "Status", "UpdatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketEvent_TicketId_Kind",
                table: "SupportTicketEvent",
                columns: new[] { "TicketId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketEvent_Utc",
                table: "SupportTicketEvent",
                column: "Utc");

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicketRead_TicketId",
                table: "SupportTicketRead",
                column: "TicketId");

            // When each customer last wrote, from the messages already there (not for imported history).
            migrationBuilder.Sql("""
                UPDATE "SupportTicket" AS t
                SET "LastCustomerActivityUtc" = m.last
                FROM (SELECT "TicketId", MAX("CreatedUtc") AS last FROM "SupportMessage"
                      WHERE "From" = 'customer' AND "Visibility" = 'public' GROUP BY "TicketId") AS m
                WHERE m."TicketId" = t."Id" AND t."Source" <> 'import';
                """);

            // D1: at launch every existing ticket counts as read for every member of staff; only what comes after is NEW.
            migrationBuilder.Sql("""
                INSERT INTO "SupportAgentSettings" ("StaffId", "ReadAllBeforeUtc", "UpdatedUtc")
                SELECT "Id", now(), now() FROM "StaffUser";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupportAgentSettings");

            migrationBuilder.DropTable(
                name: "SupportTicketEvent");

            migrationBuilder.DropTable(
                name: "SupportTicketRead");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_Source_Status_UpdatedUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "LastCustomerActivityUtc",
                table: "SupportTicket");
        }
    }
}
