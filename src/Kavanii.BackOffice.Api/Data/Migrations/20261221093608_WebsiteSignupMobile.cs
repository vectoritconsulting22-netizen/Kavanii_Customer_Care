using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class WebsiteSignupMobile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Mobile",
                table: "WebsiteSignup",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "MobileVerificationId",
                table: "WebsiteSignup",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebsiteSignup_MobileVerificationId",
                table: "WebsiteSignup",
                column: "MobileVerificationId",
                unique: true,
                filter: "\"MobileVerificationId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WebsiteSignup_MobileVerificationId",
                table: "WebsiteSignup");

            migrationBuilder.DropColumn(
                name: "Mobile",
                table: "WebsiteSignup");

            migrationBuilder.DropColumn(
                name: "MobileVerificationId",
                table: "WebsiteSignup");
        }
    }
}
