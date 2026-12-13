using System.Net;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

public static class SupportJobSettings
{
    /// <summary>False turns the support outbox loop off (tests drive it by hand). Default true.</summary>
    public const string Enabled = "Support:BackgroundJobs";
    public const string OutboxSeconds = "Support:OutboxSeconds";
    public const int DefaultOutboxSeconds = 10;
}

public sealed record SupportOutboxResult(int Sent, int Failed, int GaveUp);

/// <summary>
/// Delivers queued ticket events (to Kavanii, contract 6.4) and customer emails. A failure waits 5 s, 10 s, 20 s ... up to
/// 10 minutes between tries. A 4xx from Kavanii is final (Kavanii has said no; sending again won't change that), and
/// anything still undelivered after two days is given up, with the reason kept for staff.
/// </summary>
public sealed class SupportOutboxSender(BackOfficeDbContext db, KavaniiServiceClient kavanii, IEmailSender email,
    TimeProvider clock, ILogger<SupportOutboxSender> logger)
{
    public static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan LongestRetry = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromDays(2);
    public const int BatchSize = 50;

    public static TimeSpan Backoff(int attempts)
    {
        var seconds = FirstRetry.TotalSeconds * Math.Pow(2, Math.Clamp(attempts - 1, 0, 20));
        return TimeSpan.FromSeconds(Math.Min(seconds, LongestRetry.TotalSeconds));
    }

    public async Task<SupportOutboxResult> SendDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var query = db.SupportOutbox.Where(o => o.SentUtc == null && o.GaveUpUtc == null && o.NextAttemptUtc <= now);
        // Without a Kavanii connection, events wait (untried) until it's set up; emails still go.
        if (!kavanii.IsConfigured) query = query.Where(o => o.Kind != OutboxKinds.TicketEvent);
        var due = await query.OrderBy(o => o.Id).Take(BatchSize).ToListAsync(ct);

        int sent = 0, failed = 0, gaveUp = 0;
        foreach (var row in due)
        {
            var attemptAt = clock.GetUtcNow().UtcDateTime;
            row.Attempts++;
            row.LastAttemptUtc = attemptAt;
            try
            {
                await DeliverAsync(row, ct);
                row.SentUtc = attemptAt;
                row.LastError = null;
                sent++;
            }
            catch (KavaniiServiceException e) when (e.Status is { } s && (int)s is >= 400 and < 500 &&
                                                    s is not HttpStatusCode.Unauthorized and not HttpStatusCode.RequestTimeout and not HttpStatusCode.TooManyRequests)
            {
                // Kavanii refused this event (unknown person or practice, bad body): final.
                row.LastError = Cut(e.Message, 500);
                row.GaveUpUtc = attemptAt;
                gaveUp++;
                logger.LogWarning("Kavanii refused ticket event {EventId}: {Error}", row.EventId, e.Message);
            }
            catch (Exception e) when (e is KavaniiServiceException or JsonException or HttpRequestException or
                                          System.Net.Mail.SmtpException or InvalidOperationException or IOException or
                                          MailboxException)
            {
                row.LastError = Cut(e.Message, 500);
                if (attemptAt - row.CreatedUtc >= GiveUpAfter)
                {
                    row.GaveUpUtc = attemptAt;
                    gaveUp++;
                }
                else
                {
                    row.NextAttemptUtc = attemptAt + Backoff(row.Attempts);
                    failed++;
                }
                logger.LogWarning("Couldn't deliver support {Kind} {Id} (try {Attempts}): {Error}", row.Kind, row.Id,
                    row.Attempts, e.Message);
            }
            await db.SaveChangesAsync(ct);
        }
        return new SupportOutboxResult(sent, failed, gaveUp);
    }

    private async Task DeliverAsync(SupportOutbox row, CancellationToken ct)
    {
        switch (row.Kind)
        {
            case OutboxKinds.TicketEvent:
                using (var doc = JsonDocument.Parse(row.PayloadJson))
                    await kavanii.PostTicketEventAsync(row.PracticeId ?? Guid.Empty, doc.RootElement.Clone(), ct);
                break;
            case OutboxKinds.Email:
                var message = JsonSerializer.Deserialize<OutboundEmail>(row.PayloadJson, SupportDesk.PayloadJson)
                              ?? throw new JsonException("The queued email couldn't be read.");
                await email.SendAsync(message, ct);
                break;
            default:
                throw new InvalidOperationException($"Unknown outbox kind {row.Kind}.");
        }
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>
/// Runs the support outbox (and the automatic first look at new tickets, <see cref="TicketAutoReview"/>) straight after
/// something is queued, and every 10 seconds anyway. Once at start it upgrades
/// rows made before the service desk (<see cref="SupportDataUpgrade"/>); every minute it closes tickets resolved 7 days
/// ago with no reply, and moves tickets away from owners who are on leave or no longer active. When nobody is using
/// the Back Office it runs on the shared idle tick instead (<see cref="Infrastructure.IdlePacer"/>); something queued
/// still runs it straight away.
/// </summary>
public sealed class SupportBackgroundService(IServiceScopeFactory scopes, IConfiguration configuration,
    SupportOutboxSignal signal, Infrastructure.IdlePacer pacer, ILogger<SupportBackgroundService> logger) : BackgroundService
{
    public static readonly TimeSpan HousekeepingEvery = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(SupportJobSettings.Enabled, true)) return;
        var every = TimeSpan.FromSeconds(Math.Max(2,
            configuration.GetValue(SupportJobSettings.OutboxSeconds, SupportJobSettings.DefaultOutboxSeconds)));

        var upgraded = false;
        var lastHousekeeping = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (!upgraded)
                {
                    var rows = await SupportDataUpgrade.RunAsync(
                        scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>(), stoppingToken);
                    if (rows > 0) logger.LogInformation("Brought {Rows} support tickets up to the service desk statuses.", rows);
                    upgraded = true;
                }
                if (DateTime.UtcNow - lastHousekeeping >= HousekeepingEvery)
                {
                    lastHousekeeping = DateTime.UtcNow;
                    await RunHousekeepingAsync(scope.ServiceProvider, stoppingToken);
                }
                // The automatic first look at new tickets, before sending, so its emails go out in the same pass.
                if (TicketAutoReview.On(configuration)) await TicketAutoReview.RunAsync(scope.ServiceProvider, stoppingToken);
                await scope.ServiceProvider.GetRequiredService<SupportOutboxSender>().SendDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "The support background run failed; it will run again.");
            }

            try { await pacer.WaitAsync(every, stoppingToken, (delay, ct) => signal.WaitAsync(delay, ct)); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>Auto-close after 7 days in Resolved or Customer confirmation, and reassignment away from leave.</summary>
    public static async Task RunHousekeepingAsync(IServiceProvider services, CancellationToken ct)
    {
        var desk = services.GetRequiredService<SupportDesk>();
        await desk.AutoCloseConfirmedAsync(ct);
        await desk.AutoCloseIdleChatsAsync(ct);
        await desk.ReassignFromLeaveAsync(ct);
        // SLA approaching or breached, said once per deadline, and the event log kept to 14 days (Command Centre).
        await TicketSlaWatch.RunAsync(services, ct);
    }
}
