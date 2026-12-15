using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Settings;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>One setting on the Settings screen.</summary>
/// <param name="Kind">text, secret, multiline-secret, url, email, number, bool or select.</param>
public sealed record GrowthSettingField(string Key, string Label, string Kind, string? Help = null,
    string? Placeholder = null, IReadOnlyList<string>? Options = null)
{
    public bool Secret => Kind is "secret" or "multiline-secret";
}

/// <summary>A group of settings for one service (OpenAI, Twilio, Google...).</summary>
public sealed record GrowthSettingGroup(string Id, string Title, string Purpose, IReadOnlyList<GrowthSettingField> Fields,
    bool Testable = false, string? Note = null);

/// <summary>
/// Everything Growth needs, in one place. Only these keys can be saved in the app; anything else stays in the server's
/// configuration. Values saved here are encrypted (Data Protection) and override the server's environment.
/// </summary>
public static class GrowthSettingsCatalog
{
    public static readonly IReadOnlyList<GrowthSettingGroup> Groups =
    [
        new("openai", "OpenAI", "Writes campaigns, copy, SEO and blog drafts, and makes campaign graphics.",
        [
            new("Ai:OpenAI:ApiKey", "API key", "secret", "From platform.openai.com, API keys. Starts sk-.", "sk-..."),
            new("Ai:OpenAI:Model", "Text model", "text", "Default gpt-5.", "gpt-5"),
            new("Ai:OpenAI:ImageModel", "Image model", "text", "Default gpt-image-1.", "gpt-image-1"),
            new("Ai:Growth:Provider", "Who powers Growth", "select", "OpenAI unless you choose otherwise.", null,
                [AiOptions.OpenAi, AiOptions.Anthropic, AiOptions.Bedrock]),
        ], Testable: true,
        Note: "OpenAI is hosted outside Australia, so it only gets Growth work (Kavanii's own product and campaign facts). " +
              "Customer-sensitive features never go to it."),

        new("website", "Website and blog (GitHub)",
            "Publishes approved blog posts and landing pages to the website's GitHub repository, which redeploys the site.",
        [
            new("Website:GitHub:Token", "GitHub token", "secret",
                "A fine-grained personal access token for the website repository only, with Contents and Pull requests: read and write.",
                "github_pat_..."),
            new("Website:GitHub:Repository", "Repository", "text", "owner/name", "kavanii/website"),
            new("Website:GitHub:Branch", "Branch", "text", "The branch the site deploys from. Default main.", "main"),
            new("Website:GitHub:Mode", "How changes go in", "select",
                "commit: straight to the branch (live on the next deploy). pull-request: someone merges it first.", null,
                [WebsiteModes.Commit, WebsiteModes.PullRequest]),
            new("Website:AutoPublish", "Publish automatically when approved", "bool",
                "Approved blog posts and landing pages go to the website without anyone pressing Publish (scheduled ones at their time)."),
            new("Website:SiteUrl", "Website address", "url", "For the live links, for example https://kavanii.com.au.", "https://kavanii.com.au"),
            new("Website:BlogPath", "Blog folder", "text", "Where posts go in the repository. Default content/blog.", "content/blog"),
            new("Website:BlogUrlPrefix", "Blog address prefix", "text", "Default /blog.", "/blog"),
            new("Website:PagesPath", "Pages folder", "text", "Where landing pages go. Default content/pages.", "content/pages"),
            new("Website:PagesUrlPrefix", "Pages address prefix", "text", "Default none (pages live at /<slug>).", ""),
            new("Website:ImagesPath", "Images folder", "text", "Where graphics go. Default public/images/marketing.", "public/images/marketing"),
            new("Website:ImagesUrl", "Images address", "text", "How the site serves that folder. Default /images/marketing.", "/images/marketing"),
            new("Website:Schema", "Add structured data to pages", "bool",
                "On unless set to false. Published articles and landing pages get JSON-LD (schema) in their front matter for the site to print in the page head."),
            new("Website:PriceAud", "Price for structured data (A$ a month)", "text",
                "Optional. Only set this if it's a real, published price. Leave it blank and no price goes in the landing page schema.", "0"),
            new("Website:LlmsTxtPath", "llms.txt file", "text", "Where the approved llms.txt goes in the repository. Default public/llms.txt.", "public/llms.txt"),
        ], Testable: true),

        new("twilio", "Twilio (SMS and calls)", "Sends marketing SMS and review requests, and runs the contact centre phones.",
        [
            new("Twilio:AccountSid", "Account SID", "text", "Starts AC.", "AC..."),
            new("Twilio:AuthToken", "Auth token", "secret", "Used to check Twilio's webhook signatures."),
            new("Twilio:ApiKeySid", "API key SID", "text", "Starts SK.", "SK..."),
            new("Twilio:ApiKeySecret", "API key secret", "secret"),
            new("Twilio:TwimlAppSid", "TwiML App SID", "text", "Starts AP. For the browser softphones.", "AP..."),
            new("Twilio:SupportNumber", "Support number", "text", "E.164, for example +61290000000.", "+61..."),
            new("Twilio:SalesNumber", "Sales and marketing number", "text", "E.164. Falls back to the support number.", "+61..."),
            new("Twilio:PublicBaseUrl", "Back Office public address", "url", "The https address Twilio calls back.", "https://..."),
        ], Testable: true, Note: "These are shared with the contact centre."),

        new("email", "Email (SMTP)", "Sends marketing email and support replies.",
        [
            new("Email:Smtp:Host", "SMTP server", "text", null, "smtp.example.com"),
            new("Email:Smtp:Port", "Port", "number", "Default 587.", "587"),
            new("Email:Smtp:Username", "Username", "text"),
            new("Email:Smtp:Password", "Password", "secret"),
            new("Email:From", "Support from address", "email", null, "support@kavanii.com.au"),
            new("Marketing:FromAddress", "Marketing from address", "email", "Falls back to the support address.", "hello@kavanii.com.au"),
        ], Note: "Turning real email on or off (adding or removing the SMTP server) takes effect after the next restart or deploy."),

        new("support-mailbox", "Support mailbox (Microsoft 365)",
            "Email to the support address becomes a ticket, and customers' replies are added to their ticket.",
        [
            new(MailboxSettings.AddressKey, "Mailbox address", "email",
                "The Microsoft 365 mailbox customers write to. Support replies ask customers to reply here.",
                "contactsupport@kavanii.com.au"),
            new(MailboxSettings.TenantKey, "Directory (tenant) ID", "text", "From the app registration's Overview in Microsoft Entra.",
                "00000000-0000-0000-0000-000000000000"),
            new(MailboxSettings.ClientIdKey, "Application (client) ID", "text", "From the same Overview page.",
                "00000000-0000-0000-0000-000000000000"),
            new(MailboxSettings.SecretKey, "Client secret", "secret",
                "Certificates & secrets, New client secret: paste the Value (not the Secret ID). Note when it expires."),
            new(MailboxSettings.PollKey, "Check every (seconds)", "number", "Default 60, at least 30.", "60"),
            new(MailboxSettings.SendMailKey, "Send replies through this mailbox", "bool",
                "Support replies and other customer emails go from this mailbox through Microsoft Graph instead of SMTP. " +
                "Needs Mail.Send. Test connection then sends a test email to the mailbox itself."),
        ], Testable: true,
        Note: "In Microsoft Entra: register an app, add the Microsoft Graph application permissions Mail.Read (and Mail.Send " +
              "to send replies) and grant admin consent, then limit the app to this one mailbox (Exchange application access " +
              "policy or RBAC for Applications). Only mail that arrives after it's connected becomes tickets; auto-replies, " +
              "bounces and bulk mail are ignored."),

        new("google", "Google (Places, Search Console, Analytics)", "Market research, search performance and website analytics.",
        [
            new("Google:PlacesApiKey", "Places API key", "secret"),
            new("Google:ServiceAccountJson", "Service account key (JSON)", "multiline-secret",
                "The whole key file. Add the service account to Search Console and GA4."),
            new("Google:OAuthClientId", "OAuth client ID", "text", "Instead of a service account."),
            new("Google:OAuthClientSecret", "OAuth client secret", "secret"),
            new("Google:OAuthRefreshToken", "OAuth refresh token", "secret"),
            new("Google:SearchConsoleSite", "Search Console site", "text", "Default sc-domain:kavanii.com.au.", "sc-domain:kavanii.com.au"),
            new("Google:Ga4PropertyId", "GA4 property ID", "text", "Numbers only.", "123456789"),
            new("Google:Ga4TrialEvent", "GA4 trial sign-up event", "text", "Default trial_signup.", "trial_signup"),
        ], Testable: true),

        new("google-ads", "Google Ads", "Ad spend and results (read only).",
        [
            new("GoogleAds:DeveloperToken", "Developer token", "secret"),
            new("GoogleAds:CustomerId", "Customer ID", "text", null, "123-456-7890"),
            new("GoogleAds:LoginCustomerId", "Manager (login) customer ID", "text", "Only when using a manager account."),
            new("GoogleAds:ClientId", "OAuth client ID", "text", "Falls back to the Google OAuth client."),
            new("GoogleAds:ClientSecret", "OAuth client secret", "secret"),
            new("GoogleAds:RefreshToken", "Refresh token", "secret"),
        ], Testable: true),

        new("dataforseo", "DataForSEO", "Keyword volume, difficulty and intent, true Google ranks in Australia, competitor keywords and the backlink gap (pay as you go).",
        [
            new("DataForSeo:Login", "API login", "text", "From DataForSEO → API access.", "you@example.com"),
            new("DataForSeo:Password", "API password", "secret"),
            new("DataForSeo:MonthlyBudgetUsd", "Monthly budget (US$)", "text", "Calls stop once this month's DataForSEO charges reach it. Default 60.", "60"),
            new("DataForSeo:MaxRankChecksPerMonth", "Rank checks a month", "text", "Each keyword on each device is one check a day. Default 1500.", "1500"),
            new("DataForSeo:Limit:rank-tracking", "Rank tracking limit (US$)", "text", "Most this feature may spend in a month. Default 25.", "25"),
            new("DataForSeo:Limit:keyword-data", "Keyword data limit (US$)", "text", "Volume, difficulty, intent and competitor keywords. Default 10.", "10"),
            new("DataForSeo:Limit:serp-analysis", "SERP analysis for drafts limit (US$)", "text", "Checking blog drafts against Google's top results. Default 10.", "10"),
            new("DataForSeo:Limit:ai-overview", "AI Overview tracking limit (US$)", "text", "Weekly Google AI Overview and AI Mode checks. Default 10.", "10"),
            new("DataForSeo:Limit:backlinks", "Backlinks limit (US$)", "text", "Backlink gap and the monthly backlink snapshot. Default 5.", "5"),
            new("DataForSeo:AudPerUsd", "A$ per US$", "text", "Optional. Shows DataForSEO's charges in Usage and cost in A$.", "1.55"),
        ], Testable: true),
        new("dncr", "Do Not Call Register", "Washes AI sales call numbers against ACMA's Do Not Call Register before they're dialled.",
        [
            new(DncrSettings.ApiUrlKey, "Wash service address", "url", "The wash API address from your DNCR account.", "https://..."),
            new(DncrSettings.AccountIdKey, "Account ID", "text", "Your telemarketer account ID on the Register."),
            new(DncrSettings.ApiKeyKey, "API key", "secret"),
        ], Testable: true,
        Note: "Results are kept for 30 days, then numbers are washed again. Numbers on the Register are never called. Without " +
              "this service, only leads with recorded express consent to be called can be dialled."),
        new("mailchimp", "Mailchimp", "Bulk email: audience sync of consented subscribers, broadcasts and their reports.",
        [
            new(MailchimpSettings.ApiKeyKey, "API key", "secret",
                "Mailchimp → Profile → Extras → API keys. The part after the dash (for example us21) is the datacenter.",
                "0123456789abcdef-us21"),
            new(MailchimpSettings.AudienceKey, "Audience ID", "text", "Audience → Settings → Audience name and defaults.", "a1b2c3d4e5"),
            new(MailchimpSettings.WebhookSecretKey, "Webhook secret", "secret",
                "Any long random text. The webhook address is the Back Office public address + /webhooks/marketing/mailchimp/<this secret>."),
            new(MailchimpSettings.ReplyToKey, "Reply-to address", "email", "Where replies to broadcasts go. Defaults to the support From address."),
            new(MailchimpSettings.SendBroadcastsKey, "Send broadcasts through Mailchimp", "bool",
                "Tag broadcasts go out as Mailchimp campaigns instead of from the Back Office. One-to-one email and sequences stay as they are."),
        ], Testable: true,
        Note: "Only subscribers with recorded email consent are added, and nobody Mailchimp has as unsubscribed or bounced is ever " +
              "resubscribed. In Mailchimp add a webhook (Audience → Settings → Webhooks) for unsubscribes, cleaned addresses, " +
              "profile and email changes, sent by the account and by subscribers."),
        new("microsoft-ads", "Microsoft Advertising", "Daily ad spend by campaign (read only), into Results.",
        [
            new("MicrosoftAds:DeveloperToken", "Developer token", "secret", "Microsoft Advertising, Tools, Developer portal."),
            new("MicrosoftAds:ClientId", "Application (client) ID", "text", "The Entra app registered for the Advertising API."),
            new("MicrosoftAds:ClientSecret", "Client secret", "secret", "Only for a web app registration."),
            new("MicrosoftAds:RefreshToken", "Refresh token", "secret", "From signing in once with the msads.manage scope."),
            new("MicrosoftAds:CustomerId", "Customer ID", "text", null, "123456789"),
            new("MicrosoftAds:AccountId", "Account ID", "text", "The account (not the account number).", "123456789"),
        ], Testable: true, Note: "Spend must be in A$; an account billed in another currency is refused. The CSV import still works."),

        new("meta-ads", "Meta Ads", "Daily ad spend by campaign from Facebook and Instagram ads (read only), into Results.",
        [
            new("MetaAds:AccessToken", "Access token", "secret", "A system user token with ads_read for the ad account."),
            new("MetaAds:AdAccountId", "Ad account ID", "text", "Numbers only (without act_).", "1234567890"),
            new("MetaAds:ApiVersion", "Graph API version", "text", "Default v23.0. Keep this current.", "v23.0"),
        ], Testable: true, Note: "Spend must be in A$; an account billed in another currency is refused. The CSV import still works."),

        new("linkedin-ads", "LinkedIn Ads", "Daily ad spend by campaign from Campaign Manager (read only), into Results.",
        [
            new("LinkedInAds:AccessToken", "Access token", "secret", "With the r_ads_reporting and r_ads scopes."),
            new("LinkedInAds:AccountId", "Ad account ID", "text", "Numbers only.", "512345678"),
            new("LinkedInAds:ApiVersion", "API version", "text", "YYYYMM. Default 202510. LinkedIn retires versions after a year.", "202510"),
        ], Testable: true, Note: "Spend must be in A$; an account billed in another currency is refused. The CSV import still works."),

        new("conversions", "Conversion feedback",
            "Tells GA4, Google Ads and Meta which visits became trials and paying practices, so ads optimise for customers.",
        [
            new(ConversionSettings.Ga4MeasurementIdKey, "GA4 measurement ID", "text", "GA4 → Admin → Data streams → the web stream.", "G-XXXXXXX"),
            new(ConversionSettings.Ga4ApiSecretKey, "GA4 Measurement Protocol API secret", "secret",
                "GA4 → Admin → Data streams → Measurement Protocol API secrets."),
            new(ConversionSettings.GoogleAdsTrialActionKey, "Google Ads trial conversion action ID", "text",
                "Google Ads → Goals → Conversions: an \"Import, other data sources (clicks)\" action. Numbers only.", "123456789"),
            new(ConversionSettings.GoogleAdsPaidActionKey, "Google Ads paying-practice conversion action ID", "text", null, "123456789"),
            new(ConversionSettings.MetaPixelIdKey, "Meta pixel (dataset) ID", "text", "Events Manager → Data sources.", "1234567890"),
            new(ConversionSettings.MetaAccessTokenKey, "Meta Conversions API token", "secret", "Falls back to the Meta Ads access token."),
            new(ConversionSettings.MetaHashedEmailKey, "Send the owner's hashed email to Meta", "bool",
                "Off by default. Only turn on if the privacy policy says practice contact details are shared, hashed, with ad platforms."),
        ], Note: "Google Ads uses the Google Ads connection above. Platforms not set up record events as simulated; nothing is sent."),

        new("identity", "Sender details and reviews", "Who marketing messages come from (Spam Act) and where review requests point.",
        [
            new("Marketing:SenderName", "Sender name", "text", null, "Kavanii Pty Ltd"),
            new("Marketing:SenderContact", "Sender contact", "text", "Address, ABN, phone or email.", "ABN ..., hello@kavanii.com.au"),
            new("Marketing:PostalAddress", "Postal address", "text", "Shown in marketing email footers."),
            new("Marketing:PublicBaseUrl", "Back Office public address", "url", "For working unsubscribe links.", "https://..."),
            new("Marketing:GooglePlaceId", "Google Place ID", "text", "For the review link."),
            new("Marketing:ReviewLink", "Review link", "url", "Overrides the Google review link."),
        ]),

        new("captcha", "Captcha (Cloudflare Turnstile)", "Lets website forms ask people to prove they're not a robot.",
        [
            new(CaptchaSettings.SiteKeyKey, "Site key", "text", "Cloudflare → Turnstile → your widget. It goes into the page.", "0x4AAAAAAA..."),
            new(CaptchaSettings.SecretKeyKey, "Secret key", "secret", "From the same widget. It never leaves the server."),
        ], Note: "Add the website's domains (and the Back Office's, for hosted form pages) to the widget in Cloudflare. " +
                 "Then turn on Require a captcha on each form that needs it."),

        new("linkedin", "LinkedIn page", "Posts approved studio content to the Kavanii LinkedIn page and reads comments on it.",
        [
            new("LinkedIn:AccessToken", "Access token", "secret",
                "A page admin's token from a LinkedIn app with Community Management access (w_organization_social, r_organization_social). Tokens expire; update it here."),
            new("LinkedIn:OrganizationId", "Organization ID", "text", "The number in the page's admin address.", "12345678"),
            new("LinkedIn:ApiVersion", "API version", "text", $"yyyyMM. Default {SocialSettings.DefaultLinkedInVersion}.", SocialSettings.DefaultLinkedInVersion),
        ], Testable: true, Note: "Without these, LinkedIn posting in the studio is simulated: it's recorded, not posted."),

        new("meta", "Facebook and Instagram", "Posts approved studio content to the Kavanii Facebook Page and Instagram Business account, and reads comments.",
        [
            new("Meta:PageAccessToken", "Page access token", "secret",
                "A long-lived Page token with pages_manage_posts, pages_read_engagement, instagram_basic, instagram_content_publish and instagram_manage_comments."),
            new("Meta:PageId", "Facebook Page ID", "text", null, "1234567890"),
            new("Meta:InstagramAccountId", "Instagram Business account ID", "text", "The Instagram account linked to the Page.", "17841400000000000"),
            new("Meta:GraphVersion", "Graph API version", "text", $"Default {SocialSettings.DefaultGraphVersion}.", SocialSettings.DefaultGraphVersion),
        ], Testable: true, Note: "Instagram fetches post images from the Back Office, so it also needs the Back Office public address (Sender details). Without these settings, posting is simulated."),

        new("google-business", "Google Business Profile", "Local updates, review replies and profile performance on Google Search and Maps.",
        [
            new("GoogleBusiness:Eligible", "Kavanii has a real address or service area", "bool", BusinessProfileSettings.EligibilityNote),
            new("GoogleBusiness:AccountId", "Account ID", "text", "accounts/… or just the number. Test the connection to list them.", "accounts/123456789"),
            new("GoogleBusiness:LocationId", "Location ID", "text", "locations/… Empty: the account's first location.", "locations/123456789"),
            new("GoogleBusiness:ClientId", "OAuth client ID", "text", "Falls back to the Google OAuth client."),
            new("GoogleBusiness:ClientSecret", "OAuth client secret", "secret", "Falls back to the Google OAuth client secret."),
            new("GoogleBusiness:RefreshToken", "Refresh token", "secret", "From a profile manager who granted the business.manage scope."),
        ], Testable: true, Note: "Off by default. Nothing is read from or sent to Google Business Profile until the first setting is on."),
    ];

    public static readonly IReadOnlyDictionary<string, GrowthSettingField> Fields =
        Groups.SelectMany(g => g.Fields).ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
}

public sealed record GrowthSettingsSaveRequest(Dictionary<string, string?>? Values);

public static partial class MarketingEndpoints
{
    private static void MapGrowthSettingsEndpoints(RouteGroupBuilder view)
    {
        view.MapGet("/settings", GrowthSettingsView);
        var admin = view.MapGroup("/settings").AddEndpointFilter(RoleFilter(AdminRoles));
        admin.MapPut("", SaveGrowthSettings);
        admin.MapPost("/test/{group}", TestGrowthSettings);
    }

    /// <summary>Where a value comes from: saved in the app, the server's configuration, or nowhere.</summary>
    private static string Source(string key, StoredSettingsStore store, IConfiguration config) =>
        store.Keys.Contains(key, StringComparer.OrdinalIgnoreCase) ? "app"
        : !string.IsNullOrWhiteSpace(config[key]) ? "server"
        : "none";

    private static (bool Connected, string Message) GroupStatus(string id, IServiceProvider sp)
    {
        var config = sp.GetRequiredService<IConfiguration>();
        switch (id)
        {
            case "openai":
                var options = sp.GetRequiredService<AiOptions>();
                return options.OpenAiApiKey is null
                    ? (false, "Not connected. Growth AI uses the other AI settings until an API key is added.")
                    : (true, $"Connected. Text {options.OpenAiModel}, images {options.OpenAiImageModel}.");
            case "website":
                var w = WebsiteSettings.From(config);
                return w.Configured
                    ? (true, $"{w.Repository} ({w.Branch}), {(w.Mode == WebsiteModes.PullRequest ? "pull requests" : "direct commits")}, " +
                             $"{(w.AutoPublish ? "publishes automatically" : "publish by hand")}.")
                    : (false, "Not connected. Add " + string.Join(" and ", w.Missing()) + ".");
            case "twilio":
                var t = sp.GetRequiredService<IOptionsMonitor<TwilioOptions>>().CurrentValue;
                var missing = t.Missing();
                return missing.Count == 0 ? (true, "Connected.") : (false, "Not connected. Missing: " + string.Join(", ", missing) + ".");
            case "email":
                if (MailboxSettings.From(config).SendsMail)
                    return (true, $"Support email goes through Microsoft 365 ({MailboxSettings.From(config).Address}); " +
                                  (string.IsNullOrWhiteSpace(config["Email:Smtp:Host"]) ? "no SMTP server." : "SMTP is kept for marketing email."));
                return string.IsNullOrWhiteSpace(config["Email:Smtp:Host"])
                    ? (false, "No SMTP server: email is recorded, not sent.")
                    : (true, $"SMTP server {config["Email:Smtp:Host"]}.");
            case "support-mailbox":
                var mb = MailboxSettings.From(config);
                if (!mb.Configured) return (false, "Not connected. Add " + string.Join(", ", mb.Missing()) + ".");
                var cursor = sp.GetRequiredService<BackOfficeDbContext>().Set<MailboxCursor>().AsNoTracking()
                    .FirstOrDefault(c => c.Mailbox == mb.Address);
                if (cursor?.LastError is { } failing) return (false, $"Not reading {mb.Address}: {failing}");
                var sending = mb.SendMail ? " Replies are sent from it through Microsoft Graph." : "";
                return (true, (cursor?.LastSuccessUtc is { } at
                    ? $"Reading {mb.Address}. Last checked {at:d MMM HH:mm} UTC: {cursor.TicketsCreated} tickets made and {cursor.RepliesAdded} replies added so far."
                    : $"Set up for {mb.Address}. The first check runs within a minute.") + sending);
            case "google":
                var m = MarketingSettings.From(config);
                var parts = new[] { m.Places, m.SearchConsole, m.Analytics };
                return parts.All(p => p.Connected)
                    ? (true, "Places, Search Console and Analytics connected.")
                    : (parts.Any(p => p.Connected), string.Join(" ", parts.Select(p => $"{p.Name}: {(p.Connected ? "connected" : "not connected")}.")));
            case "google-ads":
                var ads = MarketingSettings.From(config).Ads;
                return (ads.Connected, ads.Message);
            case "dataforseo":
                var dfs = DataForSeoSettings.From(config);
                return (dfs.Connected, dfs.Status.Message);
            case "dncr":
                var dncr = DncrSettings.From(config);
                return dncr.Configured ? (true, "Set up. Numbers are washed before AI sales calls.")
                    : (false, "Not set up. Missing: " + string.Join(", ", dncr.Missing()) + ". Only leads with recorded consent can be called.");
            case "mailchimp":
                var mc = MailchimpSettings.From(config);
                return mc.Configured
                    ? (true, $"Audience {mc.AudienceId} on {mc.Datacenter}. " +
                             (mc.SendBroadcasts ? "Broadcasts go through Mailchimp." : "Broadcasts still go from the Back Office.") +
                             (mc.WebhookSecret is null ? " No webhook secret yet: Mailchimp unsubscribes won't reach the Back Office." : ""))
                    : (false, "Not connected. Add " + string.Join(", ", mc.Missing()) + ".");
            case "linkedin" or "meta":
                var social = SocialSettings.From(config);
                var channels = id == "linkedin" ? new[] { StudioChannels.LinkedIn } : [StudioChannels.Facebook, StudioChannels.Instagram];
                var on = channels.Where(social.Configured).Select(StudioChannels.Label).ToList();
                return on.Count > 0
                    ? (true, string.Join(" and ", on) + " connected. Approved, queued posts go out for real.")
                    : (false, "Not connected: posting is simulated. Add " + string.Join(", ", channels.SelectMany(social.Missing).Distinct()) + ".");
            case "google-business":
                var gbp = BusinessProfileSettings.From(config).Status();
                return (gbp.Connected, gbp.Message);
            case "microsoft-ads":
                return AdSpendApis.Status(AdPlatforms.Microsoft, config);
            case "meta-ads":
                return AdSpendApis.Status(AdPlatforms.Meta, config);
            case "linkedin-ads":
                return AdSpendApis.Status(AdPlatforms.LinkedIn, config);
            case "captcha":
                var captcha = CaptchaSettings.From(config);
                return captcha.Configured
                    ? (true, "Set up. Forms with Require a captcha show the Turnstile check.")
                    : (false, "Not set up. Add " + string.Join(" and ", captcha.Missing()) + ".");
            case "identity":
                var sender = MarketingSettings.From(config).Sender;
                return (sender.Connected, sender.Connected ? "Sender details set." : sender.Message);
            default:
                return (false, "");
        }
    }

    private static IResult GrowthSettingsView(ClaimsPrincipal user, StoredSettingsStore store, IConfiguration config,
        IServiceProvider sp)
    {
        var groups = GrowthSettingsCatalog.Groups.Select(g =>
        {
            var (connected, message) = GroupStatus(g.Id, sp);
            return new
            {
                g.Id, g.Title, g.Purpose, g.Note, g.Testable, Connected = connected, Status = message,
                Fields = g.Fields.Select(f =>
                {
                    var source = Source(f.Key, store, config);
                    return new
                    {
                        f.Key, f.Label, f.Kind, f.Help, f.Placeholder, f.Options, f.Secret, Source = source,
                        // Secrets never leave the server: only whether they're set.
                        Value = f.Secret || source == "none" ? null : config[f.Key],
                    };
                }),
            };
        });
        return Results.Ok(new { groups, canEdit = Perms.Can(user, AdminRoles) });
    }

    /// <summary>
    /// Saves settings (Admins and Platform Owners). A value replaces what's saved in the app; an empty value removes it
    /// (the server's own setting, if any, applies again); a key left out is unchanged. Only setting names are audited.
    /// </summary>
    private static async Task<IResult> SaveGrowthSettings(GrowthSettingsSaveRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, StoredSettingsStore store, IDataProtectionProvider protection, IServiceProvider sp,
        AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (request?.Values is not { Count: > 0 } values) return Bad("There's nothing to save.");
        var errors = new Dictionary<string, string[]>();
        var clean = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, raw) in values)
        {
            if (!GrowthSettingsCatalog.Fields.TryGetValue(rawKey, out var field))
            {
                errors[rawKey] = ["This setting can't be changed here."];
                continue;
            }
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                clean[field.Key] = null;
                continue;
            }
            if (ValidateSetting(field, value) is { } problem) errors[field.Key] = [problem];
            else clean[field.Key] = value;
        }
        if (errors.Count > 0) return Results.ValidationProblem(errors, title: "Some settings need fixing.");

        var protector = protection.CreateProtector(StoredSettingsStore.ProtectorPurpose);
        var now = Now(clock);
        var me = StaffName(user);
        var keys = clean.Keys.ToList();
        var existing = await db.Set<StoredSetting>().Where(s => keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, StringComparer.OrdinalIgnoreCase, ct);
        var saved = new List<string>();
        var removed = new List<string>();
        foreach (var (key, value) in clean)
        {
            existing.TryGetValue(key, out var row);
            if (value is null)
            {
                if (row is null) continue;
                db.Set<StoredSetting>().Remove(row);
                removed.Add(key);
                continue;
            }
            if (row is null) db.Set<StoredSetting>().Add(row = new StoredSetting { Key = key });
            row.Protected = protector.Protect(value);
            row.UpdatedBy = me;
            row.UpdatedUtc = now;
            saved.Add(key);
        }
        await db.SaveChangesAsync(ct);
        await store.LoadAsync(sp, ct);
        await audit.WriteStaffAsync(user, "marketing.settings", "growth settings", AuditStatus.Success,
            $"saved [{string.Join(", ", saved)}] removed [{string.Join(", ", removed)}]");
        return GrowthSettingsView(user, store, sp.GetRequiredService<IConfiguration>(), sp);
    }

    internal static string? ValidateSetting(GrowthSettingField field, string value)
    {
        if (value.Length > 20000) return "That's too long.";
        if (field.Kind != "multiline-secret" && value.Contains('\n')) return "Use a single line.";
        switch (field.Kind)
        {
            case "url":
                return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
                    ? null : "Enter a full web address starting with https://.";
            case "email":
                return System.Net.Mail.MailAddress.TryCreate(value, out _) ? null : "Enter an email address.";
            case "number":
                return int.TryParse(value, out var n) && n is > 0 and < 65536 ? null : "Enter a number.";
            case "bool":
                return value is "true" or "false" ? null : "Choose on or off.";
            case "select":
                return field.Options!.Contains(value) ? null : "Choose one of: " + string.Join(", ", field.Options!) + ".";
        }
        return field.Key switch
        {
            "Website:GitHub:Repository" when !System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") =>
                "Enter the repository as owner/name.",
            "Website:BlogPath" or "Website:PagesPath" or "Website:ImagesPath" when WebsiteSettings.Folder(value) is null =>
                "Enter a folder in the repository, for example content/blog.",
            "Google:ServiceAccountJson" when !IsJsonObject(value) => "Paste the whole key file (it's JSON).",
            "Ai:OpenAI:ApiKey" when !value.StartsWith("sk-", StringComparison.Ordinal) => "OpenAI keys start with sk-.",
            _ => null,
        };
    }

    private static bool IsJsonObject(string value)
    {
        try
        {
            using var doc = JsonDocument.Parse(value);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Tries the connection with the current settings and says what happened. Sends nothing to customers.</summary>
    private static async Task<IResult> TestGrowthSettings(string group, IConfiguration config, OpenAiProvider openAi,
        WebsitePublisher website, IOptionsMonitor<TwilioOptions> twilio, IHttpClientFactory httpFactory, MicrosoftMailbox mailbox,
        PlacesClient places, GoogleReportsClient reports, TimeProvider clock, ClaimsPrincipal user,
        AuditLog audit, DataForSeoClient dataForSeo, IDncrWashClient dncrClient, MailchimpClient mailchimp, CancellationToken ct)
    {
        string message;
        var ok = true;
        switch (group)
        {
            case "openai":
                (ok, message) = await openAi.TestAsync(ct);
                break;
            case "website":
                try { message = await website.TestAsync(WebsiteSettings.From(config), ct); }
                catch (WebsitePublishException ex) { (ok, message) = (false, ex.Message); }
                break;
            case "twilio":
                (ok, message) = await TestTwilioAsync(twilio.CurrentValue, httpFactory, ct);
                break;
            case "support-mailbox":
                (ok, message) = await mailbox.TestAsync(MailboxSettings.From(config), ct, config["Email:FromName"]);
                break;
            case "google":
                (ok, message) = await GoogleConnectionTest.GoogleAsync(MarketingSettings.From(config), places, reports,
                    clock.GetUtcNow().UtcDateTime, ct);
                break;
            case "google-ads":
                (ok, message) = await GoogleConnectionTest.AdsAsync(MarketingSettings.From(config), reports,
                    clock.GetUtcNow().UtcDateTime, ct);
                break;
            case "dataforseo":
                (ok, message) = await DataForSeoTest.RunAsync(dataForSeo, ct);
                break;
            case "dncr":
                (ok, message) = await dncrClient.TestAsync(ct);
                break;
            case "mailchimp":
                (ok, message) = await mailchimp.TestAsync(MailchimpSettings.From(config), ct);
                break;
            case "linkedin" or "meta":
                (ok, message) = await SocialConnectionTest.RunAsync(group, config, httpFactory, ct);
                break;
            case "google-business":
                (ok, message) = await BusinessProfileConnectionTest.RunAsync(BusinessProfileSettings.From(config), httpFactory, clock, ct);
                break;
            case "microsoft-ads" or "meta-ads" or "linkedin-ads":
                (ok, message) = await new AdSpendApis(httpFactory).TestAsync(
                    AdSpendApis.Platforms.First(p => AdSpendApis.Group(p) == group), config, ct);
                break;
            default:
                return NotFound("settings group");
        }
        await audit.WriteStaffAsync(user, "marketing.settings", $"test {group}", ok ? AuditStatus.Success : AuditStatus.Failure, null);
        return Results.Ok(new { ok, message });
    }

    private static async Task<(bool, string)> TestTwilioAsync(TwilioOptions o, IHttpClientFactory httpFactory, CancellationToken ct)
    {
        if (o.AccountSid is null || o.ApiKeySid is null || o.ApiKeySecret is null)
            return (false, "Add the Account SID, API key SID and API key secret first.");
        using var http = httpFactory.CreateClient(MarketingSetup.GoogleHttpClient);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.twilio.com/2010-04-01/Accounts/{Uri.EscapeDataString(o.AccountSid)}.json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.ASCII.GetBytes($"{o.ApiKeySid}:{o.ApiKeySecret}")));
        try
        {
            using var response = await http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return (true, "Twilio accepted the account and API key.");
            return (false, (int)response.StatusCode is 401 or 403
                ? "Twilio refused the account SID or API key."
                : $"Twilio answered {(int)response.StatusCode}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, "Couldn't reach Twilio.");
        }
    }
}
