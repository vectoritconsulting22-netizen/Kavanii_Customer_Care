using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class Phase2MoneyOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "BillingCreditNote",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingInvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    StripeCreditNoteId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    StripeInvoiceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Mode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    RefundId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    MoneyRequestId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingCreditNote", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingCreditNote_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BillingDispute",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    BillingInvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    StripeDisputeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ChargeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PaymentIntentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Reason = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    EvidenceDueUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ClosedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastStripeEventUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingDispute", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingDispute_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BillingInvoice",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    StripeInvoiceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Number = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AmountExGstCents = table.Column<long>(type: "bigint", nullable: false),
                    GstCents = table.Column<long>(type: "bigint", nullable: false),
                    TotalIncGstCents = table.Column<long>(type: "bigint", nullable: false),
                    AmountPaidCents = table.Column<long>(type: "bigint", nullable: false),
                    AmountRemainingCents = table.Column<long>(type: "bigint", nullable: false),
                    InvoiceDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PaidUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextPaymentAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HostedUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PdfUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ChargeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PaymentIntentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    StripeSubscriptionId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    LastReminderUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastStripeEventUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingInvoice", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingInvoice_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BillingRefund",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingInvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    StripeRefundId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    ChargeId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    PaymentIntentId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    MoneyRequestId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingRefund", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingRefund_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "BillingReminder",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    BillingInvoiceId = table.Column<long>(type: "bigint", nullable: true),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Step = table.Column<int>(type: "integer", nullable: true),
                    DedupeKey = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    SentTo = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    SentById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    SentByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillingReminder", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillingReminder_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MoneyRequest",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    AccountId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    AmountCents = table.Column<long>(type: "bigint", nullable: false),
                    AmountExGstCents = table.Column<long>(type: "bigint", nullable: true),
                    CreditType = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Credits = table.Column<long>(type: "bigint", nullable: true),
                    PercentOff = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: true),
                    Months = table.Column<int>(type: "integer", nullable: true),
                    StripeInvoiceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreditNoteMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ChargeNow = table.Column<bool>(type: "boolean", nullable: true),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    NeedsApproval = table.Column<bool>(type: "boolean", nullable: false),
                    RequestedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RequestedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RequestedByEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    RequestedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    DecidedById = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DecidedByName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DecidedByEmail = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    DecidedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RejectReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Outcome = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastAttemptUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoneUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MoneyRequest", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MoneyRequest_BillingAccount_AccountId",
                        column: x => x.AccountId,
                        principalTable: "BillingAccount",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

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

            migrationBuilder.InsertData(
                table: "StaffRoleDefinition",
                columns: new[] { "Id", "Access", "CreatedUtc", "Description", "IsBuiltIn", "Name", "Permissions", "UpdatedUtc" },
                values: new object[,]
                {
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000e"), ",Billing,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), "Runs the money side: refunds, credits, one-off charges, unpaid invoices, approvals and the accounting export.", true, "Finance admin", ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.export:view,knowledge.published:view,admin.audit:view,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-00000000000f"), ",Support,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), "Looks after paying practices: their billing, unpaid invoices and reminders, and support tickets. Can't move money.", true, "Customer success", ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.outstanding:view,billing.outstanding:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) },
                    { new Guid("6b1c0f0e-0000-4000-8000-000000000010"), ",Billing,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc), "Sees billing, unpaid invoices, the accounting export and the audit log. Changes nothing.", true, "Read-only auditor", ",customers.records:view,customers.dashboard:view,customers.revenue:view,billing.accounts:view,billing.outstanding:view,billing.export:view,knowledge.published:view,admin.audit:view,", new DateTime(2026, 12, 7, 0, 0, 0, 0, DateTimeKind.Utc) }
                });

            // People on the built-in roles that gained money permissions get them now (their permissions are copied
            // from the role when it's assigned).
            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" AS u SET \"Permissions\" = r.\"Permissions\" " +
                "FROM \"StaffRoleDefinition\" AS r WHERE r.\"Id\" = u.\"RoleDefinitionId\" AND r.\"Id\" IN " +
                "('6b1c0f0e-0000-4000-8000-000000000001', '6b1c0f0e-0000-4000-8000-000000000002', '6b1c0f0e-0000-4000-8000-000000000003');");

            migrationBuilder.CreateIndex(
                name: "IX_BillingCreditNote_AccountId_CreatedUtc",
                table: "BillingCreditNote",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingCreditNote_BillingInvoiceId",
                table: "BillingCreditNote",
                column: "BillingInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingCreditNote_StripeCreditNoteId",
                table: "BillingCreditNote",
                column: "StripeCreditNoteId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingDispute_AccountId",
                table: "BillingDispute",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingDispute_Status",
                table: "BillingDispute",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_BillingDispute_StripeDisputeId",
                table: "BillingDispute",
                column: "StripeDisputeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingInvoice_AccountId_InvoiceDate",
                table: "BillingInvoice",
                columns: new[] { "AccountId", "InvoiceDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingInvoice_ChargeId",
                table: "BillingInvoice",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingInvoice_PaymentIntentId",
                table: "BillingInvoice",
                column: "PaymentIntentId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingInvoice_Status_AmountRemainingCents",
                table: "BillingInvoice",
                columns: new[] { "Status", "AmountRemainingCents" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingInvoice_StripeInvoiceId",
                table: "BillingInvoice",
                column: "StripeInvoiceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingRefund_AccountId_CreatedUtc",
                table: "BillingRefund",
                columns: new[] { "AccountId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingRefund_BillingInvoiceId",
                table: "BillingRefund",
                column: "BillingInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingRefund_ChargeId",
                table: "BillingRefund",
                column: "ChargeId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingRefund_StripeRefundId",
                table: "BillingRefund",
                column: "StripeRefundId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingReminder_AccountId_SentUtc",
                table: "BillingReminder",
                columns: new[] { "AccountId", "SentUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_BillingReminder_BillingInvoiceId",
                table: "BillingReminder",
                column: "BillingInvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_BillingReminder_DedupeKey",
                table: "BillingReminder",
                column: "DedupeKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MoneyRequest_AccountId_RequestedUtc",
                table: "MoneyRequest",
                columns: new[] { "AccountId", "RequestedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_MoneyRequest_Status_RequestedUtc",
                table: "MoneyRequest",
                columns: new[] { "Status", "RequestedUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillingCreditNote");

            migrationBuilder.DropTable(
                name: "BillingDispute");

            migrationBuilder.DropTable(
                name: "BillingInvoice");

            migrationBuilder.DropTable(
                name: "BillingRefund");

            migrationBuilder.DropTable(
                name: "BillingReminder");

            migrationBuilder.DropTable(
                name: "MoneyRequest");

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000e"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-00000000000f"));

            migrationBuilder.DeleteData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000010"));

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000003"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");
        }
    }
}
