using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PracticeBillingDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PracticeAbn",
                table: "BillingAccount",
                type: "character varying(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PracticeAddress",
                table: "BillingAccount",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PracticeEmail",
                table: "BillingAccount",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PracticeAbn",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "PracticeAddress",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "PracticeEmail",
                table: "BillingAccount");
        }
    }
}
