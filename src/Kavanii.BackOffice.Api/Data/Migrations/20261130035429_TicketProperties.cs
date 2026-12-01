using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class TicketProperties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CcEmails",
                table: "SupportTicket",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Classification",
                table: "SupportTicket",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "SupportTicket",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Priority",
                table: "SupportTicket",
                type: "character varying(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "none");

            migrationBuilder.AddColumn<string>(
                name: "ProductName",
                table: "SupportTicket",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Resolution",
                table: "SupportTicket",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResolutionBy",
                table: "SupportTicket",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ResolutionUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tags",
                table: "SupportTicket",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SupportMacro",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    SetStatus = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportMacro", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SupportTimeEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Minutes = table.Column<int>(type: "integer", nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    WorkDateUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupportTimeEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SupportTimeEntry_SupportTicket_TicketId",
                        column: x => x.TicketId,
                        principalTable: "SupportTicket",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_Priority",
                table: "SupportTicket",
                column: "Priority");

            migrationBuilder.CreateIndex(
                name: "IX_SupportMacro_Name",
                table: "SupportMacro",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportTimeEntry_TicketId",
                table: "SupportTimeEntry",
                column: "TicketId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SupportMacro");

            migrationBuilder.DropTable(
                name: "SupportTimeEntry");

            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_Priority",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "CcEmails",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Classification",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "ProductName",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Resolution",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "ResolutionBy",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "ResolutionUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "Tags",
                table: "SupportTicket");
        }
    }
}
