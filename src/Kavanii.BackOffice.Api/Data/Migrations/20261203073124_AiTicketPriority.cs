using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AiTicketPriority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PriorityCheckNeeded",
                table: "SupportTicket",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<double>(
                name: "PriorityConfidence",
                table: "SupportTicket",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PriorityReasons",
                table: "SupportTicket",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PrioritySetUtc",
                table: "SupportTicket",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrioritySource",
                table: "SupportTicket",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SupportTicket_PriorityCheckNeeded",
                table: "SupportTicket",
                column: "PriorityCheckNeeded");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupportTicket_PriorityCheckNeeded",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "PriorityCheckNeeded",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "PriorityConfidence",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "PriorityReasons",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "PrioritySetUtc",
                table: "SupportTicket");

            migrationBuilder.DropColumn(
                name: "PrioritySource",
                table: "SupportTicket");
        }
    }
}
