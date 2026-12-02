using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>Service registration for the Marketing module.</summary>
public static class MarketingSetup
{
    /// <summary>The named HttpClient for every Google call (tests swap its primary handler).</summary>
    public const string GoogleHttpClient = "marketing-google";

    /// <summary>The named HttpClient the contact finder reads practice websites with (SSRF-guarded handler).</summary>
    public const string WebHttpClient = "marketing-web";

    public static IServiceCollection AddMarketing(this IServiceCollection services, IConfiguration configuration)
    {
        // Read when first used, so settings applied after registration (tests, secret stores) are seen.
        services.AddSingleton(sp => MarketingSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(GoogleHttpClient, http => http.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<GoogleAuth>();
        services.AddSingleton<PlacesClient>();
        services.AddSingleton<GoogleReportsClient>();
        services.AddSingleton<UnsubscribeTokens>();
        services.AddScoped<MarketingAudience>();

        // Prospects and lead qualification. The real campaign gate (campaigns module) replaces this fallback.
        services.TryAddScoped<ICampaignGate, NoCampaignsYetGate>();
        services.AddSingleton(sp => LeadQualificationSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(WebHttpClient, http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(SafeWebPageFetcher.CreateHandler);
        services.AddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
        services.AddSingleton<IWebPageFetcher, SafeWebPageFetcher>();
        services.AddScoped<ContactFinder>();
        return services;
    }
}
