using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace Kavanii.BackOffice.Api.Security;

public static class AuthenticationSetup
{
    public static IServiceCollection AddBackOfficeAuth(this IServiceCollection services)
    {
        // No default scheme on purpose: every endpoint names its scheme through its policy.
        services.AddAuthentication()
            .AddJwtBearer(AuthSchemes.Staff, _ => { })
            .AddJwtBearer(AuthSchemes.Service, _ => { });

        services.AddOptions<JwtBearerOptions>(AuthSchemes.Staff).Configure<IConfiguration>((o, cfg) =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = Parameters(SigningKeys.Read(cfg, ConfigKeys.SessionSigningKey), Issuers.Staff);
            o.Events = new JwtBearerEvents
            {
                // Only the session cookie counts. NoResult stops the handler falling back to the Authorization header.
                OnMessageReceived = ctx =>
                {
                    var cookie = ctx.Request.Cookies[SessionCookie.Name];
                    if (string.IsNullOrEmpty(cookie)) ctx.NoResult();
                    else ctx.Token = cookie;
                    return Task.CompletedTask;
                },
                // The person must still exist, be active, and hold the same security stamp as when they signed in.
                OnTokenValidated = async ctx =>
                {
                    var sub = ctx.Principal?.FindFirst(StaffClaims.Subject)?.Value;
                    var stamp = ctx.Principal?.FindFirst(StaffClaims.Stamp)?.Value;
                    if (!Guid.TryParse(sub, out var id) || stamp is null)
                    {
                        ctx.Fail("Session is not valid.");
                        return;
                    }

                    var db = ctx.HttpContext.RequestServices.GetRequiredService<BackOfficeDbContext>();
                    var user = await db.StaffUsers.AsNoTracking()
                        .Where(u => u.Id == id)
                        .Select(u => new { u.IsActive, u.SecurityStamp, u.MustChangePassword })
                        .SingleOrDefaultAsync(ctx.HttpContext.RequestAborted);
                    if (user is null || !user.IsActive || user.SecurityStamp != stamp)
                        ctx.Fail("Session has ended.");
                    else if (user.MustChangePassword)
                        ctx.HttpContext.Items[PasswordChangeGate.ItemKey] = true; // see PasswordChangeAuthorizationResultHandler
                },
            };
        });

        services.AddOptions<JwtBearerOptions>(AuthSchemes.Service).Configure<IConfiguration>((o, cfg) =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = Parameters(SigningKeys.Read(cfg, ConfigKeys.ServiceSigningKey), Issuers.Service);
            o.TokenValidationParameters.NameClaimType = "sub";
            // Only the Authorization header counts (the handler's default); cookies are never read here.
        });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Staff, p => p.AddAuthenticationSchemes(AuthSchemes.Staff).RequireAuthenticatedUser())
            .AddPolicy(Policies.Admin, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner))
            .AddPolicy(Policies.Billing, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Billing))
            .AddPolicy(Policies.Support, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Support))
            .AddPolicy(Policies.BillingView, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Billing,
                StaffRole.Support, StaffRole.Sales))
            .AddPolicy(Policies.Pricing, p => StaffRoles(p, StaffRole.PlatformOwner))
            .AddPolicy(Policies.CustomersView, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Billing,
                StaffRole.Support, StaffRole.Sales, StaffRole.Marketing))
            .AddPolicy(Policies.Trials, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Sales))
            .AddPolicy(Policies.SubscriptionsRead, p => p.RequireServiceScope("subscriptions.read"))
            .AddPolicy(Policies.SubscriptionsWrite, p => p.RequireServiceScope("subscriptions.write"))
            .AddPolicy(Policies.SupportView, p => StaffRoles(p, StaffRole.Admin, StaffRole.PlatformOwner, StaffRole.Support,
                StaffRole.Billing))
            .AddPolicy(Policies.TicketsWrite, p => p.RequireServiceScope(Policies.TicketsWrite))
            .AddPolicy(Policies.ChatWrite, p => p.RequireServiceScope(Policies.ChatWrite))
            .AddPolicy(Policies.Service, p => p.AddAuthenticationSchemes(AuthSchemes.Service).RequireAuthenticatedUser());

        // A temporary password must be changed before any other staff call works.
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, PasswordChangeAuthorizationResultHandler>();

        return services;
    }

    /// <summary>For service endpoints that need a scope (later versions): no scope gives 403.</summary>
    public static AuthorizationPolicyBuilder RequireServiceScope(this AuthorizationPolicyBuilder policy, string scope) =>
        policy.AddAuthenticationSchemes(AuthSchemes.Service)
            .RequireAuthenticatedUser()
            .RequireAssertion(ctx => ServiceScopes.Of(ctx.User).Contains(scope));

    private static void StaffRoles(AuthorizationPolicyBuilder p, params StaffRole[] roles) =>
        p.AddAuthenticationSchemes(AuthSchemes.Staff)
            .RequireAuthenticatedUser()
            .RequireRole(roles.Select(r => r.ToString()));

    private static TokenValidationParameters Parameters(SecurityKey key, string issuer) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = issuer,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = key,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = StaffClaims.Name,
        RoleClaimType = StaffClaims.Role,
    };
}

public static class ServiceScopes
{
    public static string[] Of(System.Security.Claims.ClaimsPrincipal user) =>
        (user.FindFirst("scope")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
}

public static class SessionCookie
{
    public const string Name = "kbo_session";

    public static CookieOptions Options(IHostEnvironment env, DateTimeOffset? expires) => new()
    {
        HttpOnly = true,
        Secure = !env.IsDevelopment(),
        SameSite = SameSiteMode.Strict,
        Path = "/",
        IsEssential = true,
        Expires = expires,
    };
}
