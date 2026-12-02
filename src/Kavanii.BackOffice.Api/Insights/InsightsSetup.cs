namespace Kavanii.BackOffice.Api.Insights;

/// <summary>
/// Service registration for Insights (Phase 5). The nightly health scoring is <see cref="InsightsJobs.RunNightlyAsync"/>;
/// it isn't scheduled here.
/// </summary>
public static class InsightsSetup
{
    public static IServiceCollection AddInsights(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<FollowUpService>();
        return services;
    }
}
