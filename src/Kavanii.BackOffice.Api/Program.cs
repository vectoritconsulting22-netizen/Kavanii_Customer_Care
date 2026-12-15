using Kavanii.BackOffice.Api.Visitors;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Analytics;
using Kavanii.BackOffice.Api.Retention;
using Kavanii.BackOffice.Api.ContactCentre;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Insights;
using Kavanii.BackOffice.Api.Help;
using Kavanii.BackOffice.Api.Technical;
using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.PracticeAccess;
using Kavanii.BackOffice.Api.Pricing;
using Kavanii.BackOffice.Api.Dashboard;
using Kavanii.BackOffice.Api.Trials;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Auth;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Cli;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.ServiceApi;
using Kavanii.BackOffice.Api.Staff;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;

var isCli = args.Length > 0 && args[0] == CreateStaffCommand.Name;

// The command's own arguments aren't configuration, so the builder doesn't see them.
var builder = WebApplication.CreateBuilder(isCli ? [] : args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IdlePacer>(); // background loops slow down when nobody is using the Back Office
builder.Services.AddHttpContextAccessor();
builder.Services.AddProblemDetails();
builder.Services.AddBackOfficeDatabase();
builder.Services.AddBackOfficeAuth();
builder.Services.AddBackOfficeRateLimits();

// Data Protection keys (MFA tokens and stored MFA secrets) live in a folder from config, or in the database when
// DataProtection:Store is "Database" (hosts whose disk doesn't last, such as Vercel). They're encrypted at rest with a
// certificate when DataProtection:CertificatePath or DataProtection:CertificateBase64 is set.
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("Kavanii.BackOffice");
if (DataProtectionCertificate.Load(builder.Configuration, builder.Environment) is { } keyCertificate)
    dataProtection.ProtectKeysWithCertificate(keyCertificate);
if (DataProtectionStore.UsesDatabase(builder.Configuration))
    dataProtection.PersistKeysToDbContext<BackOfficeDbContext>();
else builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConfiguration, IWebHostEnvironment, ILoggerFactory>((o, cfg, env, logs) =>
    {
        var path = cfg[ConfigKeys.DataProtectionKeysPath];
        if (string.IsNullOrWhiteSpace(path)) path = Path.Combine(env.ContentRootPath, "App_Data", "keys");
        else if (!Path.IsPathRooted(path)) path = Path.Combine(env.ContentRootPath, path);
        o.XmlRepository = new FileSystemXmlRepository(Directory.CreateDirectory(path), logs);
    });

builder.Services.AddSingleton<IPasswordHasher<StaffUser>, PasswordHasher<StaffUser>>();
builder.Services.AddSingleton<MfaTokenService>();
builder.Services.AddSingleton<MfaSecretProtector>();
builder.Services.AddSingleton<TokenFactory>();
builder.Services.AddSingleton<ServiceClientStore>();
builder.Services.AddScoped<AuditLog>();

builder.Services.AddOptions<KavaniiOptions>().BindConfiguration(KavaniiOptions.Section);
builder.Services.AddSingleton<KavaniiTokenCache>();
builder.Services.AddHttpClient<KavaniiServiceClient>(http => http.Timeout = TimeSpan.FromSeconds(10));

// Billing on Stripe. Every Stripe call goes through IStripeGateway (tests swap in a fake).
builder.Services.AddOptions<StripeOptions>().BindConfiguration(StripeOptions.Section);
builder.Services.AddOptions<TaxInvoiceOptions>().BindConfiguration(TaxInvoiceOptions.Section);
builder.Services.AddSingleton<IStripeGateway, StripeGateway>();
builder.Services.AddScoped<BillingService>();
builder.Services.AddScoped<PlanSyncService>();
builder.Services.AddScoped<KavaniiPracticeSync>();
builder.Services.AddScoped<ZohoMove>();
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Trials.TrialActivitySync>();
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Trials.WebsiteSignupSender>();
builder.Services.AddScoped<KavaniiOutboxSender>();
builder.Services.AddScoped<SubscriptionLifecycleJob>();
builder.Services.AddScoped<StripeReconciliation>();
builder.Services.AddScoped<SubscriptionPolicyService>();
builder.Services.AddScoped<TrialCreditService>();
builder.Services.AddScoped<MoneyMirror>();
builder.Services.AddScoped<MoneyOperations>();
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Referrals.ReferralService>();
builder.Services.AddScoped<BillingReminderService>();
builder.Services.AddScoped<PriceMoveJob>();
// Billing notices (Phase 4): rules, templates, the engine and the one sender.
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Notices.NoticeService>();
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Notices.NoticeEngine>();
builder.Services.AddScoped<global::Kavanii.BackOffice.Api.Audit.AuditChain>();
builder.Services.AddScoped<UsagePullService>();
builder.Services.AddScoped<CreditNoticeJob>();
if (!isCli) builder.Services.AddHostedService<BillingBackgroundService>();

// Support desk and live chat (contract 6). Emails go through IEmailSender: Microsoft Graph or SMTP, else logged only.
builder.Services.AddSignalR();
builder.Services.AddSupportEmail(builder.Configuration, builder.Environment);
builder.Services.AddScoped<SupportLive>(); // records ticket events with the request's database context
builder.Services.AddSingleton<SupportOutboxSignal>();
// The AI triage (when the AI module registers one) replaces the keyword triage.
builder.Services.AddScoped<SupportDesk>(sp =>
{
    var desk = ActivatorUtilities.CreateInstance<SupportDesk>(sp);
    if (sp.GetService<ITicketTriage>() is { } triage) desk.Triage = triage;
    return desk;
});
builder.Services.AddScoped<SupportOutboxSender>();
builder.Services.AddSingleton<IKnowledgeDrafter, TemplateKnowledgeDrafter>();
// Settings saved in the app (Admin → Settings, encrypted) go last, so they win over the environment. Loaded after the
// database is ready (below) and refreshed when another server changes them.
var storedSettings = new Kavanii.BackOffice.Api.Settings.StoredSettingsStore();
((IConfigurationBuilder)builder.Configuration).Add(storedSettings);
builder.Services.AddSingleton(storedSettings);
if (!builder.Environment.IsEnvironment("Testing"))
    builder.Services.AddHostedService<Kavanii.BackOffice.Api.Settings.StoredSettingsRefresher>();
builder.Services.AddBackOfficeAi(builder.Configuration);
builder.Services.AddContactCentre(builder.Configuration);
builder.Services.AddMarketing(builder.Configuration);
builder.Services.AddInsights(builder.Configuration);
builder.Services.AddBackOfficeHelp();
builder.Services.AddAnalyticsAndRetention();
builder.Services.AddWebsiteIntelligence(background: !isCli);
if (!isCli) builder.Services.AddHostedService<SupportBackgroundService>();
if (!isCli) builder.Services.AddHostedService<SupportMailboxService>();
if (!isCli) builder.Services.AddHostedService<NightlyJobsService>();

// Only proxies in ForwardedHeaders:KnownNetworks / KnownProxies (plus loopback) may set the caller's IP.
builder.Services.AddOptions<ForwardedHeadersOptions>()
    .Configure<IConfiguration>((o, cfg) => ForwardedHeadersSetup.Configure(o, cfg));

if (builder.Environment.IsDevelopment())
{
    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen();
    builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
        .WithOrigins(builder.Configuration[ConfigKeys.WebDevOrigin] ?? "http://localhost:5173")
        .AllowCredentials()
        .AllowAnyHeader()
        .AllowAnyMethod()));
}

// The website chat widget runs on Kavanii's public website: only the origins in Web:ChatOrigins (comma separated, set
// on Support > Website chat or in the server settings) may call /api/public/chat from a browser. Read on every call, so a
// change saved in the app applies straight away. No cookies are involved (the widget uses its own chat token).
var liveConfiguration = builder.Configuration;
builder.Services.AddCors(o => o.AddPolicy("public-chat", p => p
    .SetIsOriginAllowed(origin => Kavanii.BackOffice.Api.Support.WebsiteChat.OriginAllowed(liveConfiguration, origin))
    .WithMethods("GET", "POST")
    .WithHeaders("Content-Type", "Authorization", "X-Requested-With")));

var app = builder.Build();

// Fail fast: a missing or short signing key stops the app here, not on the first sign-in.
SigningKeys.Validate(app.Configuration, app.Environment);
ForwardedHeadersSetup.ParseNetworks(app.Configuration[ConfigKeys.ForwardedKnownNetworks]); // a bad entry stops here
ForwardedHeadersSetup.ParseProxies(app.Configuration[ConfigKeys.ForwardedKnownProxies]);
foreach (var warning in StartupWarnings.For(app.Configuration, app.Environment))
    app.Logger.LogWarning("Before go-live: {Warning}", warning);
await DatabaseSetup.InitialiseAsync(app.Services);
await storedSettings.LoadAsync(app.Services);

if (isCli)
{
    Environment.ExitCode = await CreateStaffCommand.RunAsync(app.Services, args[1..],
        Environment.GetEnvironmentVariable(CreateStaffCommand.PasswordVariable), Console.Out, Console.Error);
    return;
}

if (await FirstAdminBootstrap.RunAsync(app.Services, app.Configuration) is { } bootstrapped)
    app.Logger.LogWarning("First Admin: {Result}", bootstrapped);

app.UseForwardedHeaders();
app.UseMiddleware<IdlePacingMiddleware>();
app.UseMiddleware<VercelClientIpMiddleware>(); // only with ForwardedHeaders:TrustVercel (Dockerfile.vercel)
app.UseExceptionHandler(); // ProblemDetails, never a stack trace
app.UseMiddleware<SecurityHeadersMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

app.UseStaticFiles(); // the built web app in wwwroot (production)
// The website chat widget: <script src="https://<back office>/widget/chat-widget.js" data-api="https://<back office>">
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(
        Path.Combine(app.Environment.ContentRootPath, "wwwroot-widget")),
    RequestPath = "/widget",
});
app.UseRouting();
// Outside Development there's no default policy, so only endpoints that name one (the public chat) get CORS headers.
app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<RequireBackOfficeHeaderMiddleware>();
app.UseAuthentication();
app.UseMiddleware<ServiceCallAuditMiddleware>();
app.UseAuthorization();

app.MapAuthEndpoints();
app.MapStaffEndpoints();
app.MapStaffRoleEndpoints();
app.MapAuditEndpoints();
app.MapConnectionEndpoints();
app.MapServiceApiEndpoints();
app.MapBillingServiceEndpoints();
app.MapBillingStaffEndpoints();
app.MapLifecycleStaffEndpoints();
app.MapMoneyEndpoints();
global::Kavanii.BackOffice.Api.Notices.NoticeEndpoints.MapNoticeEndpoints(app);
global::Kavanii.BackOffice.Api.Billing.PracticePortalEndpoints.MapPracticePortalEndpoints(app);
global::Kavanii.BackOffice.Api.Billing.PracticeBillingEndpoints.MapPracticeBillingEndpoints(app);
global::Kavanii.BackOffice.Api.Billing.PracticePaymentEndpoints.MapPracticePaymentEndpoints(app);
global::Kavanii.BackOffice.Api.Billing.PracticePlanChangeEndpoints.MapPracticePlanChangeEndpoints(app);
global::Kavanii.BackOffice.Api.Billing.BillingHistory.MapBillingHistory(app);
app.MapUsageStaffEndpoints();
app.MapSupportServiceEndpoints();
app.MapSupportStaffEndpoints();
app.MapSupportTicketToolsEndpoints();
app.MapDashboardEndpoints();
app.MapCustomerEndpoints();
app.MapTrialEndpoints();
global::Kavanii.BackOffice.Api.Trials.WebsiteSignupEndpoints.MapWebsiteSignupEndpoints(app);
app.MapPricingEndpoints();
app.MapKnowledgeEndpoints();
app.MapPracticeAccessEndpoints();
app.MapTechnicalEndpoints();
app.MapAiEndpoints();
app.MapContactCentreEndpoints();
app.MapMarketingEndpoints();
app.MapLeadDeletion();
app.MapWebsiteIntelligenceEndpoints();
app.MapInsightsEndpoints();
app.MapHelpEndpoints();
app.MapRevenueEndpoints();
app.MapRetentionEndpoints();
global::Kavanii.BackOffice.Api.Referrals.ReferralEndpoints.MapReferralEndpoints(app);
app.MapEmailInbound();
app.MapHub<SupportHub>(SupportHub.Path).RequireAuthorization(Policies.SupportView);

// Anything else: unknown API paths are 404; other GETs get the web app so its own routes work on refresh.
app.MapFallback(async (HttpContext http, IWebHostEnvironment env) =>
{
    var path = http.Request.Path;
    var file = env.WebRootFileProvider.GetFileInfo("index.html");
    if (!HttpMethods.IsGet(http.Request.Method) || path.StartsWithSegments("/api") ||
        path.StartsWithSegments("/connect") || path.StartsWithSegments("/health") ||
        path.StartsWithSegments("/webhooks") || path.StartsWithSegments("/hubs") || !file.Exists)
    {
        http.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    http.Response.ContentType = "text/html; charset=utf-8";
    http.Response.Headers.CacheControl = "no-cache";
    await http.Response.SendFileAsync(file);
});

app.Run();

public partial class Program;
