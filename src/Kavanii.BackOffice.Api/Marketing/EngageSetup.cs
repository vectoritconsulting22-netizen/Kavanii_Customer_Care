using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Net.Mime;
using System.Threading.RateLimiting;
using Kavanii.BackOffice.Api.Support;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// Settings for Engage (marketing email, SMS, reviews). Sender name and the public address come from
/// <see cref="MarketingSettings"/> (Marketing:SenderName, Marketing:PublicBaseUrl); SMTP from Email:Smtp:*; SMS from
/// Twilio:*; Places from Google:PlacesApiKey.
/// </summary>
public sealed class EngageSettings
{
    /// <summary>Marketing:PostalAddress, printed on every marketing email (Spam Act sender identification).</summary>
    public string? PostalAddress { get; init; }

    /// <summary>Marketing:FromAddress, for example news@kavanii.com.au. Defaults to Email:From.</summary>
    public string? FromAddress { get; init; }

    /// <summary>Marketing:GooglePlaceId: Kavanii's own Google Business Profile place id (reviews).</summary>
    public string? GooglePlaceId { get; init; }

    /// <summary>Marketing:ReviewLink: overrides the "write a review" link made from the place id.</summary>
    public string? ReviewLinkOverride { get; init; }

    /// <summary>Marketing:PublicPermitsPerMinute: unsubscribe, open and click calls per IP a minute. Default 120.</summary>
    public int PublicPermitsPerMinute { get; init; } = 120;

    public static EngageSettings From(IConfiguration c) => new()
    {
        PostalAddress = Value(c, "Marketing:PostalAddress"),
        FromAddress = Value(c, "Marketing:FromAddress") ?? Value(c, "Email:From"),
        GooglePlaceId = Value(c, "Marketing:GooglePlaceId"),
        ReviewLinkOverride = Value(c, "Marketing:ReviewLink"),
        PublicPermitsPerMinute = int.TryParse(c["Marketing:PublicPermitsPerMinute"], out var p) && p > 0 ? p : 120,
    };

    private static string? Value(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

    public string? ReviewLink => ReviewLinkOverride ?? (GooglePlaceId is null ? null : ReviewsRules.ReviewLink(GooglePlaceId));

    /// <summary>The settings still missing before a marketing email can go out (Spam Act identification and unsubscribe).</summary>
    public List<string> MissingForEmail(MarketingSettings m)
    {
        var missing = new List<string>();
        if (m.SenderName is null) missing.Add("Marketing:SenderName");
        if (PostalAddress is null) missing.Add("Marketing:PostalAddress");
        if (m.PublicBaseUrl is null) missing.Add("Marketing:PublicBaseUrl");
        return missing;
    }
}

/// <summary>A marketing email: text and HTML parts and extra headers (List-Unsubscribe).</summary>
public sealed record MarketingEmail(string To, string? ToName, string FromName, string Subject, string Text, string Html,
    IReadOnlyDictionary<string, string> Headers);

/// <summary>Sends marketing email. Tests and servers without SMTP use the simulated sender (nothing leaves the server).</summary>
public interface IMarketingEmailSender
{
    bool SendsRealEmail { get; }

    /// <summary>Returns the provider's message id, if any.</summary>
    Task<string?> SendAsync(MarketingEmail email, CancellationToken ct);
}

/// <summary>Records who and what subject in memory and the log (never the body). Nothing is sent.</summary>
public sealed class SimulatedMarketingEmailSender(ILogger<SimulatedMarketingEmailSender> logger) : IMarketingEmailSender
{
    public ConcurrentQueue<MarketingEmail> Sent { get; } = new();

    public bool SendsRealEmail => false;

    public Task<string?> SendAsync(MarketingEmail email, CancellationToken ct)
    {
        Sent.Enqueue(email);
        while (Sent.Count > 5000) Sent.TryDequeue(out _);
        logger.LogInformation("Marketing email simulated (no provider) to {To}: {Subject}", email.To, email.Subject);
        return Task.FromResult<string?>(null);
    }
}

/// <summary>Sends through the SMTP server in Email:Smtp:* from Marketing:FromAddress.</summary>
public sealed class SmtpMarketingEmailSender(IOptionsMonitor<EmailOptions> options, EngageSettings engage)
    : IMarketingEmailSender
{
    public bool SendsRealEmail => true;

    public async Task<string?> SendAsync(MarketingEmail email, CancellationToken ct)
    {
        var o = options.CurrentValue;
        var id = $"<{Guid.NewGuid():N}@{o.MessageIdDomain}>";
        using var message = new MailMessage
        {
            From = new MailAddress(engage.FromAddress ?? o.From, email.FromName),
            Subject = email.Subject,
            Body = email.Text,
            IsBodyHtml = false,
        };
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(email.Html, null, MediaTypeNames.Text.Html));
        message.To.Add(new MailAddress(email.To, email.ToName));
        message.Headers.Add("Message-ID", id);
        foreach (var (k, v) in email.Headers) message.Headers.Add(k, v);
        using var client = new SmtpClient(o.Smtp.Host, o.Smtp.Port) { EnableSsl = o.Smtp.EnableSsl };
        if (!string.IsNullOrEmpty(o.Smtp.Username)) client.Credentials = new NetworkCredential(o.Smtp.Username, o.Smtp.Password);
        await client.SendMailAsync(message, ct);
        return id;
    }
}

public static class EngageSetup
{
    /// <summary>The rate limit policy for the anonymous unsubscribe, open and click links.</summary>
    public const string PublicPolicy = "marketing-public";

    /// <summary>Jobs:Engage (default true): the 15-minute loop that sends nurture steps and checks reviews.</summary>
    public const string JobsEnabled = "Jobs:Engage";

    public static IServiceCollection AddEngage(this IServiceCollection services)
    {
        services.AddTransient(sp => EngageSettings.From(sp.GetRequiredService<IConfiguration>()));
        services.AddScoped<EngageSender>();
        services.AddSingleton<ReviewsClient>();
        services.AddSingleton<MailchimpClient>();

        // Real email only with SMTP configured, outside Development and Testing (like the support desk's sender).
        services.AddSingleton<SimulatedMarketingEmailSender>();
        services.AddSingleton<SmtpMarketingEmailSender>();
        services.AddSingleton<IMarketingEmailSender>(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var smtp = !string.IsNullOrWhiteSpace(sp.GetRequiredService<IConfiguration>()["Email:Smtp:Host"]);
            return smtp && !env.IsDevelopment() && !env.IsEnvironment("Testing")
                ? sp.GetRequiredService<SmtpMarketingEmailSender>()
                : sp.GetRequiredService<SimulatedMarketingEmailSender>();
        });

        services.Configure<RateLimiterOptions>(o => o.AddPolicy(PublicPolicy, http =>
        {
            var permits = http.RequestServices.GetRequiredService<EngageSettings>().PublicPermitsPerMinute;
            return RateLimitPartition.GetFixedWindowLimiter("mkt|" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
        }));
        services.AddHostedService<EngageJobsService>();
        services.AddHostedService<WeeklyReportService>();
        return services;
    }
}

/// <summary>
/// Every 15 minutes (Jobs:EngageMinutes): enrols and sends due nurture steps, and refreshes Google reviews once a day.
/// On the shared idle tick when nobody is using the Back Office (<see cref="Infrastructure.IdlePacer"/>). Off when
/// Jobs:Engage is false (tests).
/// </summary>
public sealed class EngageJobsService(IServiceProvider services, IConfiguration configuration, TimeProvider clock,
    Infrastructure.IdlePacer pacer, ILogger<EngageJobsService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue(EngageSetup.JobsEnabled, true)) return;
        var minutes = Math.Clamp(configuration.GetValue("Jobs:EngageMinutes", 15), 1, 24 * 60);
        try { await Task.Delay(TimeSpan.FromMinutes(1), clock, stoppingToken); }
        catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Recorded in Command centre → Automation; a failure is retried once and alerted on.
                await JobRunner.RunAsync(services, JobNames.Engage, "schedule", null, JobRunner.Work(JobNames.Engage, services)!,
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception e) { logger.LogWarning(e, "The nurture job failed; it runs again in {Minutes} minutes.", minutes); }
            try { await pacer.WaitAsync(TimeSpan.FromMinutes(minutes), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
