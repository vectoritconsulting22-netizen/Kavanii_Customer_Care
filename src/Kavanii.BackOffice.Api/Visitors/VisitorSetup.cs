using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kavanii.BackOffice.Api.Visitors;

/// <summary>Website visits and website chat intelligence: services, endpoints and the 15-minute loop.</summary>
public static class VisitorSetup
{
    /// <summary>Jobs:ChatIntelligence (default true): the 15-minute loop for chat summaries and hot-lead alerts.</summary>
    public const string JobsEnabled = "Jobs:ChatIntelligence";

    public static IServiceCollection AddWebsiteIntelligence(this IServiceCollection services, bool background)
    {
        services.TryAddSingleton<INetworkLookup, MmdbNetworkLookup>();
        services.AddScoped<VisitRecorder>();
        services.AddScoped<VisitorJobs>();
        services.AddScoped<ChatQualifier>();
        services.AddScoped<ChatInsightsJob>();
        if (background) services.AddHostedService<ChatIntelligenceService>();
        return services;
    }

    public static void MapWebsiteIntelligenceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapVisitorEndpoints();
        app.MapWebInsightsEndpoints();
        app.MapLiveVisitorsEndpoints();
    }
}

/// <summary>
/// Every 15 minutes (Jobs:ChatIntelligenceMinutes): website chat summaries, chat leads and hot-lead emails. On the
/// shared idle tick when nobody is using the Back Office (<see cref="Infrastructure.IdlePacer"/>).
/// </summary>
public sealed class ChatIntelligenceService(IServiceProvider services, IConfiguration configuration, TimeProvider clock,
    Infrastructure.IdlePacer pacer, ILogger<ChatIntelligenceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(VisitorSetup.JobsEnabled, true)) return;
        var minutes = Math.Clamp(configuration.GetValue("Jobs:ChatIntelligenceMinutes", 15), 1, 24 * 60);
        try { await Task.Delay(TimeSpan.FromMinutes(3), clock, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Marketing.JobRunner.RunAsync(services, Marketing.JobNames.ChatIntelligence, "schedule", null,
                    Marketing.JobRunner.Work(Marketing.JobNames.ChatIntelligence, services)!, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "Website chat intelligence failed; it runs again in {Minutes} minutes.", minutes); }
            try { await pacer.WaitAsync(TimeSpan.FromMinutes(minutes), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
