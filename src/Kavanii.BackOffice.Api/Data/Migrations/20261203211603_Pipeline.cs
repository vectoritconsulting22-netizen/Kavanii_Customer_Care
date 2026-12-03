using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Pipeline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DemoAtUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DemoCompletedUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ExpectedCloseDate",
                table: "MarketingLead",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LostNote",
                table: "MarketingLead",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LostReason",
                table: "MarketingLead",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OpportunityValueCents",
                table: "MarketingLead",
                type: "bigint",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "DemoAtUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "DemoCompletedUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "ExpectedCloseDate",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "LostNote",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "LostReason",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "OpportunityValueCents",
                table: "MarketingLead");
        }
    }
}
