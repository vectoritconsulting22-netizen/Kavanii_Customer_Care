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
        // Read on every use, so values saved in Admin → Settings (and test overrides) apply straight away.
        services.AddTransient(sp => MarketingSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(GoogleHttpClient, http => http.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<GoogleAuth>();
        services.AddSingleton<PlacesClient>();
        services.AddSingleton<GoogleReportsClient>();
        services.AddSingleton<GoogleAdsManager>();
        services.AddScoped<AdConversionService>();
        services.AddSingleton<AdSpendApis>();
        services.AddSingleton<UnsubscribeTokens>();
        services.AddScoped<MarketingAudience>();
        services.AddStudio();
        // Website publishing (GitHub). Settings are read on every use.
        services.AddHttpClient(WebsitePublisher.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<WebsitePublisher>();
        services.AddTransient(sp => WebsiteSettings.From(sp.GetRequiredService<IConfiguration>()));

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
        services.AddHttpClient(LiveSeoSiteProbe.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(90));
        services.AddSingleton<ISeoSiteProbe>(sp => sp.GetRequiredService<SeoOptions>().SampleMode
            ? new NoSeoSiteProbe()
            : ActivatorUtilities.CreateInstance<LiveSeoSiteProbe>(sp));
        services.AddScoped<SeoAgent>();

        // Prospects and lead qualification (the campaign gate is registered by AddStudio).
        services.AddTransient(sp => LeadQualificationSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddHttpClient(WebHttpClient, http => http.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(SafeWebPageFetcher.CreateHandler);
        services.AddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
        services.AddSingleton<IWebPageFetcher, SafeWebPageFetcher>();
        services.AddScoped<ContactFinder>();
        services.AddHttpClient(DataForSeoClient.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(90));
        services.AddScoped<DataForSeoClient>();
        services.AddScoped<RankingAnalyser>();

        // Social publishing (LinkedIn, Facebook, Instagram), Google Business Profile and AI visibility signals.
        services.AddHttpClient(SocialPublisher.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(30));
        services.AddSingleton<SocialPublisher>();
        services.AddTransient(sp => SocialSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton<BusinessProfileClient>();
        services.TryAddSingleton<ILocalRankSource, NoLocalRankSource>();
        services.AddSingleton<AiReferralsClient>();

        // Captcha on website forms (Cloudflare Turnstile). Tests swap ICaptchaVerifier.
        services.AddHttpClient(TurnstileVerifier.HttpClientName, http => http.Timeout = TimeSpan.FromSeconds(10));
        services.TryAddSingleton<ICaptchaVerifier, TurnstileVerifier>();

        // Engage and results: audience, sequences, sends, SMS, reviews, ad spend.
        services.AddEngage();
        return services;
    }
}
