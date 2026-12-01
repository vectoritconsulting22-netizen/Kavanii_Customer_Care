using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Kavanii.BackOffice.Api.Security;

namespace Kavanii.BackOffice.Api.Infrastructure;

public static class RateLimits
{
    public const string Auth = "auth";
    public const int DefaultPermitsPerMinute = 10;

    /// <summary>Calls per minute per IP to /api/v1/* and /webhooks/* (generous: it only stops floods).</summary>
    public const int DefaultServicePermitsPerMinute = 300;

    public static IServiceCollection AddBackOfficeRateLimits(this IServiceCollection services)
    {
        services.AddSingleton<RepeatedFailureGate>();
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.OnRejected = async (ctx, ct) =>
            {
                ctx.HttpContext.Response.Headers.RetryAfter = "60";
                await Results.Problem(title: "Too many tries in a short time. Wait a minute and try again.",
                        statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(ctx.HttpContext);
            };

            // Fixed window per client IP. Behind a proxy, forwarded headers must be set up so this is the caller's IP.
            o.AddPolicy(Auth, http =>
            {
                var permits = http.RequestServices.GetRequiredService<IConfiguration>()
                    .GetValue(ConfigKeys.AuthPermitsPerMinute, DefaultPermitsPerMinute);
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, permits),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            });

            // The service API and the webhooks: one fixed window per IP across all of them. Everything else is
            // untouched here (the staff app has its own limits on sign-in).
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                if (!IsServiceOrWebhook(http.Request.Path)) return RateLimitPartition.GetNoLimiter("");
                var permits = http.RequestServices.GetRequiredService<IConfiguration>()
                    .GetValue(ConfigKeys.ServicePermitsPerMinute, DefaultServicePermitsPerMinute);
                return RateLimitPartition.GetFixedWindowLimiter(
                    "service|" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, permits),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            });
        });
        return services;
    }

    public static bool IsServiceOrWebhook(PathString path) =>
        path.StartsWithSegments("/api/v1") || path.StartsWithSegments("/webhooks");
}

/// <summary>
/// Refused calls that anyone on the internet can make (a missing token, a wrong webhook key or signature) aren't worth
/// an audit row each: a flood would bury the real entries. The first per kind and IP each minute is let through to be
/// recorded; the rest are only logged as warnings, also at most once per kind and IP a minute.
/// </summary>
public sealed class RepeatedFailureGate(TimeProvider clock, ILogger<RepeatedFailureGate> logger)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private const int MaxTracked = 10_000;

    private readonly ConcurrentDictionary<string, DateTime> _recorded = new();
    private readonly ConcurrentDictionary<string, DateTime> _warned = new();

    /// <summary>True for the first failure of this kind from this IP in the window (the caller writes its audit row).</summary>
    public bool ShouldAudit(string kind, string? ip) => FirstInWindow(_recorded, kind + "|" + (ip ?? "unknown"));

    /// <summary>Logs a warning for a failure that isn't audited, at most once per kind and IP a minute.</summary>
    public void Warn(string kind, string? ip, string what)
    {
        if (FirstInWindow(_warned, kind + "|" + (ip ?? "unknown")))
            logger.LogWarning("Refused {What} from {Ip} (repeats from this address are not written to the audit log for a minute).",
                what, ip ?? "unknown");
    }

    private bool FirstInWindow(ConcurrentDictionary<string, DateTime> seen, string key)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (seen.Count > MaxTracked)
            foreach (var (k, at) in seen)
                if (now - at >= Window) seen.TryRemove(k, out _);

        var first = false;
        seen.AddOrUpdate(key, _ => { first = true; return now; }, (_, at) =>
        {
            if (now - at < Window) return at;
            first = true;
            return now;
        });
        return first;
    }
}
