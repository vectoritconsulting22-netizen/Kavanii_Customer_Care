using System.Linq.Expressions;
using System.Security.Claims;
using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.Authorization;

namespace Kavanii.BackOffice.Api.Security;

/// <summary>One thing a role can be allowed to do, and the actions on it that are really enforced.</summary>
public sealed record PermissionFeature(string Key, string Name, string Description, string[] Actions);

/// <summary>A group of features, as shown on the Roles and Permissions screen.</summary>
public sealed record PermissionArea(string Key, string Name, string Description, string Icon, PermissionFeature[] Features);

/// <summary>
/// The permission catalogue. A permission is "feature:action" (for example "support.tickets:edit"). Every key here is
/// checked somewhere in the API: through a policy (<see cref="Perms.Policy"/>) or an inline <see cref="Perms.Can"/>.
/// Nothing is listed that doesn't change what someone can do.
/// </summary>
public static class Perms
{
    public const string ClaimType = "perm";
    public const string PolicyPrefix = "perm:";

    public const string View = "view";
    public const string Create = "create";
    public const string Edit = "edit";
    public const string Delete = "delete";

    public static readonly string[] ActionOrder = [View, Create, Edit, Delete];

    // Customers
    public const string CustomersView = "customers.records:view";
    public const string CustomersEdit = "customers.records:edit";
    public const string DashboardView = "customers.dashboard:view";
    public const string RevenueView = "customers.revenue:view";
    public const string InsightsView = "customers.insights:view";
    public const string RetentionView = "customers.retention:view";
    public const string RetentionEdit = "customers.retention:edit";

    // Trials
    public const string TrialsView = "trials.trials:view";
    public const string TrialsEdit = "trials.trials:edit";

    // Billing
    public const string BillingView = "billing.accounts:view";
    public const string BillingEdit = "billing.accounts:edit";
    public const string PricesEdit = "billing.prices:edit";
    public const string ForecastEdit = "billing.forecast:edit";
    public const string MoneyEdit = "billing.money:edit";
    public const string MoneyApprove = "billing.approve:edit";
    public const string OutstandingView = "billing.outstanding:view";
    public const string OutstandingEdit = "billing.outstanding:edit";
    public const string ExportView = "billing.export:view";
    public const string NoticesView = "billing.notices:view";
    public const string NoticesEdit = "billing.notices:edit";

    // Support desk
    public const string TicketsView = "support.tickets:view";
    public const string TicketsEdit = "support.tickets:edit";
    public const string TicketsDelete = "support.tickets:delete";
    public const string DeskSettingsEdit = "support.settings:edit";
    public const string DeskSupervise = "support.supervise:edit";
    public const string AccessResetsEdit = "support.access:edit";
    public const string AccessResetsApprove = "support.access-approve:edit";

    // Contact centre
    public const string CallsUse = "calls.calls:edit";
    public const string OutboundAiUse = "calls.outbound-ai:edit";

    // Technical
    public const string TechnicalUse = "technical.workspace:edit";

    // Knowledge base
    public const string KnowledgePublishedView = "knowledge.published:view";
    public const string KnowledgeDraftsView = "knowledge.articles:view";
    public const string KnowledgeEdit = "knowledge.articles:edit";
    public const string KnowledgeOversight = "knowledge.oversight:edit";

    // Marketing
    public const string MarketingView = "marketing.marketing:view";
    public const string MarketingEdit = "marketing.marketing:edit";
    public const string MarketingOversight = "marketing.oversight:edit";
    public const string MarketingSeoEdit = "marketing.seo:edit";
    public const string MarketingContentEdit = "marketing.content:edit";

    /// <summary>Website and chat analytics totals (Marketing → Website and chat). Marketing view also opens them.</summary>
    public const string WebInsightsView = "marketing.web-insights:view";

    /// <summary>Lead scoring weights, Hot and Warm bands and hot-lead alerts. Marketing oversight also allows it.</summary>
    public const string ScoringEdit = "marketing.scoring:edit";

    /// <summary>Delete a lead for good, with its history (Platform owner by default). Do-not-contact leads are kept.</summary>
    public const string LeadsDelete = "marketing.leads:delete";

    // Growth
    /// <summary>The referral program (D7): Growth → Referrals and the Customer 360 card.</summary>
    public const string ReferralsView = "growth.referrals:view";

    /// <summary>Review, link and reject referrals, and reverse rewards. The program settings need prices and promotions.</summary>
    public const string ReferralsEdit = "growth.referrals:edit";

    // Administration
    public const string StaffView = "admin.staff:view";
    public const string StaffCreate = "admin.staff:create";
    public const string StaffEdit = "admin.staff:edit";
    public const string RolesView = "admin.roles:view";
    public const string RolesCreate = "admin.roles:create";
    public const string RolesEdit = "admin.roles:edit";
    public const string RolesDelete = "admin.roles:delete";
    public const string AuditView = "admin.audit:view";
    public const string ConnectionsView = "admin.integrations:view";
    public const string AiAdminView = "admin.ai:view";
    public const string SelfApprove = "admin.self-approve:edit";

    public static readonly PermissionArea[] Catalogue =
    [
        new("customers", "Customers", "Practices that use Kavanii: their records, the dashboard and insights.", "customers",
        [
            new("customers.records", "Customer records",
                "Customer 360: each practice's details, contacts and notes. Edit adds contacts and notes and changes the profile.",
                [View, Edit]),
            new("customers.dashboard", "Home dashboard", "The Home page tiles and the needs-attention list.", [View]),
            new("customers.revenue", "Revenue figures",
                "MRR, ARR, churn and money questions on the dashboard and in Ask, and the Revenue analytics page with its exports.",
                [View]),
            new("customers.retention", "Retention",
                "The Retention page: customers at risk of leaving, why, and what to do. Edit records retention offers and " +
                "their outcomes (discounts over the limit still need a Platform Owner to approve).", [View, Edit]),
            new("customers.insights", "Ask & insights", "Customer health, the forecast and Ask Kavanii Back Office.", [View]),
        ]),
        new("trials", "Trials", "Practices on a free trial.", "trials",
        [
            new("trials.trials", "Trials",
                "The trials list. Edit extends, assigns and converts trials and writes AI follow-ups.", [View, Edit]),
        ]),
        new("billing", "Billing & pricing", "Subscriptions, invoices and what Kavanii charges.", "billing",
        [
            new("billing.accounts", "Subscriptions & invoices",
                "Billing accounts, invoices and payments. Edit sends checkout links, extends trials, sets legacy prices, " +
                "gives small discounts and cancels. Refunds and credits are under Refunds, credits and charges.", [View, Edit]),
            new("billing.money", "Refunds, credits and charges",
                "Ask for refunds, credit notes, one-off charges and changes to a practice's AI or SMS credits. Amounts at or " +
                "under the approval limit happen straight away; bigger ones wait for a second person.", [Edit]),
            new("billing.approve", "Approve money requests",
                "Approve or reject someone else's refund, credit, charge or discount that is over the approval limit. " +
                "Nobody can approve their own request.", [Edit]),
            new("billing.outstanding", "Unpaid invoices",
                "The list of unpaid invoices, how overdue they are and the reminders sent. Edit sends reminders and asks " +
                "practices for new card details.", [View, Edit]),
            new("billing.notices", "Billing notices",
                "The notices practices get about their plan and payments (trial ending, payment failed, price changes) and " +
                "the log of what was sent. Edit changes the wording and timing, and sends failed ones again.", [View, Edit]),
            new("billing.export", "Accounting export",
                "Download invoices, payments, refunds and credit notes as CSV files, including the Xero import file.", [View]),
            new("billing.prices", "Prices & plans", "Plan prices, add-ons, discounts, promotions and pricing policies.", [Edit]),
            new("billing.forecast", "Forecast assumptions", "The growth and churn assumptions behind the revenue forecast.",
                [Edit]),
        ]),
        new("support", "Support desk", "Helping practices: tickets, chats and practice access.", "support",
        [
            new("support.tickets", "Tickets & chats",
                "The support desk queues, tickets and live chats. Edit replies, assigns, changes status and takes chats. " +
                "Delete removes junk tickets for good.",
                [View, Edit, Delete]),
            new("support.settings", "Desk settings",
                "Assignment rules, SLA policies, categories, the support team and ticket imports.", [Edit]),
            new("support.supervise", "Supervise the desk",
                "Transfer other people's chats and remove their time entries.", [Edit]),
            new("support.access", "Practice access resets",
                "Verify a practice and reset its owner's password or MFA.", [Edit]),
            new("support.access-approve", "Approve access resets",
                "Approve a reset someone else started (the second person in the two-person check).", [Edit]),
        ]),
        new("calls", "Contact centre", "Phone calls through Twilio.", "calls",
        [
            new("calls.calls", "Phone calls", "Answer, make and transfer calls, and see the call log.", [Edit]),
            new("calls.outbound-ai", "AI-assisted outbound calls",
                "Start outbound calls with the AI agent and record call consent.", [Edit]),
        ]),
        new("technical", "Technical workspace", "Product problems Support passes on, with customer details hidden.",
            "technical",
        [
            new("technical.workspace", "Technical tickets", "Work sanitised tickets: work items, links and questions.", [Edit]),
        ]),
        new("knowledge", "Knowledge base", "Help articles for staff and practices.", "knowledge",
        [
            new("knowledge.published", "Published articles", "Read articles that are live.", [View]),
            new("knowledge.articles", "Drafts and reviews",
                "See drafts and articles in review. Edit writes, submits and reviews articles.", [View, Edit]),
            new("knowledge.oversight", "Manage anyone's articles",
                "Approve or send back articles they don't own.", [Edit]),
        ]),
        new("marketing", "Marketing", "Finding new practices: research, leads, SEO, content and campaigns.", "marketing",
        [
            new("marketing.marketing", "Marketing",
                "View opens research, the dashboard and the command centre, and works leads. Edit manages everything in " +
                "Marketing: campaigns, sequences, automation, usage and cost, plus all SEO and content.",
                [View, Edit]),
            new("marketing.seo", "SEO",
                "Run audits, approve SEO fixes, keep the keyword register, competitors and AI visibility. (Marketing edit includes this.)",
                [Edit]),
            new("marketing.content", "Content",
                "Write, submit and refresh content, the content studio and the media library. (Marketing edit includes this.)",
                [Edit]),
            new("marketing.oversight", "Marketing oversight",
                "Approve campaigns and content they submitted themselves, and archive campaigns.", [Edit]),
            new("marketing.web-insights", "Website and chat insights",
                "Visitor and chat totals: sources, locations, practice types and the funnel. Names need Marketing view.", [View]),
            new("marketing.scoring", "Lead scoring",
                "Change lead score weights, the Hot and Warm bands and hot-lead alerts. (Marketing oversight includes this.)",
                [Edit]),
            new("marketing.leads", "Delete leads",
                "Remove a lead for good, with its history: test leads, or ones added by mistake. Do-not-contact leads are " +
                "kept so they're never contacted again.",
                [Delete]),
        ]),
        new("growth", "Growth", "Bringing in new practices through the ones already using Kavanii.", "gift",
        [
            new("growth.referrals", "Referral program",
                "View opens Growth → Referrals and the Referrals card on a customer. Edit reviews, links and rejects referrals " +
                "and reverses rewards. The program's amounts and switch need Prices & plans.",
                [View, Edit]),
        ]),
        new("admin", "Administration", "Running the Back Office itself.", "admin",
        [
            new("admin.staff", "Staff",
                "The staff list. Create adds people; Edit changes names, roles and access and resets passwords and MFA.",
                [View, Create, Edit]),
            new("admin.roles", "Roles and permissions", "Roles and what each one can do.", [View, Create, Edit, Delete]),
            new("admin.audit", "Audit log", "Who did what, and when.", [View]),
            new("admin.integrations", "Connection to Kavanii", "The status of the link to the Kavanii app.", [View]),
            new("admin.ai", "AI status and usage", "Which AI providers are connected and what they've been used for.", [View]),
            new("admin.self-approve", "Approve own work",
                "Approve knowledge base articles they wrote themselves (normally someone else must). Never covers money: " +
                "a refund, credit or charge always needs a different person.", [Edit]),
        ]),
    ];

    public static readonly IReadOnlyList<string> All =
        Catalogue.SelectMany(a => a.Features).SelectMany(f => f.Actions.Select(x => $"{f.Key}:{x}")).ToArray();

    private static readonly HashSet<string> AllSet = [.. All];

    /// <summary>What each permission needs. Turning one on turns these on too (see <see cref="Closure"/>).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Needs = new Dictionary<string, string[]>
    {
        [TrialsView] = [CustomersView],
        [BillingView] = [CustomersView],
        [PricesEdit] = [BillingView],
        [MoneyEdit] = [BillingView],
        [MoneyApprove] = [BillingView],
        [OutstandingView] = [BillingView],
        [ExportView] = [BillingView],
        [NoticesView] = [BillingView],
        [ForecastEdit] = [InsightsView],
        [RevenueView] = [DashboardView],
        [RetentionView] = [RevenueView, CustomersView],
        [DeskSettingsEdit] = [TicketsView],
        [DeskSupervise] = [TicketsEdit],
        [TicketsDelete] = [TicketsEdit],
        [AccessResetsEdit] = [CustomersView],
        [AccessResetsApprove] = [AccessResetsEdit],
        [OutboundAiUse] = [CallsUse],
        [KnowledgeDraftsView] = [KnowledgePublishedView],
        [KnowledgeOversight] = [KnowledgeEdit],
        [MarketingView] = [CustomersView],
        [MarketingOversight] = [MarketingEdit],
        [MarketingSeoEdit] = [MarketingView],
        [MarketingContentEdit] = [MarketingView],
        [ScoringEdit] = [MarketingView],
        [LeadsDelete] = [MarketingView],
        [ReferralsView] = [CustomersView],
        [ReferralsEdit] = [ReferralsView],
        [StaffCreate] = [RolesView],
        [StaffEdit] = [RolesView],
        [RolesView] = [StaffView],
    };

    /// <summary>Permissions a built-in Admin or Platform owner role always keeps, so nobody is locked out.</summary>
    public static readonly string[] Locked = [StaffView, StaffCreate, StaffEdit, RolesView, RolesCreate, RolesEdit, RolesDelete];

    public static bool IsKnown(string key) => AllSet.Contains(key);

    public static string FeatureOf(string key) => key[..key.IndexOf(':')];

    public static string ActionOf(string key) => key[(key.IndexOf(':') + 1)..];

    public static PermissionFeature? Feature(string featureKey) =>
        Catalogue.SelectMany(a => a.Features).FirstOrDefault(f => f.Key == featureKey);

    public static string Label(string key)
    {
        var f = Feature(FeatureOf(key));
        var action = ActionOf(key);
        return f is null ? key : f.Actions.Length == 1 ? f.Name : $"{f.Name} ({action})";
    }

    /// <summary>The set plus everything it needs: create/edit/delete need view (when the feature has it), and <see cref="Needs"/>.</summary>
    public static string[] Closure(IEnumerable<string> keys)
    {
        var result = new HashSet<string>();
        var queue = new Queue<string>(keys.Where(IsKnown));
        while (queue.Count > 0)
        {
            var k = queue.Dequeue();
            if (!result.Add(k)) continue;
            if (ActionOf(k) != View && AllSet.Contains($"{FeatureOf(k)}:{View}")) queue.Enqueue($"{FeatureOf(k)}:{View}");
            if (Needs.TryGetValue(k, out var needs)) foreach (var n in needs) queue.Enqueue(n);
        }

        return Order(result);
    }

    /// <summary>Catalogue order, so stored strings and screens are stable.</summary>
    public static string[] Order(IEnumerable<string> keys)
    {
        var set = keys.ToHashSet();
        return All.Where(set.Contains).ToArray();
    }

    public static string Encode(IEnumerable<string> keys)
    {
        var ordered = Order(keys);
        return ordered.Length == 0 ? "" : "," + string.Join(',', ordered) + ",";
    }

    public static string[] Decode(string? stored) =>
        Order((stored ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries));

    // ---------- Built-in roles: what each could do before roles were editable ----------

    private static readonly string[] AdminSet =
    [
        CustomersView, CustomersEdit, DashboardView, RevenueView, InsightsView, RetentionView, RetentionEdit, TrialsView,
        TrialsEdit, BillingView, BillingEdit, ForecastEdit, TicketsView, TicketsEdit, DeskSettingsEdit, DeskSupervise, AccessResetsEdit,
        AccessResetsApprove, CallsUse, OutboundAiUse, TechnicalUse, KnowledgePublishedView, KnowledgeDraftsView,
        KnowledgeEdit, KnowledgeOversight, MarketingView, MarketingEdit, MarketingOversight, WebInsightsView, ScoringEdit, StaffView, StaffCreate, StaffEdit, RolesView,
        RolesCreate, RolesEdit, RolesDelete, AuditView, ConnectionsView, AiAdminView, MoneyEdit, MoneyApprove,
        OutstandingEdit, ExportView, NoticesEdit, ReferralsView, ReferralsEdit,
    ];

    public static string[] Defaults(StaffRole role) => Closure(role switch
    {
        StaffRole.Admin => AdminSet,
        StaffRole.PlatformOwner => [.. AdminSet, PricesEdit, SelfApprove, TicketsDelete, LeadsDelete],
        StaffRole.Billing =>
        [
            CustomersView, CustomersEdit, DashboardView, RevenueView, InsightsView, RetentionView, RetentionEdit, TrialsView, BillingView, BillingEdit,
            ForecastEdit, TicketsView, KnowledgePublishedView, KnowledgeDraftsView, MoneyEdit, OutstandingEdit, ExportView,
            NoticesEdit, ReferralsView,
        ],
        StaffRole.Support =>
        [
            CustomersView, CustomersEdit, DashboardView, InsightsView, TrialsView, BillingView, TicketsView, TicketsEdit,
            AccessResetsEdit, CallsUse, TechnicalUse, KnowledgePublishedView, KnowledgeDraftsView, KnowledgeEdit, ReferralsView,
        ],
        StaffRole.Sales =>
        [
            CustomersView, CustomersEdit, DashboardView, RevenueView, InsightsView, RetentionView, TrialsView, TrialsEdit, BillingView,
            CallsUse, OutboundAiUse, KnowledgePublishedView, KnowledgeDraftsView, MarketingView, WebInsightsView, ReferralsView,
            ReferralsEdit,
        ],
        StaffRole.Technical => [TechnicalUse, KnowledgePublishedView],
        StaffRole.Marketing =>
        [
            CustomersView, CustomersEdit, DashboardView, InsightsView, TrialsView, KnowledgePublishedView,
            KnowledgeDraftsView, MarketingView, MarketingEdit, WebInsightsView, ReferralsView, ReferralsEdit,
        ],
        _ => [],
    });

    /// <summary>
    /// The responsibilities a set of permissions amounts to, for things that aren't security checks (which call queue
    /// someone answers, who owns a lead they add, labels). Highest first.
    /// </summary>
    public static StaffRole[] Responsibilities(IEnumerable<string> keys)
    {
        var set = keys.ToHashSet();
        var held = new List<StaffRole>();
        if (set.Contains(PricesEdit)) held.Add(StaffRole.PlatformOwner);
        if (set.Contains(StaffEdit)) held.Add(StaffRole.Admin);
        if (set.Contains(BillingEdit)) held.Add(StaffRole.Billing);
        if (set.Contains(TicketsEdit)) held.Add(StaffRole.Support);
        if (set.Contains(TrialsEdit)) held.Add(StaffRole.Sales);
        if (set.Contains(TechnicalUse)) held.Add(StaffRole.Technical);
        if (set.Contains(MarketingEdit)) held.Add(StaffRole.Marketing);
        return StaffAccess.Decode(StaffAccess.Encode(held));
    }

    /// <summary>
    /// The extra built-in roles (job roles, not new responsibilities): each maps to an existing responsibility for
    /// queues and labels; the permissions are what differ.
    /// </summary>
    public static readonly (Guid Id, string Name, string Description, StaffRole Responsibility, string[] Permissions)[] JobRoles =
    [
        (new("6b1c0f0e-0000-4000-8000-000000000008"), "Marketing manager",
            "Runs marketing: approves campaigns and content, sets automation and spending caps, sees revenue.", StaffRole.Marketing,
            [CustomersView, DashboardView, RevenueView, InsightsView, RetentionView, TrialsView, KnowledgePublishedView,
             MarketingView, MarketingEdit, MarketingOversight, WebInsightsView, ScoringEdit]),
        (new("6b1c0f0e-0000-4000-8000-000000000009"), "SEO specialist",
            "Audits the website, approves SEO fixes and keeps the keyword register. Sees the rest of Marketing.",
            StaffRole.Marketing, [CustomersView, KnowledgePublishedView, MarketingView, MarketingSeoEdit]),
        (new("6b1c0f0e-0000-4000-8000-00000000000a"), "Content manager",
            "Writes and refreshes content, runs the content studio and media library. Sees the rest of Marketing.",
            StaffRole.Marketing, [CustomersView, KnowledgePublishedView, KnowledgeDraftsView, MarketingView, MarketingContentEdit]),
        (new("6b1c0f0e-0000-4000-8000-00000000000b"), "Sales manager",
            "Leads the sales team: trials, the pipeline, assignments, sales calls and revenue.", StaffRole.Sales,
            [CustomersView, CustomersEdit, DashboardView, RevenueView, InsightsView, RetentionView, RetentionEdit, TrialsView,
             TrialsEdit, BillingView, CallsUse, OutboundAiUse, KnowledgePublishedView, KnowledgeDraftsView, MarketingView]),
        (new("6b1c0f0e-0000-4000-8000-00000000000c"), "Sales rep",
            "Works leads and trials: follow-ups, demos and sales calls. No revenue figures.", StaffRole.Sales,
            [CustomersView, DashboardView, TrialsView, TrialsEdit, CallsUse, OutboundAiUse, KnowledgePublishedView, MarketingView]),
        (new("6b1c0f0e-0000-4000-8000-00000000000d"), "Read-only",
            "Sees customers, trials, the dashboard, marketing and the knowledge base. Changes nothing.", StaffRole.Marketing,
            [CustomersView, DashboardView, TrialsView, KnowledgePublishedView, MarketingView]),
    ];

    /// <summary>
    /// Starter finance roles (Phase 2, money operations). Seeded like <see cref="JobRoles"/>; Admins can change or copy them.
    /// </summary>
    public static readonly (Guid Id, string Name, string Description, StaffRole Responsibility, string[] Permissions)[] FinanceJobRoles =
    [
        (new("6b1c0f0e-0000-4000-8000-00000000000e"), "Finance admin",
            "Runs the money side: refunds, credits, one-off charges, unpaid invoices, approvals and the accounting export.",
            StaffRole.Billing,
            [CustomersView, DashboardView, RevenueView, BillingView, BillingEdit, MoneyEdit, MoneyApprove, OutstandingEdit,
             ExportView, NoticesEdit, AuditView, KnowledgePublishedView]),
        (new("6b1c0f0e-0000-4000-8000-00000000000f"), "Customer success",
            "Looks after paying practices: their billing, unpaid invoices and reminders, and support tickets. Can't move money.",
            StaffRole.Support,
            [CustomersView, CustomersEdit, DashboardView, InsightsView, TrialsView, BillingView, OutstandingEdit, NoticesView,
             TicketsView, KnowledgePublishedView, KnowledgeDraftsView]),
        (new("6b1c0f0e-0000-4000-8000-000000000010"), "Read-only auditor",
            "Sees billing, unpaid invoices, the accounting export and the audit log. Changes nothing.", StaffRole.Billing,
            [CustomersView, DashboardView, RevenueView, BillingView, OutstandingView, ExportView, NoticesView, AuditView,
             KnowledgePublishedView]),
    ];

    // ---------- Checks ----------

    public static string Policy(string permission) => PolicyPrefix + permission;

    /// <summary>True when the signed-in person holds any of <paramref name="any"/>.</summary>
    public static bool Can(ClaimsPrincipal user, params string[] any) =>
        any.Any(p => user.HasClaim(ClaimType, p));

    public static bool Can(StaffUser user, params string[] any)
    {
        var held = Decode(user.Permissions);
        return any.Any(held.Contains);
    }

    /// <summary>A database filter: staff holding any of <paramref name="any"/>.</summary>
    public static Expression<Func<StaffUser, bool>> Any(params string[] any)
    {
        var s = Expression.Parameter(typeof(StaffUser), "s");
        var stored = Expression.Property(s, nameof(StaffUser.Permissions));
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        Expression? body = null;
        foreach (var p in any.Distinct())
        {
            Expression test = Expression.Call(stored, contains, Expression.Constant($",{p},"));
            body = body is null ? test : Expression.OrElse(body, test);
        }

        return Expression.Lambda<Func<StaffUser, bool>>(body ?? Expression.Constant(false), s);
    }

    /// <summary>One policy per permission, named <see cref="Policy"/>.</summary>
    public static AuthorizationBuilder AddPermissionPolicies(this AuthorizationBuilder builder)
    {
        foreach (var p in All)
            builder.AddPolicy(Policy(p), b => b.AddAuthenticationSchemes(AuthSchemes.Staff).RequireAuthenticatedUser()
                .RequireClaim(ClaimType, p));
        return builder;
    }

    /// <summary>Where the permissions say a person should land and what they'll see, for previews.</summary>
    public static string AccessLevel(int held) =>
        held == 0 ? "No access" : held * 3 < All.Count ? "Limited access" : held * 3 < All.Count * 2 ? "Partial access" : "Broad access";
}
