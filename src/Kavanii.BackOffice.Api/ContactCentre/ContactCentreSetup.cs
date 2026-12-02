using System.Security.Claims;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.ContactCentre;

public static class ContactCentrePolicies
{
    /// <summary>The softphone and call screens: Support, Sales, Admin and Platform Owner.</summary>
    public const string Calls = "ContactCentre";

    /// <summary>Outbound AI calls and call consent: Sales, Admin and Platform Owner.</summary>
    public const string OutboundAi = "ContactCentreOutboundAi";

    public static readonly StaffRole[] OutboundAiRoles = [StaffRole.Sales, StaffRole.Admin, StaffRole.PlatformOwner];

    public static bool CanUseOutboundAi(ClaimsPrincipal user) => OutboundAiRoles.Any(r => user.IsInRole(r.ToString()));
}

/// <summary>Service registration for the contact centre (Twilio, the AI phone agent, outbound AI gate).</summary>
public static class ContactCentreSetup
{
    public static IServiceCollection AddContactCentre(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<TwilioOptions>().BindConfiguration(TwilioOptions.Section);
        services.AddOptions<ContactCentreOptions>().BindConfiguration(ContactCentreOptions.Section);
        services.AddHttpClient<ITwilioGateway, TwilioGateway>(http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<ContactCentreService>();
        services.AddScoped<AiPhoneAgent>();
        services.AddScoped<IOutboundConsentSource, CallConsentSource>();

        services.AddAuthorizationBuilder()
            .AddPolicy(ContactCentrePolicies.Calls, p => p.AddAuthenticationSchemes(AuthSchemes.Staff)
                .RequireAuthenticatedUser()
                .RequireRole(nameof(StaffRole.Support), nameof(StaffRole.Sales), nameof(StaffRole.Admin),
                    nameof(StaffRole.PlatformOwner)))
            .AddPolicy(ContactCentrePolicies.OutboundAi, p => p.AddAuthenticationSchemes(AuthSchemes.Staff)
                .RequireAuthenticatedUser()
                .RequireRole(ContactCentrePolicies.OutboundAiRoles.Select(r => r.ToString())));
        return services;
    }
}
