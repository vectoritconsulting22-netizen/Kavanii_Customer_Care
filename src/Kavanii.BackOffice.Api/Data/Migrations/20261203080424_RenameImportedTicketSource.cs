using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <summary>
    /// Tickets brought across from the old help desk are kept, but no longer named after it: their source and message
    /// channel become "import", and their reference "import:{number}".
    /// </summary>
    public partial class RenameImportedTicketSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"SupportTicket\" SET \"Source\" = 'import' WHERE \"Source\" = 'zoho-import';");
            migrationBuilder.Sql("UPDATE \"SupportTicket\" SET \"ExternalRef\" = 'import:' || substr(\"ExternalRef\", 6) WHERE \"ExternalRef\" LIKE 'zoho:%';");
            migrationBuilder.Sql("UPDATE \"SupportMessage\" SET \"Channel\" = 'import' WHERE \"Channel\" = 'zoho-import';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"SupportTicket\" SET \"Source\" = 'zoho-import' WHERE \"Source\" = 'import';");
            migrationBuilder.Sql("UPDATE \"SupportTicket\" SET \"ExternalRef\" = 'zoho:' || substr(\"ExternalRef\", 8) WHERE \"ExternalRef\" LIKE 'import:%';");
            migrationBuilder.Sql("UPDATE \"SupportMessage\" SET \"Channel\" = 'zoho-import' WHERE \"Channel\" = 'import';");
        }
    }
}
