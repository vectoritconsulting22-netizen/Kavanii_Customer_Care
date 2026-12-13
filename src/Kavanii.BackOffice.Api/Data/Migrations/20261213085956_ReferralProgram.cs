using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <summary>
    /// The referral program (approved 13 Dec 2026): codes, referrals and rewards, and the growth.referrals permissions on
    /// the built-in roles (D7): view for Admin, Platform owner, Billing, Support, Sales and Marketing; edit for Admin,
    /// Platform owner, Sales and Marketing. Targeted updates keep any other change an Admin made to those roles.
    /// </summary>
    public partial class ReferralProgram : Migration
    {
        private const string View = "growth.referrals:view";
        private const string Edit = "growth.referrals:edit";

        private static readonly string[] ViewRoles =
        [
            "6b1c0f0e-0000-4000-8000-000000000001", "6b1c0f0e-0000-4000-8000-000000000002", "6b1c0f0e-0000-4000-8000-000000000003",
            "6b1c0f0e-0000-4000-8000-000000000004", "6b1c0f0e-0000-4000-8000-000000000005", "6b1c0f0e-0000-4000-8000-000000000007",
        ];

        private static readonly string[] EditRoles =
        [
            "6b1c0f0e-0000-4000-8000-000000000001", "6b1c0f0e-0000-4000-8000-000000000002", "6b1c0f0e-0000-4000-8000-000000000005",
            "6b1c0f0e-0000-4000-8000-000000000007",
        ];

        private static void Grant(MigrationBuilder b, string permission, string[] roles)
        {
            foreach (var id in roles)
                b.Sql($"UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = \"Permissions\" || '{permission},' " +
                      $"WHERE \"Id\" = '{id}' AND \"Permissions\" NOT LIKE '%,{permission},%';");
        }

        private static void Revoke(MigrationBuilder b, string permission, string[] roles)
        {
            foreach (var id in roles)
                b.Sql($"UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = REPLACE(\"Permissions\", ',{permission},', ',') " +
                      $"WHERE \"Id\" = '{id}';");
        }

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Referral",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReferrerAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReferredAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Flags = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    StatusReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    FirstPaidUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    QualifiesUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RewardedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReviewApproved = table.Column<bool>(type: "boolean", nullable: false),
                    ReviewedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ReviewedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ReviewedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReviewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Referral", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Referral_BillingAccount_ReferredAccountId",
                        column: x => x.ReferredAccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Referral_BillingAccount_ReferrerAccountId",
                        column: x => x.ReferrerAccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReferralCode",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Code = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DisabledUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DisabledReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferralCode", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReferralCode_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReferralReward",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ReferralId = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Side = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MoneyRequestId = table.Column<long>(type: "bigint", nullable: true),
                    StripeCouponId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AppliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UsedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReversedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReversedReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReferralReward", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ReferralReward_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReferralReward_Referral_ReferralId",
                        column: x => x.ReferralId,
                        principalTable: "Referral",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Referral_ReferredAccountId",
                table: "Referral",
                column: "ReferredAccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Referral_ReferrerAccountId_CreatedUtc",
                table: "Referral",
                columns: new[] { "ReferrerAccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Referral_Status",
                table: "Referral",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCode_AccountId",
                table: "ReferralCode",
                column: "AccountId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralCode_Code",
                table: "ReferralCode",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReferralReward_AccountId_Status",
                table: "ReferralReward",
                columns: new[] { "AccountId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ReferralReward_MoneyRequestId",
                table: "ReferralReward",
                column: "MoneyRequestId");

            migrationBuilder.CreateIndex(
                name: "IX_ReferralReward_ReferralId_Side",
                table: "ReferralReward",
                columns: new[] { "ReferralId", "Side" },
                unique: true);

            Grant(migrationBuilder, View, ViewRoles);
            Grant(migrationBuilder, Edit, EditRoles);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            Revoke(migrationBuilder, Edit, EditRoles);
            Revoke(migrationBuilder, View, ViewRoles);

            migrationBuilder.DropTable(
                name: "ReferralCode");

            migrationBuilder.DropTable(
                name: "ReferralReward");

            migrationBuilder.DropTable(
                name: "Referral");
        }
    }
}
