namespace Kavanii.BackOffice.Api.Infrastructure;

/// <summary>
/// Lets the database sleep when nobody is using the Back Office. Neon stops the database after 5 minutes without a
/// query, and is billed by the hour while it runs; jobs that poll every few seconds would keep it awake all day.
/// <para>
/// Any request counts as activity (<see cref="IdlePacingMiddleware"/>). While there was one in the last
/// <c>Jobs:IdleAfterMinutes</c> (default 10), background loops keep their normal pace. After that they all wait for
/// the same wall-clock tick, every <c>Jobs:IdleTickMinutes</c> (default 30, at least 6), so the database wakes once
/// per tick for all of them rather than at scattered times. The first request after a quiet spell wakes every loop
/// straight away. <c>Jobs:IdlePacing</c> = false keeps the normal pace always.
/// </para>
/// </summary>
public sealed class IdlePacer
{
    public const string Enabled = "Jobs:IdlePacing";
    public const string IdleAfterMinutes = "Jobs:IdleAfterMinutes";
    public const string IdleTickMinutes = "Jobs:IdleTickMinutes";

    private readonly TimeProvider _clock;
    private readonly bool _on;
    private readonly long _idleAfterTicks;
    private readonly long _tickTicks;
    private long _lastActive;
    private TaskCompletionSource _woken = NewWake();

    public IdlePacer(TimeProvider clock, IConfiguration configuration)
    {
        _clock = clock;
        _on = configuration.GetValue(Enabled, true);
        _idleAfterTicks = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue(IdleAfterMinutes, 10), 1, 24 * 60)).Ticks;
        _tickTicks = TimeSpan.FromMinutes(Math.Clamp(configuration.GetValue(IdleTickMinutes, 30), 6, 24 * 60)).Ticks;
        _lastActive = clock.GetUtcNow().UtcTicks; // starting up counts as activity
    }

    /// <summary>True when there has been no request for <c>Jobs:IdleAfterMinutes</c>.</summary>
    public bool IsIdle => _on && _clock.GetUtcNow().UtcTicks - Interlocked.Read(ref _lastActive) >= _idleAfterTicks;

    /// <summary>Records activity; after a quiet spell this also wakes every waiting loop.</summary>
    public void MarkActive()
    {
        if (!_on) return;
        var wasIdle = IsIdle;
        Interlocked.Exchange(ref _lastActive, _clock.GetUtcNow().UtcTicks);
        if (wasIdle) Interlocked.Exchange(ref _woken, NewWake()).TrySetResult();
    }

    /// <summary>Time from now to the next shared idle tick (UTC-aligned, so every loop picks the same moment).</summary>
    public TimeSpan UntilNextTick()
    {
        var now = _clock.GetUtcNow().UtcTicks;
        return TimeSpan.FromTicks((now / _tickTicks + 1) * _tickTicks - now);
    }

    /// <summary>
    /// Waits <paramref name="busyDelay"/> while the Back Office is in use; when idle, until the next shared tick or
    /// the next request, whichever comes first. <paramref name="wait"/> replaces the plain delay (for example a wait
    /// that a queue can also end early); it gets the time to wait and a token that ends it.
    /// </summary>
    public async Task WaitAsync(TimeSpan busyDelay, CancellationToken ct,
        Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        wait ??= (delay, token) => Task.Delay(delay, _clock, token);
        // Read the wake before checking IsIdle: a request in between then either shows as busy or completes this one.
        var woken = Volatile.Read(ref _woken).Task;
        if (!IsIdle)
        {
            await wait(busyDelay, ct);
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var waiting = wait(UntilNextTick(), stop.Token);
        await Task.WhenAny(waiting, woken);
        stop.Cancel();
        try { await waiting; }
        catch (OperationCanceledException) { }
        ct.ThrowIfCancellationRequested();
    }

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>Marks every request as activity for <see cref="IdlePacer"/>, except the health check.</summary>
public sealed class IdlePacingMiddleware(RequestDelegate next, IdlePacer pacer)
{
    public Task InvokeAsync(HttpContext context)
    {
        // Uptime monitors call /health; that alone shouldn't bring the background jobs back to full speed.
        if (!context.Request.Path.StartsWithSegments("/health")) pacer.MarkActive();
        return next(context);
    }
}
