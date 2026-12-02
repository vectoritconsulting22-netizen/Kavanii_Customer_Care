using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StaffRolesAndResponsibilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Access",
                table: "StaffUser",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "RoleDefinitionId",
                table: "StaffUser",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StaffRoleDefinition",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Access = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsBuiltIn = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StaffRoleDefinition", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "StaffRoleDefinition",
                columns: new[] { "Id", "Access", "CreatedUtc", "Description", "IsBuiltIn", "Name", "UpdatedUtc" },
                values: new object[,]
                {
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000001"), ",Admin,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Runs the Back Office: adds staff, sets up roles and can work every area except prices.", true, "Admin", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000002"), ",PlatformOwner,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Everything an Admin can do, plus prices, plans and promotions.", true, "Platform owner", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000003"), ",Billing,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Keeps subscriptions paid: invoices, refunds and failed payments.", true, "Billing team", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000004"), ",Support,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Looks after practices: tickets, chats, calls and the knowledge base.", true, "Support team", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000005"), ",Sales,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Turns trials into customers: trials, follow-ups and sales calls.", true, "Sales team", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000006"), ",Technical,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Fixes product problems raised by Support, without seeing customer details.", true, "Technical team", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000007"), ",Marketing,", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc), "Finds and nurtures new practices: research, leads, content and campaigns.", true, "Marketing team", new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_StaffUser_RoleDefinitionId",
                table: "StaffUser",
                column: "RoleDefinitionId");

            migrationBuilder.CreateIndex(
                name: "IX_StaffRoleDefinition_Name",
                table: "StaffRoleDefinition",
                column: "Name",
                unique: true);

            // Existing staff keep what they had: each gets the built-in role for their current responsibility.
            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" SET \"Access\" = ',' || \"Role\" || ',', " +
                "\"RoleDefinitionId\" = CASE \"Role\" WHEN 'Admin' THEN '6b1c0f0e-0000-4000-8000-000000000001'::uuid WHEN 'PlatformOwner' THEN '6b1c0f0e-0000-4000-8000-000000000002'::uuid WHEN 'Billing' THEN '6b1c0f0e-0000-4000-8000-000000000003'::uuid WHEN 'Support' THEN '6b1c0f0e-0000-4000-8000-000000000004'::uuid WHEN 'Sales' THEN '6b1c0f0e-0000-4000-8000-000000000005'::uuid WHEN 'Technical' THEN '6b1c0f0e-0000-4000-8000-000000000006'::uuid WHEN 'Marketing' THEN '6b1c0f0e-0000-4000-8000-000000000007'::uuid END;");

            migrationBuilder.AddForeignKey(
                name: "FK_StaffUser_StaffRoleDefinition_RoleDefinitionId",
                table: "StaffUser",
                column: "RoleDefinitionId",
                principalTable: "StaffRoleDefinition",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StaffUser_StaffRoleDefinition_RoleDefinitionId",
                table: "StaffUser");

            migrationBuilder.DropTable(
                name: "StaffRoleDefinition");

            migrationBuilder.DropIndex(
                name: "IX_StaffUser_RoleDefinitionId",
                table: "StaffUser");

            migrationBuilder.DropColumn(
                name: "Access",
                table: "StaffUser");

            migrationBuilder.DropColumn(
                name: "RoleDefinitionId",
                table: "StaffUser");
        }
    }
}
