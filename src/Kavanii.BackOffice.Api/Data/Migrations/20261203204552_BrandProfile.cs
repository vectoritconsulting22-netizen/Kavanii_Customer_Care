using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BrandProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MarketingBrandProfile",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    ProductName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Summary = table.Column<string>(type: "character varying(1500)", maxLength: 1500, nullable: true),
                    WebsiteUrl = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    IdealCustomers = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Specialties = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    Regions = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Voice = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ApprovedClaims = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    RestrictedTerms = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    PricingNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FeaturesJson = table.Column<string>(type: "text", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingBrandProfile", x => x.Id);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketingBrandProfile");
        }
    }
}
