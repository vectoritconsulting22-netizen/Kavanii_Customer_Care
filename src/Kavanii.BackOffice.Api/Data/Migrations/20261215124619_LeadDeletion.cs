using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <summary>
    /// Platform owners may delete leads (marketing.leads:delete). Added to the built-in Platform owner role and to the
    /// people holding it (each keeps their own copy, StaffUser.Permissions), as targeted appends that keep any other
    /// change an Admin made.
    /// </summary>
    public partial class LeadDeletion : Migration
    {
        private const string PlatformOwner = "6b1c0f0e-0000-4000-8000-000000000002";
        private const string Permission = "marketing.leads:delete";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                $"UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = \"Permissions\" || '{Permission},' " +
                $"WHERE \"Id\" = '{PlatformOwner}' AND \"Permissions\" NOT LIKE '%,{Permission},%';");
            migrationBuilder.Sql(
                "UPDATE \"StaffUser\" SET \"Permissions\" = CASE WHEN \"Permissions\" = '' " +
                $"THEN ',{Permission},' ELSE \"Permissions\" || '{Permission},' END " +
                $"WHERE \"RoleDefinitionId\" = '{PlatformOwner}' AND \"Permissions\" NOT LIKE '%,{Permission},%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                $"UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = REPLACE(\"Permissions\", ',{Permission},', ',') " +
                $"WHERE \"Id\" = '{PlatformOwner}';");
            migrationBuilder.Sql(
                $"UPDATE \"StaffUser\" SET \"Permissions\" = REPLACE(\"Permissions\", ',{Permission},', ',') " +
                $"WHERE \"RoleDefinitionId\" = '{PlatformOwner}';");
        }
    }
}
