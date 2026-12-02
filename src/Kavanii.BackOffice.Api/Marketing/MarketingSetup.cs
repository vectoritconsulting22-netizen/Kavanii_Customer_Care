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
        services.AddStudio();

        // SEO agent (advise-only). Tests swap ISeoHttp (a fake site) and ISeoHostResolver; Seo:SampleMode serves a
        // built-in demo site and never touches the network.
        services.AddSingleton(sp => SeoOptions.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(SeoOptions.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(60))
            .ConfigurePrimaryHttpMessageHandler(HttpSeoClient.CreateHandler);
        services.AddSingleton<ISeoHostResolver, DnsSeoHostResolver>();
        services.AddSingleton<ISeoHttp>(sp => sp.GetRequiredService<SeoOptions>().SampleMode
            ? new SampleSeoSite()
            : new HttpSeoClient(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<SeoOptions>()));
        services.AddSingleton<SeoFetcher>();
        services.AddScoped<SeoAgent>();

        // Prospects and lead qualification (the campaign gate is registered by AddStudio).
        services.AddSingleton(sp => LeadQualificationSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(WebHttpClient, http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(SafeWebPageFetcher.CreateHandler);
        services.AddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
        services.AddSingleton<IWebPageFetcher, SafeWebPageFetcher>();
        services.AddScoped<ContactFinder>();

        // Engage and results: audience, sequences, sends, SMS, reviews, ad spend.
        services.AddEngage();
        return services;
    }
}
