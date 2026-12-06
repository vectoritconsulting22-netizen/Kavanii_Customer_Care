using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SubscriptionLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "BillingAccount",
                type: "character varying(30)",
                maxLength: 30,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.AddColumn<DateTime>(
                name: "GraceEndsUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastStripeEventUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "StatusChangedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StripeMismatch",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Field = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    BackOfficeValue = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeValue = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    FoundUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ResolvedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ResolvedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ResolutionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StripeMismatch", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StripeMismatch_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SubscriptionChange",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Field = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OldValue = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    NewValue = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    ChangedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ChangedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ChangedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SubscriptionChange", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SubscriptionChange_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TrialCreditGrant",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Credits = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Balance = table.Column<int>(type: "integer", nullable: true),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    StaffId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    StaffName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrialCreditGrant", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TrialCreditGrant_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StripeMismatch_AccountId_Field_ResolvedUtc",
                table: "StripeMismatch",
                columns: new[] { "AccountId", "Field", "ResolvedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_StripeMismatch_ResolvedUtc",
                table: "StripeMismatch",
                column: "ResolvedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_SubscriptionChange_AccountId_ChangedUtc",
                table: "SubscriptionChange",
                columns: new[] { "AccountId", "ChangedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TrialCreditGrant_AccountId_CreatedUtc",
                table: "TrialCreditGrant",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_TrialCreditGrant_Reference",
                table: "TrialCreditGrant",
                column: "Reference",
                unique: true);

            // D1: older or foreign spellings to the 11 statuses, and a paying account already set to end at the period end
            // becomes cancellation_scheduled. The current status is taken to have begun at the last update.
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'active' WHERE lower(\"Status\") IN ('live', 'paid');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'cancelled' WHERE lower(\"Status\") IN ('canceled', 'expired');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'past_due' WHERE lower(\"Status\") IN ('pastdue', 'dunning', 'payment_due');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'grace_period' WHERE lower(\"Status\") = 'unpaid';");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'trial' WHERE lower(\"Status\") IN ('in_trial', 'trialing');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'trial_expired' WHERE lower(\"Status\") = 'trialexpired';");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'cancellation_scheduled' WHERE \"Status\" = 'active' AND \"CancelAtPeriodEnd\" = TRUE;");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"StatusChangedUtc\" = \"UpdatedUtc\" WHERE \"StatusChangedUtc\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Back to the five v2 words so the 20-character column holds them.
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'trial' WHERE \"Status\" IN ('pending_activation', 'trial_extended');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'active' WHERE \"Status\" IN ('cancellation_scheduled', 'reactivated');");
            migrationBuilder.Sql("UPDATE \"BillingAccount\" SET \"Status\" = 'past_due' WHERE \"Status\" IN ('grace_period', 'suspended');");

            migrationBuilder.DropTable(
                name: "StripeMismatch");

            migrationBuilder.DropTable(
                name: "SubscriptionChange");

            migrationBuilder.DropTable(
                name: "TrialCreditGrant");

            migrationBuilder.DropColumn(
                name: "GraceEndsUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "LastStripeEventUtc",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "StatusChangedUtc",
                table: "BillingAccount");

            migrationBuilder.AlterColumn<string>(
                name: "Status",
                table: "BillingAccount",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(30)",
                oldMaxLength: 30);
        }
    }
}
