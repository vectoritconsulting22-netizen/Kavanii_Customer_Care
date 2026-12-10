namespace Kavanii.BackOffice.Api.Infrastructure;

/// <summary>
/// Runs the once-a-day work (marketing upkeep: keyword positions and place refreshes; insights: customer health
/// snapshots) at about 2 am Sydney time, and once shortly after start if it hasn't run today. Off when
/// <c>Jobs:Nightly</c> is false (tests turn it off).
/// </summary>
public sealed class NightlyJobsService(IServiceProvider services, IConfiguration configuration, TimeProvider clock,
    ILogger<NightlyJobsService> logger) : BackgroundService
{
    public const string Enabled = "Jobs:Nightly";
    private static readonly TimeZoneInfo Sydney =
        Support.SupportHours.FindZone("Australia/Sydney") ?? TimeZoneInfo.Utc;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(Enabled, true)) return;
        DateOnly? lastRun = null;
        try { await Task.Delay(TimeSpan.FromMinutes(2), clock, stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Sydney);
            var today = DateOnly.FromDateTime(local.DateTime);
            // First pass after start, then each day from 2 am.
            if (lastRun is null || (lastRun < today && local.Hour >= 2))
            {
                // Each run is recorded (Command centre → Automation), retried once, and alerted on if it still fails.
                await RunAsync(Marketing.JobNames.MarketingUpkeep, stoppingToken);
                await RunAsync(Marketing.JobNames.SeoAgent, stoppingToken);
                await RunAsync(Marketing.JobNames.CustomerHealth, stoppingToken);
                await RunAsync(Marketing.JobNames.RevenueSnapshot, stoppingToken);
                await RunAsync(Marketing.JobNames.RetentionSignals, stoppingToken);
                await RunAsync(Marketing.JobNames.WebsiteVisits, stoppingToken);
                lastRun = today;
            }
            try { await Task.Delay(TimeSpan.FromMinutes(15), clock, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task RunAsync(string job, CancellationToken ct)
    {
        try { await Marketing.JobRunner.RunAsync(services, job, "schedule", null, Marketing.JobRunner.Work(job, services)!, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { logger.LogWarning(e, "The nightly {Job} job couldn't be recorded; it runs again tomorrow.", job); }
    }
}
