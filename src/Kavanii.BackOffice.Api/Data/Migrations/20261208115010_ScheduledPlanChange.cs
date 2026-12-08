using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ScheduledPlanChange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ScheduledChangeUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduledInterval",
                table: "BillingAccount",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ScheduledPlanCode",
                table: "BillingAccount",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StripeScheduleId",
                table: "BillingAccount",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ScheduledChangeUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ScheduledInterval",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ScheduledPlanCode",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "StripeScheduleId",
                table: "BillingAccount");
        }
    }
}
