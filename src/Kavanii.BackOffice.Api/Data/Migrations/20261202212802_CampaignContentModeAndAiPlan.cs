using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CampaignContentModeAndAiPlan : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AiDrafted",
                table: "MarketingProgram",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ContentMode",
                table: "MarketingProgram",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImagePrompt",
                table: "MarketingProgram",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Plan",
                table: "MarketingProgram",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AiDrafted",
                table: "MarketingProgram");

            migrationBuilder.DropColumn(
                name: "ContentMode",
                table: "MarketingProgram");

            migrationBuilder.DropColumn(
                name: "ImagePrompt",
                table: "MarketingProgram");

            migrationBuilder.DropColumn(
                name: "Plan",
                table: "MarketingProgram");
        }
    }
}
