using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase6AnalyticsRetention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "MrrMonth",
                columns: table => new
                {
                    Month = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    OpeningMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    NewMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    ExpansionMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    ContractionMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    ChurnedMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    ReactivationMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    ClosingMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    CustomersStart = table.Column<int>(type: "integer", nullable: false),
                    CustomersEnd = table.Column<int>(type: "integer", nullable: false),
                    NewCustomers = table.Column<int>(type: "integer", nullable: false),
                    ChurnedCustomers = table.Column<int>(type: "integer", nullable: false),
                    ReactivatedCustomers = table.Column<int>(type: "integer", nullable: false),
                    Provisional = table.Column<bool>(type: "boolean", nullable: false),
                    Source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ComputedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MrrMonth", x => x.Month);
                });

            migrationBuilder.CreateTable(
                name: "MrrSnapshot",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Month = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PlanCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Interval = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    MrrCents = table.Column<long>(type: "bigint", nullable: false),
                    PreviousMrrCents = table.Column<long>(type: "bigint", nullable: false),
                    Movement = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    MovementCents = table.Column<long>(type: "bigint", nullable: false),
                    ComputedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MrrSnapshot", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MrrSnapshot_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RetentionOffer",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PercentOff = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    Months = table.Column<int>(type: "integer", nullable: true),
                    GraceDays = table.Column<int>(type: "integer", nullable: true),
                    Credits = table.Column<int>(type: "integer", nullable: true),
                    ValueCents = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    ApproverPermission = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    ApprovalReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    OutcomeNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OutcomeUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RequestedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    DecidedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DecidedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DecisionNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AppliedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Result = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    StripeCouponId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Reference = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionOffer", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RetentionOffer_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RetentionSignal",
                columns: table => new
                {
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    PreviousScore = table.Column<int>(type: "integer", nullable: true),
                    Band = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Reasons = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    Actions = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    SuggestedOffer = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    CancellationReason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    MrrCents = table.Column<long>(type: "bigint", nullable: false),
                    SmsLast30Days = table.Column<int>(type: "integer", nullable: true),
                    ActiveStaff = table.Column<int>(type: "integer", nullable: true),
                    UsageUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PreviousSmsLast30Days = table.Column<int>(type: "integer", nullable: true),
                    PreviousActiveStaff = table.Column<int>(type: "integer", nullable: true),
                    PreviousUsageUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ComputedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionSignal", x => x.AccountId);
                    table.ForeignKey(
                        name: "FK_RetentionSignal_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RetentionUsageReading",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    SmsLast30Days = table.Column<int>(type: "integer", nullable: false),
                    ActiveStaff = table.Column<int>(type: "integer", nullable: false),
                    Utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RetentionUsageReading", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RetentionUsageReading_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000003"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.forecast:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000005"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000008"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000b"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.CreateIndex(
                name: "IX_MrrSnapshot_AccountId_Month",
                table: "MrrSnapshot",
                columns: new[] { "AccountId", "Month" });

            migrationBuilder.CreateIndex(
                name: "IX_MrrSnapshot_Month_AccountId",
                table: "MrrSnapshot",
                columns: new[] { "Month", "AccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RetentionOffer_AccountId_CreatedUtc",
                table: "RetentionOffer",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_RetentionOffer_Reference",
                table: "RetentionOffer",
                column: "Reference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RetentionOffer_Status",
                table: "RetentionOffer",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_RetentionSignal_Score",
                table: "RetentionSignal",
                column: "Score");

            migrationBuilder.CreateIndex(
                name: "IX_RetentionUsageReading_AccountId_Utc",
                table: "RetentionUsageReading",
                columns: new[] { "AccountId", "Utc" });

            // Custom roles that can already see revenue can also see the Retention page.
            migrationBuilder.Sql(
                "UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = \"Permissions\" || 'customers.retention:view,' " +
                "WHERE NOT \"IsBuiltIn\" AND \"Permissions\" LIKE '%,customers.revenue:view,%' " +
                "AND \"Permissions\" NOT LIKE '%,customers.retention:view,%';");

            // Everyone gets the permissions of the role they already have.
            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" AS u SET \"Permissions\" = r.\"Permissions\" " +
                "FROM \"StaffRoleDefinition\" AS r WHERE r.\"Id\" = u.\"RoleDefinitionId\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MrrMonth");

            migrationBuilder.DropTable(
                name: "MrrSnapshot");

            migrationBuilder.DropTable(
                name: "RetentionOffer");

            migrationBuilder.DropTable(
                name: "RetentionSignal");

            migrationBuilder.DropTable(
                name: "RetentionUsageReading");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000003"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.forecast:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000005"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000008"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000b"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.Sql(
                "UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = " +
                "REPLACE(REPLACE(\"Permissions\", ',customers.retention:view,', ','), ',customers.retention:edit,', ',') " +
                "WHERE NOT \"IsBuiltIn\";");

            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" AS u SET \"Permissions\" = r.\"Permissions\" " +
                "FROM \"StaffRoleDefinition\" AS r WHERE r.\"Id\" = u.\"RoleDefinitionId\";");
        }
    }
}
