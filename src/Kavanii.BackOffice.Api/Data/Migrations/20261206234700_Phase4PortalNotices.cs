using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase4PortalNotices : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExtraLocationCents",
                table: "PlanPriceVersion");

            migrationBuilder.DropColumn(
                name: "StripeExtraLocationAnnualPriceId",
                table: "PlanPriceVersion");

            migrationBuilder.DropColumn(
                name: "StripeExtraLocationMonthlyPriceId",
                table: "PlanPriceVersion");

            migrationBuilder.DropColumn(
                name: "ExtraLocationPriceId",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ExtraLocations",
                table: "BillingAccount");

            // Not a rename: the location check time and the card expiry date are different things.
            migrationBuilder.DropColumn(
                name: "LocationsCheckedUtc",
                table: "BillingAccount");

            migrationBuilder.AddColumn<DateTime>(
                name: "CardExpiresUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "NoticesHeld",
                table: "BillingAccount",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "NoticesHeldReason",
                table: "BillingAccount",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ChainIndex",
                table: "AuditEvent",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Hash",
                table: "AuditEvent",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrevHash",
                table: "AuditEvent",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AuditChainState",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StartEventId = table.Column<long>(type: "bigint", nullable: true),
                    BackfilledRows = table.Column<int>(type: "integer", nullable: false),
                    LastVerifiedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastVerifiedIndex = table.Column<long>(type: "bigint", nullable: true),
                    LastVerifiedHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LastResult = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    BrokenEventId = table.Column<long>(type: "bigint", nullable: true),
                    BrokenReason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LastAlertUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditChainState", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CancellationRecord",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Reason = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Feedback = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Source = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    RequestedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndsAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    WithdrawnUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CancellationRecord", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NoticeRule",
                columns: table => new
                {
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Channels = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: true),
                    TemplateVersion = table.Column<int>(type: "integer", nullable: false),
                    UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoticeRule", x => x.Trigger);
                });

            migrationBuilder.CreateTable(
                name: "NoticeSend",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    NoticeId = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    PracticeId = table.Column<Guid>(type: "uuid", nullable: false),
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Period = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Severity = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Channels = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    TemplateVersion = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Link = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EmailLink = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Route = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RelatedId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoticeSend", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NoticeTemplate",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Trigger = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    Message = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    Link = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoticeTemplate", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "NoticeDelivery",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SendId = table.Column<long>(type: "bigint", nullable: false),
                    Channel = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    UserId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Address = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Detail = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NoticeDelivery", x => x.Id);
                    table.ForeignKey(
                        name: "FK_NoticeDelivery_NoticeSend_SendId",
                        column: x => x.SendId,
                        principalTable: "NoticeSend",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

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
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000e"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,knowledge.published:view,admin.audit:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000f"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000010"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.outstanding:view,billing.notices:view,billing.export:view,knowledge.published:view,admin.audit:view,");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvent_ChainIndex",
                table: "AuditEvent",
                column: "ChainIndex",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEvent_Unsealed",
                table: "AuditEvent",
                column: "Id",
                filter: "\"ChainIndex\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CancellationRecord_AccountId_RequestedUtc",
                table: "CancellationRecord",
                columns: new[] { "AccountId", "RequestedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeDelivery_SendId_Channel",
                table: "NoticeDelivery",
                columns: new[] { "SendId", "Channel" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeSend_AccountId_CreatedUtc",
                table: "NoticeSend",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeSend_NoticeId",
                table: "NoticeSend",
                column: "NoticeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NoticeSend_RelatedId",
                table: "NoticeSend",
                column: "RelatedId");

            migrationBuilder.CreateIndex(
                name: "IX_NoticeSend_Status_NextAttemptUtc",
                table: "NoticeSend",
                columns: new[] { "Status", "NextAttemptUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeSend_Trigger_CreatedUtc",
                table: "NoticeSend",
                columns: new[] { "Trigger", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_NoticeTemplate_Trigger_Version",
                table: "NoticeTemplate",
                columns: new[] { "Trigger", "Version" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditChainState");

            migrationBuilder.DropTable(
                name: "CancellationRecord");

            migrationBuilder.DropTable(
                name: "NoticeDelivery");

            migrationBuilder.DropTable(
                name: "NoticeRule");

            migrationBuilder.DropTable(
                name: "NoticeTemplate");

            migrationBuilder.DropTable(
                name: "NoticeSend");

            migrationBuilder.DropIndex(
                name: "IX_AuditEvent_ChainIndex",
                table: "AuditEvent");

            migrationBuilder.DropIndex(
                name: "IX_AuditEvent_Unsealed",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "NoticesHeld",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "NoticesHeldReason",
                table: "BillingAccount");

            migrationBuilder.DropColumn(
                name: "ChainIndex",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "Hash",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "PrevHash",
                table: "AuditEvent");

            migrationBuilder.DropColumn(
                name: "CardExpiresUtc",
                table: "BillingAccount");

            migrationBuilder.AddColumn<DateTime>(
                name: "LocationsCheckedUtc",
                table: "BillingAccount",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ExtraLocationCents",
                table: "PlanPriceVersion",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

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

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.export:view,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.export:view,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000003"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.outstanding:view,billing.outstanding:edit,billing.export:view,billing.forecast:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000e"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.export:view,knowledge.published:view,admin.audit:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000f"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.outstanding:view,billing.outstanding:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000010"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.outstanding:view,billing.export:view,knowledge.published:view,admin.audit:view,");
        }
    }
}
