using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class ZohoMove : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Abn",
                table: "BillingAccount",
                type: "character varying(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingAddress",
                table: "BillingAccount",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BillingEmail",
                table: "BillingAccount",
                type: "character varying(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "MovedFromZohoUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ZohoAmountCents",
                table: "BillingAccount",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ZohoCustomerId",
                table: "BillingAccount",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ZohoSubscriptionId",
                table: "BillingAccount",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ImportedInvoice",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    TotalIncGstCents = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "invoice"),
                    BalanceCents = table.Column<long>(type: "bigint", nullable: false),
                    ImportedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportedInvoice", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportedInvoice_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportedPayment",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Date = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Mode = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    InvoiceNumbers = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ImportedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportedPayment", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportedPayment_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_ZohoCustomerId",
                table: "BillingAccount",
                column: "ZohoCustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_ZohoSubscriptionId",
                table: "BillingAccount",
                column: "ZohoSubscriptionId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportedInvoice_AccountId_Source_Kind_Number",
                table: "ImportedInvoice",
                columns: new[] { "AccountId", "Source", "Kind", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportedPayment_AccountId_Source_Number",
                table: "ImportedPayment",
                columns: new[] { "AccountId", "Source", "Number" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ImportedInvoice");

            migrationBuilder.DropTable(
                name: "ImportedPayment");

            migrationBuilder.DropIndex(
                name: "IX_BillingAccount_ZohoCustomerId",
                table: "BillingAccount");

            migrationBuilder.DropIndex(
                name: "IX_BillingAccount_ZohoSubscriptionId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "Abn",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "BillingAddress",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "BillingEmail",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "MovedFromZohoUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ZohoAmountCents",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ZohoCustomerId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ZohoSubscriptionId",
                table: "BillingAccount");
        }
    }
}
