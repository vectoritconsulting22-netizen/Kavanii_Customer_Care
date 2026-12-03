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

    public static bool CanUseOutboundAi(ClaimsPrincipal user) => Perms.Can(user, Perms.OutboundAiUse);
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
        services.AddScoped<CallConsentSource>();
        services.AddScoped<IOutboundConsentSource, Marketing.LeadAwareConsentSource>();
        services.AddHttpClient<IDncrWashClient, DncrWashClient>(http => http.Timeout = TimeSpan.FromSeconds(30));
        services.AddScoped<SalesCallRunner>();
        services.AddHostedService<SalesCallScheduler>();

        services.AddAuthorizationBuilder()
            .AddPolicy(ContactCentrePolicies.Calls, p => p.AddAuthenticationSchemes(AuthSchemes.Staff)
                .RequireAuthenticatedUser()
                .RequireClaim(Perms.ClaimType, Perms.CallsUse))
            .AddPolicy(ContactCentrePolicies.OutboundAi, p => p.AddAuthenticationSchemes(AuthSchemes.Staff)
                .RequireAuthenticatedUser()
                .RequireClaim(Perms.ClaimType, Perms.OutboundAiUse));
        return services;
    }
}
