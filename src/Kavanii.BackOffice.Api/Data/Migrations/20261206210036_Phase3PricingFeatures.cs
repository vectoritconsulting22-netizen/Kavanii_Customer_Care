using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase3PricingFeatures : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StripeExtraLocationAnnualPriceId",
                table: "PlanPriceVersion",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StripeExtraLocationMonthlyPriceId",
                table: "PlanPriceVersion",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PricingModel",
                table: "Plan",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "per_practitioner");

            migrationBuilder.AddColumn<string>(
                name: "UnitLabel",
                table: "Plan",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                defaultValue: "practitioner");

            migrationBuilder.AddColumn<string>(
                name: "ExtraLocationPriceId",
                table: "BillingAccount",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ExtraLocations",
                table: "BillingAccount",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "LocationsCheckedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "StripePriceId",
                table: "BillingAccount",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PlanFeature",
                columns: table => new
                {
                    Key = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Group = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    Active = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanFeature", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "PriceMove",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Interval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    FromCents = table.Column<long>(type: "bigint", nullable: false),
                    ToCents = table.Column<long>(type: "bigint", nullable: false),
                    EffectiveUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NotifyByUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NoticeDays = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ApprovedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ApprovedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ApprovedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CancelledBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CancelledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    StripePriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AppliedToPlanUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AppliedVersion = table.Column<int>(type: "integer", nullable: true),
                    CompletedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceMove", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PriceMove_Plan_PlanCode",
                        column: x => x.PlanCode,
                        principalTable: "Plan",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FeatureGrandfather",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeatureKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeatureGrandfather", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeatureGrandfather_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FeatureGrandfather_PlanFeature_FeatureKey",
                        column: x => x.FeatureKey,
                        principalTable: "PlanFeature",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PlanFeatureLink",
                columns: table => new
                {
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FeatureKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    AddedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AddedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlanFeatureLink", x => new { x.PlanCode, x.FeatureKey });
                    table.ForeignKey(
                        name: "FK_PlanFeatureLink_PlanFeature_FeatureKey",
                        column: x => x.FeatureKey,
                        principalTable: "PlanFeature",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlanFeatureLink_Plan_PlanCode",
                        column: x => x.PlanCode,
                        principalTable: "Plan",
                        principalColumn: "Code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PriceMoveAccount",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MoveId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OldPriceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PriceMoveAccount", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PriceMoveAccount_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PriceMoveAccount_PriceMove_MoveId",
                        column: x => x.MoveId,
                        principalTable: "PriceMove",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Plan",
                keyColumn: "Code",
                keyValue: "KAV101",
                columns: new[] { "PricingModel", "UnitLabel" },
                values: new object[] { "per_practitioner", "practitioner" });

            migrationBuilder.UpdateData(
                table: "Plan",
                keyColumn: "Code",
                keyValue: "KAV102",
                columns: new[] { "PricingModel", "UnitLabel" },
                values: new object[] { "per_practitioner", "practitioner" });

            migrationBuilder.UpdateData(
                table: "Plan",
                keyColumn: "Code",
                keyValue: "KAV105",
                columns: new[] { "PricingModel", "UnitLabel" },
                values: new object[] { "per_practitioner", "practitioner" });

            migrationBuilder.UpdateData(
                table: "Plan",
                keyColumn: "Code",
                keyValue: "KAV106",
                columns: new[] { "PricingModel", "UnitLabel" },
                values: new object[] { "per_practitioner", "practitioner" });

            migrationBuilder.UpdateData(
                table: "Plan",
                keyColumn: "Code",
                keyValue: "KAV107",
                columns: new[] { "PricingModel", "UnitLabel" },
                values: new object[] { "per_practitioner", "practitioner" });

            migrationBuilder.InsertData(
                table: "PlanFeature",
                columns: new[] { "Key", "Active", "CreatedUtc", "Description", "Group", "Kind", "Name", "SortOrder", "UpdatedUtc" },
                values: new object[,]
                {
                    { "ai-features", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "AI", "core", "AI features (paid with credits)", 510, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Appointments and calendar", 10, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Money", "core", "Medicare, DVA and health fund claiming", 220, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Classes and group sessions", 60, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Clinical", "core", "Clinical notes", 110, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Forms and consent", 40, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Money", "core", "Invoicing and payments", 210, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Online booking", 20, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Staying in touch", "core", "Patient portal", 320, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Patient records", 30, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Insight", "core", "Reports", 410, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Staying in touch", "core", "SMS reminders", 310, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Running the practice", "core", "Staff and rostering", 50, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", true, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), null, "Clinical", "core", "Telehealth video calls", 120, new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.InsertData(
                table: "PlanFeatureLink",
                columns: new[] { "FeatureKey", "PlanCode", "AddedBy", "AddedUtc" },
                values: new object[,]
                {
                    { "ai-features", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", "KAV101", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "ai-features", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", "KAV102", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "ai-features", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", "KAV105", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "ai-features", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", "KAV106", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "ai-features", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "appointments", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "claiming", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "classes", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "clinical-notes", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "forms", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "invoicing", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "online-booking", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patient-portal", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "patients", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "reports", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "sms-reminders", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "staff-rostering", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { "telehealth", "KAV107", "Starting set (decision D7)", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            migrationBuilder.CreateIndex(
                name: "IX_FeatureGrandfather_AccountId_FeatureKey",
                table: "FeatureGrandfather",
                columns: new[] { "AccountId", "FeatureKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeatureGrandfather_FeatureKey",
                table: "FeatureGrandfather",
                column: "FeatureKey");

            migrationBuilder.CreateIndex(
                name: "IX_PlanFeatureLink_FeatureKey",
                table: "PlanFeatureLink",
                column: "FeatureKey");

            migrationBuilder.CreateIndex(
                name: "IX_PriceMove_PlanCode_Interval",
                table: "PriceMove",
                columns: new[] { "PlanCode", "Interval" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceMove_Status_EffectiveUtc",
                table: "PriceMove",
                columns: new[] { "Status", "EffectiveUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PriceMoveAccount_AccountId",
                table: "PriceMoveAccount",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PriceMoveAccount_MoveId_AccountId",
                table: "PriceMoveAccount",
                columns: new[] { "MoveId", "AccountId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeatureGrandfather");

            migrationBuilder.DropTable(
                name: "PlanFeatureLink");

            migrationBuilder.DropTable(
                name: "PriceMoveAccount");

            migrationBuilder.DropTable(
                name: "PlanFeature");

            migrationBuilder.DropTable(
                name: "PriceMove");

            migrationBuilder.DropColumn(
                name: "StripeExtraLocationAnnualPriceId",
                table: "PlanPriceVersion");

            migrationBuilder.DropColumn(
                name: "StripeExtraLocationMonthlyPriceId",
                table: "PlanPriceVersion");

            migrationBuilder.DropColumn(
                name: "PricingModel",
                table: "Plan");

            migrationBuilder.DropColumn(
                name: "UnitLabel",
                table: "Plan");

            migrationBuilder.DropColumn(
                name: "ExtraLocationPriceId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ExtraLocations",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "LocationsCheckedUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "StripePriceId",
                table: "BillingAccount");
        }
    }
}
