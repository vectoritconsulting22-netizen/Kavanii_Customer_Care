using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// The real app on a temporary SQLite file, in a non-Development environment ("Testing") so the Secure cookie,
/// HSTS and fail-fast paths are the production ones. Clients use https://localhost so Secure cookies flow.
/// </summary>
public sealed class BackOfficeFactory : WebApplicationFactory<Program>
{
    public const string ServiceClientId = "kavanii";
    public const string ServiceClientSecret = "test-only-kavanii-client-secret";
    public const string ServiceClientScopes = "practices.read subscriptions.read";

    /// <summary>A second client that may also write subscriptions (checkout, portal).</summary>
    public const string BillingClientId = "kavanii-billing";
    public const string BillingClientSecret = "test-only-kavanii-billing-secret";
    public const string BillingClientScopes = "subscriptions.read subscriptions.write";

    /// <summary>Kavanii's support client: tickets and chat (contract 6).</summary>
    public const string SupportClientId = "kavanii-support";
    public const string SupportClientSecret = "test-only-kavanii-support-secret";
    public const string SupportClientScopes = "tickets.write chat.write";

    /// <summary>The public website's client: starts trials and checks emails (contract 11.1).</summary>
    public const string WebsiteClientId = "website";
    public const string WebsiteClientSecret = "test-only-website-client-secret";
    public const string WebsiteClientScopes = "trials.create";

    public const string EmailInboundKey = "test-only-email-inbound-key";

    public const string ReturnUrl = "https://app.kavanii.test/settings/subscription";

    /// <summary>Stands in for Stripe unless <see cref="UseRealStripeGateway"/> is set.</summary>
    public FakeStripeGateway Stripe { get; } = new();

    /// <summary>The real Stripe.net gateway (with whatever Stripe settings are given; none by default).</summary>
    public bool UseRealStripeGateway { get; set; }

    /// <summary>When set, the Kavanii client sends its calls here instead of the network.</summary>
    public HttpMessageHandler? KavaniiHandler { get; set; }

    /// <summary>When set, the website publisher's GitHub calls come here instead of the network.</summary>
    public HttpMessageHandler? GitHubHandler { get; set; }

    /// <summary>When set, Microsoft sign-in and Graph calls (the support mailbox) come here instead of the network.</summary>
    public HttpMessageHandler? GraphHandler { get; set; }

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "kbo-tests-" + Guid.NewGuid().ToString("N"));

    public Dictionary<string, string?> Settings { get; } = new();

    /// <summary>Settings Program.cs reads while it registers services (before the app configuration above is applied).</summary>
    public Dictionary<string, string?> HostSettings { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_folder);
        builder.UseEnvironment("Testing");
        foreach (var (k, v) in HostSettings) builder.UseSetting(k, v);
        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Database:Provider"] = "Sqlite",
                ["ConnectionStrings:BackOffice"] = $"Data Source={Path.Combine(_folder, "test.db")};Pooling=False",
                ["Session:SigningKey"] = "test-only-session-signing-key-0123456789abcdef",
                ["ServiceApi:SigningKey"] = "test-only-service-signing-key-0123456789abcdef",
                [$"ServiceApi:Clients:{ServiceClientId}:SecretSha256"] = Sha256Hex(ServiceClientSecret),
                [$"ServiceApi:Clients:{ServiceClientId}:Scopes"] = ServiceClientScopes,
                ["DataProtection:KeysPath"] = Path.Combine(_folder, "keys"),
                ["RateLimiting:AuthPermitsPerMinute"] = "10000",
                ["RateLimiting:ServicePermitsPerMinute"] = "10000",
                ["Kavanii:BaseUrl"] = "",
                ["Kavanii:ClientId"] = "",
                ["Kavanii:ClientSecret"] = "",
                [$"ServiceApi:Clients:{BillingClientId}:SecretSha256"] = Sha256Hex(BillingClientSecret),
                [$"ServiceApi:Clients:{BillingClientId}:Scopes"] = BillingClientScopes,
                ["Kavanii:ReturnUrls"] = "https://app.kavanii.test/settings, https://other.kavanii.test/",
                ["Billing:BackgroundJobs"] = "false",
                ["Stripe:SecretKey"] = "",
                ["Stripe:WebhookSecret"] = "",
                [$"ServiceApi:Clients:{SupportClientId}:SecretSha256"] = Sha256Hex(SupportClientSecret),
                [$"ServiceApi:Clients:{SupportClientId}:Scopes"] = SupportClientScopes,
                [$"ServiceApi:Clients:{WebsiteClientId}:SecretSha256"] = Sha256Hex(WebsiteClientSecret),
                [$"ServiceApi:Clients:{WebsiteClientId}:Scopes"] = WebsiteClientScopes,
                ["Support:BackgroundJobs"] = "false",
                // The automatic first look at new tickets has its own tests (TicketAutoReviewTests); elsewhere tickets go
                // straight to the assignment rules as before.
                ["Support:AutoReview:Enabled"] = "false",
                ["Jobs:Nightly"] = "false",
                ["Jobs:Engage"] = "false",
                ["Jobs:ChatIntelligence"] = "false",
                // Always open, so chat tests don't depend on the time of day (SupportHoursTests cover real hours).
                ["Support:Hours"] = "Mon-Sun 00:00-24:00 UTC",
                ["Email:InboundKey"] = EmailInboundKey,
                ["Email:From"] = "support@kavanii.test",
                ["Email:Smtp:Host"] = "",
            };
            foreach (var (k, v) in Settings) settings[k] = v;
            config.AddInMemoryCollection(settings);
        });
        builder.ConfigureTestServices(services =>
        {
            if (!UseRealStripeGateway) services.AddSingleton<IStripeGateway>(Stripe);
            // Never probe real certificates or call PageSpeed from tests.
            services.AddSingleton<Kavanii.BackOffice.Api.Marketing.ISeoSiteProbe>(SeoProbe);
            // Never call Cloudflare: the token "pass" passes, "down" is unavailable, anything else fails.
            services.AddSingleton<Kavanii.BackOffice.Api.Marketing.ICaptchaVerifier>(Captcha);
            if (KavaniiHandler is { } handler)
                services.AddHttpClient<KavaniiServiceClient>().ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(handler));
            if (GraphHandler is { } graph)
                services.AddHttpClient(Kavanii.BackOffice.Api.Support.MicrosoftMailbox.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(graph));
            if (GitHubHandler is { } github)
                services.AddHttpClient(Kavanii.BackOffice.Api.Marketing.WebsitePublisher.HttpClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => new NonDisposing(github));
        });
    }

    public FakeSeoProbe SeoProbe { get; } = new();

    public FakeCaptchaVerifier Captcha { get; } = new();

    /// <summary>The client factory disposes handlers it's given; keep the test's stub alive across calls.</summary>
    private sealed class NonDisposing(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }

    /// <summary>A client holding a service token for the read+write billing client.</summary>
    public async Task<HttpClient> BillingServiceClient(string? scope = null)
    {
        var token = await ServiceToken(scope, BillingClientId, BillingClientSecret);
        var client = Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>
    /// A client holding a support token (tickets.write and chat.write unless a scope is asked for), acting for one
    /// Kavanii person through the contract 6.1 headers.
    /// </summary>
    public async Task<HttpClient> SupportServiceClient(Guid userId, bool owner = false, string? scope = null)
    {
        var client = Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            await ServiceToken(scope, SupportClientId, SupportClientSecret));
        client.DefaultRequestHeaders.Add("X-Kavanii-User", userId.ToString());
        client.DefaultRequestHeaders.Add("X-Kavanii-Owner", owner ? "true" : "false");
        return client;
    }

    /// <summary>The logging email sender every test uses (nothing is ever sent).</summary>
    public Kavanii.BackOffice.Api.Support.LoggingEmailSender Emails =>
        Services.GetRequiredService<Kavanii.BackOffice.Api.Support.LoggingEmailSender>();

    /// <summary>Marks a staff member Available with a fresh check-in, so chat is offered.</summary>
    public Task MakeAvailable(Guid staffId) => WithDb(async db =>
    {
        var row = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
            db.SupportAgentPresence, p => p.StaffUserId == staffId);
        if (row is null)
        {
            row = new Kavanii.BackOffice.Api.Support.SupportAgentPresence { StaffUserId = staffId };
            db.SupportAgentPresence.Add(row);
        }
        row.Status = Kavanii.BackOffice.Api.Support.AgentStatuses.Available;
        row.LastSeenUtc = DateTime.UtcNow;
        row.UpdatedUtc = DateTime.UtcNow;
        return await db.SaveChangesAsync();
    });

    /// <summary>A client holding a service token for the read-only "kavanii" client.</summary>
    /// <summary>A client holding the website's token (trials.create).</summary>
    public async Task<HttpClient> WebsiteServiceClient()
    {
        var client = Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",
            await ServiceToken(null, WebsiteClientId, WebsiteClientSecret));
        return client;
    }

    public async Task<HttpClient> ReadOnlyServiceClient()
    {
        var client = Client(withHeader: false);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", await ServiceToken());
        return client;
    }

    public async Task<BillingAccount> SeedAccount(Action<BillingAccount>? change = null)
    {
        var now = DateTime.UtcNow;
        var account = new BillingAccount
        {
            PracticeId = Guid.NewGuid(),
            PracticeName = "Practice " + Guid.NewGuid().ToString("N")[..6],
            Status = BillingStatuses.Trial,
            PlanCode = "KAV102",
            Places = 5,
            TrialEndsUtc = now.AddDays(10),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        change?.Invoke(account);
        await WithDb(async db =>
        {
            db.BillingAccounts.Add(account);
            await db.SaveChangesAsync();
            return 0;
        });
        return account;
    }

    public Task<BillingAccount> Account(Guid practiceId) =>
        WithDb(db => Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
            Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(db.BillingAccounts),
            a => a.PracticeId == practiceId));

    /// <summary>Gives every plan Stripe price ids, as "Sync plans to Stripe" would.</summary>
    public Task SeedPlanPrices() => WithDb(async db =>
    {
        foreach (var plan in db.Plans)
        {
            plan.StripeProductId ??= "prod_" + plan.Code;
            plan.StripeMonthlyPriceId ??= $"price_{plan.Code}_month";
            plan.StripeAnnualPriceId ??= $"price_{plan.Code}_year";
            plan.StripeMonthlyCents = plan.MonthlyExGstCents;
            plan.StripeAnnualCents = plan.AnnualExGstCents;
            plan.NeedsSync = false;
        }
        await db.SaveChangesAsync();
        return 0;
    });

    public HttpClient Client(bool withHeader = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        if (withHeader) client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        return client;
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public async Task<T> WithDb<T>(Func<BackOfficeDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
    }

    /// <summary>Adds a staff member straight to the database. With <paramref name="mfa"/>, MFA is already set up.</summary>
    public async Task<SeededStaff> SeedStaff(StaffRole role, bool mfa = true, string password = "correct-horse-battery-1")
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
        var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();

        var secret = Totp.NewSecret();
        var user = new StaffUser
        {
            Email = $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test",
            Name = $"Test {role}",
            Role = role,
            CreatedUtc = DateTime.UtcNow,
            MfaEnabled = mfa,
            MfaSecret = mfa ? protector.Protect(Base32.Encode(secret)) : null,
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.StaffUsers.Add(user);
        await db.SaveChangesAsync();
        return new SeededStaff(user.Id, user.Email, password, secret);
    }

    /// <summary>Full sign-in (password then MFA code) for a seeded staff member; returns a client holding the cookie.</summary>
    public async Task<HttpClient> SignedInClient(StaffRole role)
    {
        var staff = await SeedStaff(role);
        return await SignIn(staff);
    }

    /// <summary>Signs in a new staff member holding the role definition <paramref name="roleDefinitionId"/> (built-in or custom).</summary>
    public async Task<HttpClient> SignedInClientAs(Guid roleDefinitionId)
    {
        var staff = await SeedStaff(StaffRole.Marketing);
        await WithDb(async db =>
        {
            var u = await db.StaffUsers.FirstAsync(x => x.Id == staff.Id);
            u.RoleDefinitionId = roleDefinitionId;
            return await db.SaveChangesAsync();
        });
        return await SignIn(staff);
    }

    private async Task<HttpClient> SignIn(SeededStaff staff)
    {
        var client = Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        var mfa = await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) });
        mfa.EnsureSuccessStatusCode();
        return client;
    }

    public async Task<string> ServiceToken(string? scope = null, string clientId = ServiceClientId,
        string clientSecret = ServiceClientSecret)
    {
        using var client = Client(withHeader: false);
        var form = new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
        };
        if (scope is not null) form["scope"] = scope;
        var response = await client.PostAsync("/connect/token", new FormUrlEncodedContent(form));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString()!;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

public sealed record SeededStaff(Guid Id, string Email, string Password, byte[] Secret);

/// <summary>Stands in for Cloudflare Turnstile and remembers the secrets and tokens it was asked about.</summary>
public sealed class FakeCaptchaVerifier : Kavanii.BackOffice.Api.Marketing.ICaptchaVerifier
{
    public System.Collections.Concurrent.ConcurrentQueue<(string Secret, string? Token)> Calls { get; } = new();

    public Task<Kavanii.BackOffice.Api.Marketing.CaptchaResult> VerifyAsync(string secret, string? token, CancellationToken ct)
    {
        Calls.Enqueue((secret, token));
        return Task.FromResult(token switch
        {
            "pass" => Kavanii.BackOffice.Api.Marketing.CaptchaResult.Passed,
            "down" => Kavanii.BackOffice.Api.Marketing.CaptchaResult.Unavailable,
            _ => Kavanii.BackOffice.Api.Marketing.CaptchaResult.Failed,
        });
    }
}
