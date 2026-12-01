using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase1CrmTrialsPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "AccountManagerId",
                table: "BillingAccount",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastActiveUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Locations",
                table: "BillingAccount",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OnboardingPercent",
                table: "BillingAccount",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "OrgNumber",
                table: "BillingAccount",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalesRepId",
                table: "BillingAccount",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Specialty",
                table: "BillingAccount",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "TrialStartedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CustomerContact",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    PhoneDigits = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: false),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IsArchived = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerContact", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CustomerDiscount",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PercentOff = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    Months = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    StripeCouponId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AppliedToSubscription = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerDiscount", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CustomerNote",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: false),
                    StaffName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerNote", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlanPriceVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    MonthlyExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    AnnualExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    IncludedPractitioners = table.Column<int>(type: "integer", nullable: false),
                    ExtraPractitionerCents = table.Column<long>(type: "bigint", nullable: false),
                    IncludedLocations = table.Column<int>(type: "integer", nullable: false),
                    ExtraLocationCents = table.Column<long>(type: "bigint", nullable: false),
                    StripeMonthlyPriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeAnnualPriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsCurrent = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanPriceVersion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PricingAddOn",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<int>(type: "integer", nullable: true),
                    PriceExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    Recurring = table.Column<bool>(type: "boolean", nullable: false),
                    StripeProductId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripePriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripePriceCents = table.Column<long>(type: "bigint", nullable: true),
                    StripeRecurring = table.Column<bool>(type: "boolean", nullable: true),
                    NeedsSync = table.Column<bool>(type: "boolean", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PricingAddOn", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Promotion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Value = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    AppliesTo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AppliesToCodes = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Audience = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Duration = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DurationMonths = table.Column<int>(type: "integer", nullable: true),
                    StartsUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EndsUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MaxRedemptions = table.Column<int>(type: "integer", nullable: true),
                    OnePerCustomer = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    StripeCouponId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripePromotionCodeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReplacesId = table.Column<Guid>(type: "uuid", nullable: true),
                    Redemptions = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Promotion", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "SalesTask",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    AssigneeId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    DueUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoneUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesTask", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TrialExtension",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    OldEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    NewEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StaffId = table.Column<Guid>(type: "uuid", nullable: true),
                    StaffName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrialExtension", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_AccountManagerId",
                table: "BillingAccount",
                column: "AccountManagerId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_OrgNumber",
                table: "BillingAccount",
                column: "OrgNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingAccount_SalesRepId",
                table: "BillingAccount",
                column: "SalesRepId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerContact_AccountId",
                table: "CustomerContact",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerContact_Email",
                table: "CustomerContact",
                column: "Email");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerContact_OnePrimary",
                table: "CustomerContact",
                column: "AccountId",
                unique: true,
                filter: "\"IsPrimary\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerContact_PhoneDigits",
                table: "CustomerContact",
                column: "PhoneDigits");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerDiscount_BillingAccountId",
                table: "CustomerDiscount",
                column: "BillingAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerNote_AccountId_CreatedUtc",
                table: "CustomerNote",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PlanPriceVersion_PlanCode_Version",
                table: "PlanPriceVersion",
                columns: new[] { "PlanCode", "Version" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PricingAddOn_Code",
                table: "PricingAddOn",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Promotion_Code",
                table: "Promotion",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Promotion_Status",
                table: "Promotion",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_SalesTask_AccountId_Kind",
                table: "SalesTask",
                columns: new[] { "AccountId", "Kind" },
                unique: true,
                filter: "\"Kind\" = 'likely-to-convert'");

            migrationBuilder.CreateIndex(
                name: "IX_SalesTask_AssigneeId_DoneUtc",
                table: "SalesTask",
                columns: new[] { "AssigneeId", "DoneUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TrialExtension_AccountId_CreatedUtc",
                table: "TrialExtension",
                columns: new[] { "AccountId", "CreatedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CustomerContact");

            migrationBuilder.DropTable(
                name: "CustomerDiscount");

            migrationBuilder.DropTable(
                name: "CustomerNote");

            migrationBuilder.DropTable(
                name: "PlanPriceVersion");

            migrationBuilder.DropTable(
                name: "PricingAddOn");

            migrationBuilder.DropTable(
                name: "Promotion");

            migrationBuilder.DropTable(
                name: "SalesTask");

            migrationBuilder.DropTable(
                name: "TrialExtension");

            migrationBuilder.DropIndex(
                name: "IX_BillingAccount_AccountManagerId",
                table: "BillingAccount");

            migrationBuilder.DropIndex(
                name: "IX_BillingAccount_OrgNumber",
                table: "BillingAccount");

            migrationBuilder.DropIndex(
                name: "IX_BillingAccount_SalesRepId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "AccountManagerId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "LastActiveUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "Locations",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "OnboardingPercent",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "OrgNumber",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "SalesRepId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "Specialty",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "TrialStartedUtc",
                table: "BillingAccount");
        }
    }
}
