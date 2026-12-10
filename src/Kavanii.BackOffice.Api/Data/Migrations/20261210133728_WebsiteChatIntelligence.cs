using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Kavanii.BackOffice.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class WebsiteChatIntelligence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Band",
                table: "MarketingLead",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "BandChangedUtc",
                table: "MarketingLead",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ChatContactDetails",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ChatMigration",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ChatPracticeDetails",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ChatPricingQuestion",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "IntentChats",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "IntentTrials",
                table: "MarketingLead",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "LocationCount",
                table: "MarketingLead",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PracticeType",
                table: "MarketingLead",
                type: "character varying(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PractitionerCount",
                table: "MarketingLead",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "WebPricingVisit",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "WebReturning",
                table: "MarketingLead",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "MarketingLeadHotAlert",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerId = table.Column<Guid>(type: "uuid", nullable: true),
                    Score = table.Column<int>(type: "integer", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EmailedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClearedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MarketingLeadHotAlert", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WebChatProfile",
                columns: table => new
                {
                    ChatId = table.Column<Guid>(type: "uuid", nullable: false),
                    TicketId = table.Column<Guid>(type: "uuid", nullable: false),
                    WebSessionId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PracticeType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    PracticeName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    PractitionerCount = table.Column<int>(type: "integer", nullable: true),
                    LocationCount = table.Column<int>(type: "integer", nullable: true),
                    CurrentSoftware = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Features = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Pains = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Timeframe = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    Phone = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    SalesEnquiry = table.Column<bool>(type: "boolean", nullable: false),
                    PricingAsked = table.Column<bool>(type: "boolean", nullable: false),
                    MigrationAsked = table.Column<bool>(type: "boolean", nullable: false),
                    DemoAsked = table.Column<bool>(type: "boolean", nullable: false),
                    TrialAsked = table.Column<bool>(type: "boolean", nullable: false),
                    BookingClicked = table.Column<bool>(type: "boolean", nullable: false),
                    Customer = table.Column<bool>(type: "boolean", nullable: false),
                    CustomerAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClinicalMessages = table.Column<int>(type: "integer", nullable: false),
                    QuestionsAsked = table.Column<int>(type: "integer", nullable: false),
                    LastQuestion = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    InterestRecorded = table.Column<bool>(type: "boolean", nullable: false),
                    EmailConsent = table.Column<bool>(type: "boolean", nullable: false),
                    SmsConsent = table.Column<bool>(type: "boolean", nullable: false),
                    Mobile = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeadLinkedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Summary = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Sentiment = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    Objections = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    MissedOpportunity = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    NextStep = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    AiSummary = table.Column<bool>(type: "boolean", nullable: false),
                    AnalysedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ClearedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebChatProfile", x => x.ChatId);
                    table.ForeignKey(
                        name: "FK_WebChatProfile_SupportChat_ChatId",
                        column: x => x.ChatId,
                        principalTable: "SupportChat",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WebDailyStat",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Dimension = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Sessions = table.Column<int>(type: "integer", nullable: false),
                    Visitors = table.Column<int>(type: "integer", nullable: false),
                    PageViews = table.Column<int>(type: "integer", nullable: false),
                    EngagedSeconds = table.Column<int>(type: "integer", nullable: false),
                    PricingSessions = table.Column<int>(type: "integer", nullable: false),
                    Chats = table.Column<int>(type: "integer", nullable: false),
                    Leads = table.Column<int>(type: "integer", nullable: false),
                    BookingClicks = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebDailyStat", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WebSession",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    VisitorId = table.Column<Guid>(type: "uuid", nullable: true),
                    StartedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LandingPath = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    ReferrerHost = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Channel = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    UtmSource = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmMedium = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    UtmCampaign = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UtmTerm = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    UtmContent = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Country = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: true),
                    Region = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    City = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    TimeZone = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Device = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Os = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    Browser = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    PageViews = table.Column<int>(type: "integer", nullable: false),
                    EngagedSeconds = table.Column<int>(type: "integer", nullable: false),
                    PricingViews = table.Column<int>(type: "integer", nullable: false),
                    FeatureViews = table.Column<int>(type: "integer", nullable: false),
                    Returning = table.Column<bool>(type: "boolean", nullable: false),
                    IsBot = table.Column<bool>(type: "boolean", nullable: false),
                    ChatId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true),
                    ChatOpened = table.Column<bool>(type: "boolean", nullable: false),
                    BookingClicked = table.Column<bool>(type: "boolean", nullable: false),
                    PracticeType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebSession", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WebVisitor",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Key = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    FirstSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Visits = table.Column<int>(type: "integer", nullable: false),
                    ConsentUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LeadId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebVisitor", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WebEvent",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionId = table.Column<Guid>(type: "uuid", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Path = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Group = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WebEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WebEvent_WebSession_SessionId",
                        column: x => x.SessionId,
                        principalTable: "WebSession",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000001"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,marketing.web-insights:view,marketing.scoring:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000002"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.retention:edit,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,billing.accounts:edit,billing.money:edit,billing.approve:edit,billing.outstanding:view,billing.outstanding:edit,billing.notices:view,billing.notices:edit,billing.export:view,billing.prices:edit,billing.forecast:edit,support.tickets:view,support.tickets:edit,support.settings:edit,support.supervise:edit,support.access:edit,support.access-approve:edit,calls.calls:edit,calls.outbound-ai:edit,technical.workspace:edit,knowledge.published:view,knowledge.articles:view,knowledge.articles:edit,knowledge.oversight:edit,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,marketing.web-insights:view,marketing.scoring:edit,admin.staff:view,admin.staff:create,admin.staff:edit,admin.roles:view,admin.roles:create,admin.roles:edit,admin.roles:delete,admin.audit:view,admin.integrations:view,admin.ai:view,admin.self-approve:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000005"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,marketing.web-insights:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000007"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,marketing.marketing:edit,marketing.web-insights:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000008"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,marketing.web-insights:view,marketing.scoring:edit,");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLead_Band",
                table: "MarketingLead",
                column: "Band");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLeadHotAlert_EmailedUtc",
                table: "MarketingLeadHotAlert",
                column: "EmailedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_MarketingLeadHotAlert_LeadId_CreatedUtc",
                table: "MarketingLeadHotAlert",
                columns: new[] { "LeadId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WebChatProfile_AnalysedUtc",
                table: "WebChatProfile",
                column: "AnalysedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebChatProfile_CreatedUtc",
                table: "WebChatProfile",
                column: "CreatedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebChatProfile_LeadId",
                table: "WebChatProfile",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_WebChatProfile_TicketId",
                table: "WebChatProfile",
                column: "TicketId");

            migrationBuilder.CreateIndex(
                name: "IX_WebDailyStat_Date_Dimension_Key",
                table: "WebDailyStat",
                columns: new[] { "Date", "Dimension", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebEvent_AtUtc",
                table: "WebEvent",
                column: "AtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebEvent_SessionId_AtUtc",
                table: "WebEvent",
                columns: new[] { "SessionId", "AtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_ChatId",
                table: "WebSession",
                column: "ChatId");

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_Key",
                table: "WebSession",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_LastSeenUtc",
                table: "WebSession",
                column: "LastSeenUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_LeadId",
                table: "WebSession",
                column: "LeadId");

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_StartedUtc",
                table: "WebSession",
                column: "StartedUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebSession_VisitorId",
                table: "WebSession",
                column: "VisitorId");

            migrationBuilder.CreateIndex(
                name: "IX_WebVisitor_Key",
                table: "WebVisitor",
                column: "Key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WebVisitor_LastSeenUtc",
                table: "WebVisitor",
                column: "LastSeenUtc");

            migrationBuilder.CreateIndex(
                name: "IX_WebVisitor_LeadId",
                table: "WebVisitor",
                column: "LeadId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MarketingLeadHotAlert");

            migrationBuilder.DropTable(
                name: "WebChatProfile");

            migrationBuilder.DropTable(
                name: "WebDailyStat");

            migrationBuilder.DropTable(
                name: "WebEvent");

            migrationBuilder.DropTable(
                name: "WebVisitor");

            migrationBuilder.DropTable(
                name: "WebSession");

            migrationBuilder.DropIndex(
                name: "IX_MarketingLead_Band",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "Band",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "BandChangedUtc",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "ChatContactDetails",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "ChatMigration",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "ChatPracticeDetails",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "ChatPricingQuestion",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentChats",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "IntentTrials",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "LocationCount",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "PracticeType",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "PractitionerCount",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "WebPricingVisit",
                table: "MarketingLead");

            migrationBuilder.DropColumn(
                name: "WebReturning",
                table: "MarketingLead");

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
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000005"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,trials.trials:edit,billing.accounts:view,calls.calls:edit,calls.outbound-ai:edit,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000007"),
                column: "Permissions",
                value: ",customers.records:view,customers.records:edit,customers.dashboard:view,customers.insights:view,trials.trials:view,knowledge.published:view,knowledge.articles:view,marketing.marketing:view,marketing.marketing:edit,");

            migrationBuilder.UpdateData(
                table: "StaffRoleDefinition",
                keyColumn: "Id",
                keyValue: new Guid("6b1c0f0e-0000-4000-8000-000000000008"),
                column: "Permissions",
                value: ",customers.records:view,customers.dashboard:view,customers.revenue:view,customers.retention:view,customers.insights:view,trials.trials:view,knowledge.published:view,marketing.marketing:view,marketing.marketing:edit,marketing.oversight:edit,");
        }
    }
}
