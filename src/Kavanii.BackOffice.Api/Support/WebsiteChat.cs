using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

/// <summary>
/// The website chat as staff set it up (Support → Website chat): whether it's on, how it looks, which websites may use
/// it, and where it goes on Kavanii's website. Saved in the app (stored settings), so changes apply straight away: the
/// widget reads <c>/api/public/chat/config</c> each time a page loads, and the browser check reads the allowed websites
/// on every call.
/// </summary>
public static partial class WebsiteChat
{
    public const string EnabledKey = "Chat:Website:Enabled";
    public const string TitleKey = "Chat:Website:Title";
    public const string ColourKey = "Chat:Website:Colour";
    public const string GreetingKey = "Chat:Website:Greeting";
    public const string PositionKey = "Chat:Website:Position";
    public const string OriginsKey = "Web:ChatOrigins";
    public const string PublicUrlKey = "Chat:Website:PublicUrl";
    public const string ScriptPathKey = "Chat:Website:ScriptPath";
    public const string LayoutPathKey = "Chat:Website:LayoutPath";

    /// <summary>Where visitors book a call with sales (a Calendly link) when no salesperson is online.</summary>
    public const string BookingUrlKey = "Chat:Website:BookingUrl";

    /// <summary>The welcome shown once the visitor has given their name and email, with buttons to pick a first question.</summary>
    public const string WelcomeKey = "Chat:Website:Welcome";

    /// <summary>The welcome's buttons (<see cref="WebsiteChatQuickReplies"/>, saved as JSON): each answers, books a demo or finds the team.</summary>
    public const string QuickRepliesKey = "Chat:Website:QuickReplies";

    public const string DefaultTitle = "Let's Talk Kavanii";
    public const string DefaultColour = "#0f6e6e";
    public const string DefaultGreeting = "Hi there! Pop in your name and email to get started.";

    /// <summary>Earlier standard wording: a setting still holding it shows today's standard wording instead.</summary>
    private const string OldTitle = "Chat with Kavanii";
    private const string OldGreeting =
        "Ask us anything about Kavanii. Our assistant answers first, and a person from Kavanii support can take over.";
    public const string DefaultScriptPath = "public/kavanii-chat.js";
    public const string DefaultWelcome =
        "\U0001F44B Hi! Welcome to Kavanii.\n\nDiscover how our AI-powered practice management software can simplify your " +
        "practice, reduce administration and improve patient care.\n\nHow can I help you today?";

    public static readonly string[] Keys =
        [EnabledKey, TitleKey, ColourKey, GreetingKey, PositionKey, OriginsKey, PublicUrlKey, ScriptPathKey, LayoutPathKey, BookingUrlKey,
         WelcomeKey, QuickRepliesKey];

    public static bool Enabled(IConfiguration c) => c.GetValue(EnabledKey, true);

    public static string Title(IConfiguration c) => V(c, TitleKey) is { } v && v != OldTitle ? v : DefaultTitle;

    public static string Colour(IConfiguration c) => V(c, ColourKey) is { } v && ColourPattern().IsMatch(v) ? v : DefaultColour;

    public static string Greeting(IConfiguration c) => V(c, GreetingKey) is { } v && v != OldGreeting ? v : DefaultGreeting;

    public static string Welcome(IConfiguration c) => V(c, WelcomeKey) ?? DefaultWelcome;

    /// <summary>The welcome's buttons. "none" saved means no buttons.</summary>
    public static IReadOnlyList<QuickReply> QuickReplies(IConfiguration c) => WebsiteChatQuickReplies.From(V(c, QuickRepliesKey));

    public static List<string> SplitReplies(string value) =>
        value.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();

    public static string Position(IConfiguration c) => V(c, PositionKey) == "left" ? "left" : "right";

    public static string ScriptPath(IConfiguration c) => WebsiteSettings.Folder(V(c, ScriptPathKey)) ?? DefaultScriptPath;

    public static string? LayoutPath(IConfiguration c) => WebsiteSettings.Folder(V(c, LayoutPathKey));

    /// <summary>The sales booking link (https), or null when none is set.</summary>
    public static string? BookingUrl(IConfiguration c) => V(c, BookingUrlKey) is { } v && Validate(BookingUrlKey, v) is null ? v : null;

    /// <summary>The websites allowed to run the chat: scheme and host (and port), as browsers send them.</summary>
    public static IReadOnlyList<string> Origins(IConfiguration c) =>
        (c[OriginsKey] ?? "").Split([',', '\n', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(o => o.TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The browser check for /api/public/chat, read live so a saved change applies without a restart.</summary>
    public static bool OriginAllowed(IConfiguration c, string origin) =>
        Origins(c).Contains(origin.TrimEnd('/'), StringComparer.OrdinalIgnoreCase);

    /// <summary>The address the widget calls: the saved public address, else the address this request came in on.</summary>
    public static string PublicUrl(IConfiguration c, HttpRequest request) =>
        (V(c, PublicUrlKey) ?? $"{request.Scheme}://{request.Host}").TrimEnd('/');

    /// <summary>Where the published loader is served on the website: the repository path without public/ or static/.</summary>
    public static string ScriptUrl(string path)
    {
        foreach (var root in new[] { "public/", "static/", "wwwroot/" })
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return "/" + path[root.Length..];
        return "/" + path;
    }

    /// <summary>The one line that goes on every page of a website.</summary>
    public static string Snippet(string api) =>
        $"<script src=\"{api}/widget/chat-widget.js\" data-api=\"{api}\" defer></script>";

    /// <summary>The small file published to the website: it loads the widget from the Back Office.</summary>
    public static string Loader(string api) =>
        "/* Kavanii website chat, published from the Kavanii Back Office (Support > Website chat).\n" +
        " * How it looks and whether it's on are set there; this file only loads it. */\n" +
        "(function () {\n" +
        "  if (window.KavaniiChatWidget || document.querySelector('script[data-kavanii-chat]')) return;\n" +
        "  var s = document.createElement('script');\n" +
        $"  s.src = '{api}/widget/chat-widget.js';\n" +
        $"  s.setAttribute('data-api', '{api}');\n" +
        "  s.setAttribute('data-kavanii-chat', '');\n" +
        "  s.defer = true;\n" +
        "  document.head.appendChild(s);\n" +
        "})();\n";

    /// <summary>
    /// The layout with the loader's script tag added just before the last &lt;/body&gt;. Unchanged when it's already
    /// there; null when the file has no &lt;/body&gt; to put it before.
    /// </summary>
    public static string? AddToLayout(string layout, string scriptUrl)
    {
        if (layout.Contains(scriptUrl, StringComparison.Ordinal)) return layout;
        var at = layout.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var tag = $"<script src=\"{scriptUrl}\" defer></script>";
        var lineStart = at == 0 ? 0 : layout.LastIndexOf('\n', at - 1) + 1;
        var lead = layout[lineStart..at];
        var newline = layout.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        // </body> on its own line: the tag goes on the line above, indented one step more. Otherwise just before it.
        return lead.Trim().Length == 0
            ? layout[..lineStart] + lead + "  " + tag + newline + layout[lineStart..]
            : layout[..at] + tag + layout[at..];
    }

    /// <summary>Checks one setting. Null when it's fine.</summary>
    public static string? Validate(string key, string value)
    {
        switch (key)
        {
            case EnabledKey:
                return value is "true" or "false" ? null : "Choose on or off.";
            case TitleKey:
                return value.Length <= 40 ? null : "Keep the title to 40 characters.";
            case ColourKey:
                return ColourPattern().IsMatch(value) ? null : "Enter a colour like #0f6e6e.";
            case GreetingKey:
                return value.Length <= 300 ? null : "Keep the greeting to 300 characters.";
            case WelcomeKey:
                return value.Length <= 600 ? null : "Keep the welcome to 600 characters.";
            case QuickRepliesKey:
                return value == "none" ? null : WebsiteChatQuickReplies.Validate(WebsiteChatQuickReplies.From(value));
            case PositionKey:
                return value is "right" or "left" ? null : "Choose right or left.";
            case PublicUrlKey:
                return Uri.TryCreate(value, UriKind.Absolute, out var u) && u.Scheme == "https" && u.AbsolutePath is "/" or ""
                    ? null : "Enter the Back Office's public address, like https://support.kavanii.com.au (https, no path).";
            case ScriptPathKey:
                return WebsiteSettings.Folder(value) is { } p && p.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
                    ? null : "Enter a .js file in the website repository, for example public/kavanii-chat.js.";
            case BookingUrlKey:
                return Uri.TryCreate(value, UriKind.Absolute, out var b) && b.Scheme == "https" && !value.Any(char.IsWhiteSpace) &&
                       value.Length <= 300
                    ? null : "Enter the booking link, like https://calendly.com/kavanii/demo (https).";
            case LayoutPathKey:
                return WebsiteSettings.Folder(value) is not null ? null
                    : "Enter the layout file in the website repository, for example src/layouts/BaseLayout.astro.";
            case OriginsKey:
                foreach (var o in value.Split([',', '\n', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Uri.TryCreate(o, UriKind.Absolute, out var origin) || origin.AbsolutePath is not ("/" or "") ||
                        !string.IsNullOrEmpty(origin.Query) ||
                        !(origin.Scheme == "https" || (origin.Scheme == "http" && origin.IsLoopback)))
                        return $"\"{o}\" isn't a website address. Use the start of the address only, like https://kavanii.com.au.";
                }
                return null;
        }
        return "This setting can't be changed here.";
    }

    private static string? V(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColourPattern();
}

public sealed record WebsiteChatSaveRequest(bool? Enabled, string? Title, string? Colour, string? Greeting, string? Position,
    IReadOnlyList<string>? Origins, string? PublicUrl, string? ScriptPath, string? LayoutPath, string? BookingUrl = null,
    WebsiteIntelligenceSettings? Intelligence = null, string? Welcome = null, IReadOnlyList<QuickReply>? QuickReplies = null);

/// <summary>Privacy and tracking, retention, and the sales side of the chat (Support → Website chat). Null = leave as it is.</summary>
public sealed record WebsiteIntelligenceSettings(bool? Tracking, string? PrivacyUrl, string? PageGroups,
    IReadOnlyList<string>? AppOrigins, int? EventDays, int? SessionMonths, int? UnlinkedChatMonths, bool? Qualify,
    bool? Insights, bool? Leads, IReadOnlyList<string>? ComingSoon, string? ComingSoonReply);

public sealed record PracticeTypeOption(string Key, string Label, string Group);

public sealed record WebsiteChatCheck(string Key, string Label, bool Ok, string Detail);

public sealed record WebsiteChatPublishDto(string ChangeUrl, bool PullRequest, string ScriptUrl, bool LayoutChanged, string Message);

public sealed record WebsiteChatDto(bool Enabled, string Title, string Colour, string Greeting, string Position,
    IReadOnlyList<string> Origins, string PublicUrl, bool PublicUrlSaved, string ScriptPath, string ScriptUrl,
    string? LayoutPath, string Snippet, bool WebsiteConnected, string? WebsiteRepository, string? WebsiteSiteUrl,
    string WebsiteMode, IReadOnlyList<WebsiteChatCheck> Checks, int ChatsLast30Days, int AgentsOnline, bool CanEdit,
    string? BookingUrl, int SalesOnline, WebsiteIntelligenceSettings Intelligence, IReadOnlyList<PracticeTypeOption> PracticeTypes,
    bool AiConnected, string Welcome, IReadOnlyList<QuickReply> QuickReplies);

/// <summary>Support → Website chat (staff) and the public settings the widget reads.</summary>
public static class WebsiteChatEndpoints
{
    public static void MapWebsiteChatEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/public/chat/config", PublicConfig).WithTags("Website chat").AllowAnonymous()
            .RequireCors("public-chat").RequireRateLimiting(PublicChatRateLimit.Calls);

        var view = app.MapGroup("/api/support/website-chat").WithTags("Support desk: website chat")
            .RequireAuthorization(Policies.SupportView);
        view.MapGet("", Get);
        var admin = app.MapGroup("/api/support/website-chat").WithTags("Support desk: website chat")
            .RequireAuthorization(Policies.Admin);
        admin.MapPut("", Save);
        admin.MapPost("/publish", Publish);
    }

    /// <summary>What the widget shows. Nothing about staff or customers.</summary>
    private static IResult PublicConfig(IConfiguration config, IServiceProvider services) => Results.Ok(new
    {
        enabled = WebsiteChat.Enabled(config),
        title = WebsiteChat.Title(config),
        colour = WebsiteChat.Colour(config),
        greeting = WebsiteChat.Greeting(config),
        position = WebsiteChat.Position(config),
        welcome = WebsiteChat.Welcome(config),
        quickReplies = WebsiteChat.QuickReplies(config).Select(q => q.Label),
        // Privacy: whether the website may count visits, and the privacy policy link. The booking link stays private: the
        // widget reports link clicks and the Back Office decides which were the booking link.
        tracking = Visitors.VisitorSettings.TrackingOn(config),
        privacyUrl = Visitors.VisitorSettings.PrivacyUrl(config),
        // The chat's AI runs outside Australia (OpenAI): the privacy panel says so.
        aiOverseas = OverseasAi(services),
    });

    /// <summary>Whether the website chat's answers currently go to AI outside Australia.</summary>
    internal static bool OverseasAi(IServiceProvider services) =>
        services.GetService<Ai.AiRouter>() is { } router &&
        router.IsAvailable(Ai.AiPurposes.WebsiteChat, customerSensitive: true) &&
        router.Choose(true, Ai.AiPurposes.WebsiteChat) is { AustralianHosted: false };

    private static async Task<IResult> Get(HttpContext http, IConfiguration config, BackOfficeDbContext db, TimeProvider clock,
        CancellationToken ct) => Results.Ok(await DtoAsync(http, config, db, clock, ct));

    internal static async Task<WebsiteChatDto> DtoAsync(HttpContext http, IConfiguration config, BackOfficeDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var api = WebsiteChat.PublicUrl(config, http.Request);
        var website = WebsiteSettings.From(config);
        var origins = WebsiteChat.Origins(config);
        var since = now.AddDays(-30);
        var chats = await db.SupportTickets.AsNoTracking().CountAsync(t => t.Source == TicketSources.WebChat && t.CreatedUtc >= since, ct);
        var online = now.AddMinutes(-2);
        var agents = await db.SupportAgentPresence.AsNoTracking()
            .CountAsync(a => a.Status == AgentStatuses.Available && a.LastSeenUtc >= online, ct);
        var enabled = WebsiteChat.Enabled(config);
        var sales = (await SalesChat.OnlineSalesAsync(db, now, ct)).Count;
        var booking = WebsiteChat.BookingUrl(config);
        var siteOrigin = website.SiteUrl is { } site && Uri.TryCreate(site, UriKind.Absolute, out var su)
            ? su.GetLeftPart(UriPartial.Authority) : null;

        List<WebsiteChatCheck> checks =
        [
            new("on", "Chat is switched on", enabled, enabled ? "Visitors see the chat button." : "The button is hidden on every website."),
            new("origins", "Websites allowed", origins.Count > 0, origins.Count > 0
                ? string.Join(", ", origins)
                : "Add the website's address, or browsers will block the chat."),
            new("site", "The website is in the list", siteOrigin is not null && origins.Contains(siteOrigin, StringComparer.OrdinalIgnoreCase),
                siteOrigin is null ? "Set the website address in Settings → Website and blog."
                    : origins.Contains(siteOrigin, StringComparer.OrdinalIgnoreCase) ? siteOrigin : $"Add {siteOrigin} to the allowed websites."),
            new("address", "Back Office public address", api.StartsWith("https://", StringComparison.Ordinal) &&
                                                         !api.Contains("localhost", StringComparison.OrdinalIgnoreCase),
                api.StartsWith("https://", StringComparison.Ordinal) ? api : $"{api} isn't https: set the public address before publishing."),
            new("website", "Website repository connected", website.Configured, website.Configured
                ? $"{website.Repository} ({(website.Mode == WebsiteModes.PullRequest ? "pull requests" : "straight to " + website.Branch)})"
                : "Connect it in Settings → Website and blog to publish from here. You can still paste the code by hand."),
            new("agents", "Someone available to take chats", agents > 0, agents > 0
                ? $"{agents} online now."
                : "Nobody is available right now: the assistant answers, and visitors can leave their details."),
            new("sales", "Sales: someone online or a booking link", sales > 0 || booking is not null,
                sales > 0 ? $"{sales} salesperson{(sales == 1 ? "" : "s")} online: sales chats go straight to them."
                : booking is not null ? "No salesperson online: visitors who want sales get the booking link."
                : "No salesperson online and no booking link: sales chats wait for an email reply."),
        ];

        return new WebsiteChatDto(enabled, WebsiteChat.Title(config), WebsiteChat.Colour(config), WebsiteChat.Greeting(config),
            WebsiteChat.Position(config), origins, api, !string.IsNullOrWhiteSpace(config[WebsiteChat.PublicUrlKey]),
            WebsiteChat.ScriptPath(config), WebsiteChat.ScriptUrl(WebsiteChat.ScriptPath(config)), WebsiteChat.LayoutPath(config),
            WebsiteChat.Snippet(api), website.Configured, website.Repository, website.SiteUrl, website.Mode, checks, chats, agents,
            http.User.HasClaim(Perms.ClaimType, Perms.StaffEdit), booking, sales, IntelligenceOf(config),
            Visitors.PracticeTypes.All.Select(t => new PracticeTypeOption(t.Key, t.Label, t.Group)).ToList(),
            http.RequestServices.GetService<Ai.IAiFeatures>()?.IsAvailable(Visitors.ChatIntelligencePurposes.Insights, true) == true,
            WebsiteChat.Welcome(config), WebsiteChat.QuickReplies(config));
    }

    internal static WebsiteIntelligenceSettings IntelligenceOf(IConfiguration c) => new(
        Visitors.VisitorSettings.TrackingOn(c), Visitors.VisitorSettings.PrivacyUrl(c),
        string.IsNullOrWhiteSpace(c[Visitors.VisitorSettings.PageGroupsKey]) ? Visitors.VisitorSettings.DefaultPageGroups : c[Visitors.VisitorSettings.PageGroupsKey],
        (c[Visitors.VisitorSettings.AppOriginsKey] ?? "").Split([',', '\n', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
        Visitors.VisitorSettings.EventDays(c), Visitors.VisitorSettings.SessionMonths(c), Visitors.VisitorSettings.UnlinkedChatMonths(c),
        Visitors.ChatIntelligenceSettings.Qualify(c), Visitors.ChatIntelligenceSettings.Insights(c), Visitors.ChatIntelligenceSettings.Leads(c),
        Visitors.ChatIntelligenceSettings.ComingSoon(c).ToList(),
        string.IsNullOrWhiteSpace(c[Visitors.ChatIntelligenceSettings.ComingSoonReplyKey])
            ? Visitors.ChatIntelligenceSettings.DefaultComingSoonReply : c[Visitors.ChatIntelligenceSettings.ComingSoonReplyKey]);

    private static string? Flag(bool? value) => value is null ? null : value.Value ? "true" : "false";

    private static async Task<IResult> Save(WebsiteChatSaveRequest? request, HttpContext http, BackOfficeDbContext db,
        StoredSettingsStore store, IDataProtectionProvider protection, IServiceProvider sp, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (request is null) return Results.Problem(statusCode: 400, title: "There's nothing to save.");
        var values = new Dictionary<string, string?>
        {
            [WebsiteChat.EnabledKey] = request.Enabled is null ? null : request.Enabled.Value ? "true" : "false",
            [WebsiteChat.TitleKey] = request.Title,
            [WebsiteChat.ColourKey] = request.Colour,
            [WebsiteChat.GreetingKey] = request.Greeting,
            [WebsiteChat.PositionKey] = request.Position,
            [WebsiteChat.OriginsKey] = request.Origins is null ? null
                : string.Join(",", request.Origins.Select(o => o.Trim().TrimEnd('/')).Where(o => o.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)),
            [WebsiteChat.PublicUrlKey] = request.PublicUrl?.Trim().TrimEnd('/'),
            [WebsiteChat.ScriptPathKey] = request.ScriptPath,
            [WebsiteChat.LayoutPathKey] = request.LayoutPath,
            [WebsiteChat.BookingUrlKey] = request.BookingUrl,
            [WebsiteChat.WelcomeKey] = request.Welcome?.Replace("\r\n", "\n"),
            // An empty list saves "none" (no buttons). Checked below with the other settings.
            [WebsiteChat.QuickRepliesKey] = request.QuickReplies is null ? null
                : WebsiteChatQuickReplies.Save(request.QuickReplies.Where(q => !string.IsNullOrWhiteSpace(q.Label)).ToList()),
        };
        // Privacy, retention and the sales side: only what was sent changes (a blank text setting goes back to its default).
        var intel = new Dictionary<string, string?>();
        if (request.Intelligence is { } i)
        {
            void Set(string key, string? value, bool sent) { if (sent) intel[key] = value; }
            Set(Visitors.VisitorSettings.TrackingKey, Flag(i.Tracking), i.Tracking is not null);
            Set(Visitors.VisitorSettings.PrivacyUrlKey, i.PrivacyUrl, i.PrivacyUrl is not null);
            Set(Visitors.VisitorSettings.PageGroupsKey, i.PageGroups, i.PageGroups is not null);
            Set(Visitors.VisitorSettings.AppOriginsKey, i.AppOrigins is null ? null : string.Join(",", i.AppOrigins.Select(o => o.Trim().TrimEnd('/')).Where(o => o.Length > 0)), i.AppOrigins is not null);
            Set(Visitors.VisitorSettings.EventDaysKey, i.EventDays?.ToString(), i.EventDays is not null);
            Set(Visitors.VisitorSettings.SessionMonthsKey, i.SessionMonths?.ToString(), i.SessionMonths is not null);
            Set(Visitors.VisitorSettings.UnlinkedChatMonthsKey, i.UnlinkedChatMonths?.ToString(), i.UnlinkedChatMonths is not null);
            Set(Visitors.ChatIntelligenceSettings.QualifyKey, Flag(i.Qualify), i.Qualify is not null);
            Set(Visitors.ChatIntelligenceSettings.InsightsKey, Flag(i.Insights), i.Insights is not null);
            Set(Visitors.ChatIntelligenceSettings.LeadsKey, Flag(i.Leads), i.Leads is not null);
            Set(Visitors.ChatIntelligenceSettings.ComingSoonKey, i.ComingSoon is null ? null : i.ComingSoon.Count == 0 ? "none" : string.Join(",", i.ComingSoon), i.ComingSoon is not null);
            Set(Visitors.ChatIntelligenceSettings.ComingSoonReplyKey, i.ComingSoonReply, i.ComingSoonReply is not null);
        }
        var errors = new Dictionary<string, string[]>();
        var clean = new Dictionary<string, string?>();
        foreach (var (key, raw) in values)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value)) { clean[key] = null; continue; }
            if (WebsiteChat.Validate(key, value) is { } problem) errors[key] = [problem];
            else clean[key] = value;
        }
        foreach (var (key, raw) in intel)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value)) { clean[key] = null; continue; }
            var problem = Visitors.VisitorSettings.Keys.Contains(key) ? Visitors.VisitorSettings.Validate(key, value)
                : key == Visitors.ChatIntelligenceSettings.ComingSoonKey && value == "none" ? null
                : Visitors.ChatIntelligenceSettings.Validate(key, value);
            if (problem is not null) errors[key] = [problem];
            else clean[key] = value;
        }
        if (errors.Count > 0) return Results.Problem(statusCode: 400, title: string.Join(" ", errors.Values.SelectMany(e => e)));

        var protector = protection.CreateProtector(StoredSettingsStore.ProtectorPurpose);
        var now = clock.GetUtcNow().UtcDateTime;
        var me = http.User.FindFirst(StaffClaims.Name)?.Value ?? "Staff";
        var keys = clean.Keys.ToList();
        var existing = await db.Set<StoredSetting>().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, ct);
        foreach (var (key, value) in clean)
        {
            existing.TryGetValue(key, out var row);
            if (value is null)
            {
                if (row is not null) db.Set<StoredSetting>().Remove(row);
                continue;
            }
            if (row is null) db.Set<StoredSetting>().Add(row = new StoredSetting { Key = key });
            row.Protected = protector.Protect(value);
            row.UpdatedBy = me;
            row.UpdatedUtc = now;
        }
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(sp, ct);
        var config = sp.GetRequiredService<IConfiguration>();
        await audit.WriteStaffAsync(http.User, "support.website-chat", "website chat", AuditStatus.Success,
            $"{(WebsiteChat.Enabled(config) ? "on" : "off")}; websites [{string.Join(", ", WebsiteChat.Origins(config))}]");
        return Results.Ok(await DtoAsync(http, config, db, clock, ct));
    }

    /// <summary>
    /// Puts the chat on Kavanii's website through the website repository: the loader file, and (when a layout file is
    /// set) its script tag before &lt;/body&gt;: committed straight to the branch, or as one pull request. The website's own address is added to the
    /// allowed websites if it's missing.
    /// </summary>
    private static async Task<IResult> Publish(HttpContext http, IConfiguration config, BackOfficeDbContext db,
        WebsitePublisher publisher, StoredSettingsStore store, IDataProtectionProvider protection, IServiceProvider sp,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var website = WebsiteSettings.From(config);
        if (!website.Configured)
            return Results.Problem(statusCode: 409, title: "Connect the website first (Settings → Website and blog), or paste the code by hand.");
        var api = WebsiteChat.PublicUrl(config, http.Request);
        if (!api.StartsWith("https://", StringComparison.Ordinal) || api.Contains("localhost", StringComparison.OrdinalIgnoreCase))
            return Results.Problem(statusCode: 409, title: "Set the Back Office's public https address first, so the website can reach the chat.");

        var scriptPath = WebsiteChat.ScriptPath(config);
        var scriptUrl = WebsiteChat.ScriptUrl(scriptPath);
        var files = new List<(string Path, byte[] Data)> { (scriptPath, Encoding.UTF8.GetBytes(WebsiteChat.Loader(api))) };
        var layoutChanged = false;
        if (WebsiteChat.LayoutPath(config) is { } layoutPath)
        {
            string? layout;
            try { layout = await publisher.ReadFileAsync(website, layoutPath, ct); }
            catch (WebsitePublishException e) { return Results.Problem(statusCode: 502, title: e.Message); }
            if (layout is null)
                return Results.Problem(statusCode: 409, title: $"{layoutPath} isn't in {website.Repository}. Check the layout file.");
            var updated = WebsiteChat.AddToLayout(layout, scriptUrl);
            if (updated is null)
                return Results.Problem(statusCode: 409,
                    title: $"{layoutPath} has no </body>, so the chat can't be added to it. Choose the file that has the page's <body>, or add the code by hand.");
            if (updated != layout)
            {
                files.Add((layoutPath, Encoding.UTF8.GetBytes(updated)));
                layoutChanged = true;
            }
        }

        WebsitePublishResult result;
        try { result = await publisher.PublishFilesAsync(website, files, "Website chat (from Kavanii Back Office)", "website-chat", ct); }
        catch (WebsitePublishException e) { return Results.Problem(statusCode: 502, title: e.Message); }

        // The website has to be allowed to call the chat, or browsers block it.
        if (website.SiteUrl is { } site && Uri.TryCreate(site, UriKind.Absolute, out var su))
        {
            var origin = su.GetLeftPart(UriPartial.Authority);
            var origins = WebsiteChat.Origins(config).ToList();
            if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase))
            {
                origins.Add(origin);
                var protector = protection.CreateProtector(StoredSettingsStore.ProtectorPurpose);
                var row = await db.Set<StoredSetting>().FirstOrDefaultAsync(s => s.Key == WebsiteChat.OriginsKey, ct);
                if (row is null) db.Set<StoredSetting>().Add(row = new StoredSetting { Key = WebsiteChat.OriginsKey });
                row.Protected = protector.Protect(string.Join(",", origins));
                row.UpdatedBy = http.User.FindFirst(StaffClaims.Name)?.Value ?? "Staff";
                row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(ct);
                await store.LoadAsync(sp, ct);
            }
        }

        await audit.WriteStaffAsync(http.User, "support.website-chat.publish", website.Repository, AuditStatus.Success,
            $"{string.Join(", ", files.Select(f => f.Path))} {(result.PullRequest ? "pull request" : "commit")} {result.ChangeUrl}");
        var message = result.PullRequest
            ? "A pull request is open on the website. The chat goes live when it's merged and the site redeploys."
            : layoutChanged
                ? "Published. The chat appears on every page once the website redeploys."
                : WebsiteChat.LayoutPath(config) is null
                    ? $"The chat file is on the website. Add <script src=\"{scriptUrl}\" defer></script> to the site's layout (or set the layout file here) so it shows on every page."
                    : "Published. The layout already had the chat, so only the chat file was updated.";
        return Results.Ok(new WebsiteChatPublishDto(result.ChangeUrl, result.PullRequest, scriptUrl, layoutChanged, message));
    }
}
