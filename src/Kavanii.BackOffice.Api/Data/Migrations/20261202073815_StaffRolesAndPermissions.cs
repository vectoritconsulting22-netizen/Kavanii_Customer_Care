using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class StaffRolesAndPermissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Permissions",
                table: "StaffUser",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Permissions",
                table: "StaffRoleDefinition",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000003"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,billing.accounts:view,billing.accounts:edit,billing.forecast:edit,support.tickets:view,knowledge.published:view,knowledge.articles:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000004"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,billing.accounts:view,support.tickets:view,support.tickets:edit,support.access:edit,calls.calls:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000005"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000006"),
                column: "Permissions",
                value: ",technical.workspace:edit,knowledge.published:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000007"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,marketing.marketing:edit,");

            // Everyone gets the permissions of the role they already have.
            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" AS u SET \"Permissions\" = r.\"Permissions\" " +
                "FROM \"StaffRoleDefinition\" AS r WHERE r.\"Id\" = u.\"RoleDefinitionId\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Permissions",
                table: "StaffUser");

            migrationBuilder.DropColumn(
                name: "Permissions",
                table: "StaffRoleDefinition");
        }
    }
}
