using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <summary>
    /// Platform owners may delete junk tickets (support.tickets:delete). Added to the built-in Platform owner role only,
    /// keeping any other change an Admin made to it.
    /// </summary>
    public partial class JunkTicketDeletion : Migration
    {
        private const string PlatformOwner = "6b1c0f0e-0000-4000-8000-000000000002";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = \"Permissions\" || 'support.tickets:delete,' " +
                $"WHERE \"Id\" = '{PlatformOwner}' AND \"Permissions\" NOT LIKE '%,support.tickets:delete,%';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "UPDATE \"StaffRoleDefinition\" SET \"Permissions\" = REPLACE(\"Permissions\", ',support.tickets:delete,', ',') " +
                $"WHERE \"Id\" = '{PlatformOwner}';");
        }
    }
}
