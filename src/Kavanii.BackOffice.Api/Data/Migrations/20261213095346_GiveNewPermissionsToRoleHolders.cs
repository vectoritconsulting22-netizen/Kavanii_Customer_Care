using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <summary>
    /// The JunkTicketDeletion and ReferralProgram migrations added permissions to the built-in roles, but each person keeps
    /// their own copy of their role's permissions (StaffUser.Permissions, read on every request), so nobody actually got
    /// them. This gives the same permissions to the people holding those roles. Targeted: anything else on a person's
    /// record is kept.
    /// </summary>
    public partial class GiveNewPermissionsToRoleHolders : Migration
    {
        private const string Admin = "6b1c0f0e-0000-4000-8000-000000000001";
        private const string PlatformOwner = "6b1c0f0e-0000-4000-8000-000000000002";
        private const string Billing = "6b1c0f0e-0000-4000-8000-000000000003";
        private const string Support = "6b1c0f0e-0000-4000-8000-000000000004";
        private const string Sales = "6b1c0f0e-0000-4000-8000-000000000005";
        private const string Marketing = "6b1c0f0e-0000-4000-8000-000000000007";

        private static readonly (string Permission, string[] Roles)[] Grants =
        [
            ("support.tickets:delete", [PlatformOwner]),
            ("growth.referrals:view", [Admin, PlatformOwner, Billing, Support, Sales, Marketing]),
            ("growth.referrals:edit", [Admin, PlatformOwner, Sales, Marketing]),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Only people whose role really has the permission now: an Admin may have turned it off since.
            foreach (var (permission, roles) in Grants)
                foreach (var role in roles)
                    migrationBuilder.Sql(
                        "UPDATE \"StaffUser\" SET \"Permissions\" = CASE WHEN \"Permissions\" = '' " +
                        $"THEN ',{permission},' ELSE \"Permissions\" || '{permission},' END " +
                        $"WHERE \"RoleDefinitionId\" = '{role}' AND \"Permissions\" NOT LIKE '%,{permission},%' " +
                        $"AND EXISTS (SELECT 1 FROM \"StaffRoleDefinition\" r WHERE r.\"Id\" = '{role}' " +
                        $"AND r.\"Permissions\" LIKE '%,{permission},%');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var (permission, roles) in Grants)
                foreach (var role in roles)
                    migrationBuilder.Sql(
                        $"UPDATE \"StaffUser\" SET \"Permissions\" = REPLACE(\"Permissions\", ',{permission},', ',') " +
                        $"WHERE \"RoleDefinitionId\" = '{role}';");
        }
    }
}
