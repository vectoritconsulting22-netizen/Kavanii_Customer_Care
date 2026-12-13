using Kavanii.BackOffice.Api.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace Kavanii.BackOffice.Tests;

/// <summary>Background loops slow to one shared tick when nobody is using the Back Office, so Neon can stop.</summary>
public sealed class IdlePacerTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    // 00:41 UTC: the next 30-minute tick is 01:00.
    private static readonly DateTimeOffset Start = new(2026, 12, 13, 0, 41, 0, TimeSpan.Zero);

    private static IdlePacer Pacer(Clock clock, params (string Key, string Value)[] settings) =>
        new(clock, new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build());

    [Fact]
    public async Task While_in_use_a_loop_waits_its_normal_time()
    {
        var clock = new Clock(Start);
        var pacer = Pacer(clock);
        TimeSpan? asked = null;

        await pacer.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None,
            (delay, _) => { asked = delay; return Task.CompletedTask; });

        Assert.False(pacer.IsIdle);
        Assert.Equal(TimeSpan.FromSeconds(10), asked);
    }

    [Fact]
    public async Task After_ten_quiet_minutes_every_loop_waits_for_the_same_half_hour_tick()
    {
        var clock = new Clock(Start);
        var pacer = Pacer(clock);
        clock.Now = Start.AddMinutes(10);
        TimeSpan? asked = null;

        await pacer.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None,
            (delay, _) => { asked = delay; return Task.CompletedTask; });

        Assert.True(pacer.IsIdle);
        Assert.Equal(TimeSpan.FromMinutes(9), asked); // 00:51 → 01:00
    }

    [Fact]
    public async Task A_request_after_a_quiet_spell_wakes_a_waiting_loop_at_once()
    {
        var clock = new Clock(Start);
        var pacer = Pacer(clock);
        clock.Now = Start.AddMinutes(15);
        var cancelled = false;
        var never = new TaskCompletionSource();

        var waiting = pacer.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None, (_, ct) =>
        {
            ct.Register(() => { cancelled = true; never.TrySetCanceled(ct); });
            return never.Task;
        });
        Assert.False(waiting.IsCompleted);

        pacer.MarkActive();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(cancelled); // the long wait was stopped, not left running
        Assert.False(pacer.IsIdle);
    }

    [Fact]
    public void The_tick_and_quiet_time_can_be_set_and_pacing_turned_off()
    {
        var clock = new Clock(Start);
        var tuned = Pacer(clock, (IdlePacer.IdleAfterMinutes, "2"), (IdlePacer.IdleTickMinutes, "10"));
        var off = Pacer(clock, (IdlePacer.Enabled, "false"));
        clock.Now = Start.AddMinutes(3);

        Assert.True(tuned.IsIdle);
        Assert.Equal(TimeSpan.FromMinutes(6), tuned.UntilNextTick()); // 00:44 → 00:50
        Assert.False(off.IsIdle);
    }

    [Fact]
    public async Task Requests_count_as_activity_but_the_health_check_does_not()
    {
        var clock = new Clock(Start);
        var pacer = Pacer(clock);
        var middleware = new IdlePacingMiddleware(_ => Task.CompletedTask, pacer);
        clock.Now = Start.AddMinutes(20);

        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Path = "/health" } });
        Assert.True(pacer.IsIdle);

        await middleware.InvokeAsync(new DefaultHttpContext { Request = { Path = "/api/support/presence" } });
        Assert.False(pacer.IsIdle);
    }
}
