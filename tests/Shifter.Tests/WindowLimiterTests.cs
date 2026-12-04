using System.Threading.RateLimiting;

using Shifter.Api.Extensions;

using Xunit;

namespace Shifter.Tests;

/// <summary>The window the stricter limits are counted in, with the clock in hand.</summary>
public class WindowLimiterTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static TimeSpan WaitNamedBy(RateLimitLease refusal)
    {
        Assert.False(refusal.IsAcquired);
        Assert.True(refusal.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan wait),
            "a refusal that does not say how long to wait leaves the client to guess");

        return wait;
    }

    [Fact]
    public void As_many_as_the_limit_pass_and_the_next_is_refused()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(3, Minute, clock);

        for (var i = 0; i < 3; i++) Assert.True(limiter.AttemptAcquire().IsAcquired);

        Assert.False(limiter.AttemptAcquire().IsAcquired);
    }

    [Fact]
    public void A_refusal_names_what_is_left_of_the_window_not_its_whole_length()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(2, Minute, clock);

        limiter.AttemptAcquire();
        limiter.AttemptAcquire();

        Assert.Equal(TimeSpan.FromSeconds(60), WaitNamedBy(limiter.AttemptAcquire()));

        clock.Pass(TimeSpan.FromSeconds(45));

        Assert.Equal(TimeSpan.FromSeconds(15), WaitNamedBy(limiter.AttemptAcquire()));
    }

    [Fact]
    public void Waiting_as_long_as_the_refusal_said_is_enough()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(1, Minute, clock);

        limiter.AttemptAcquire();
        clock.Pass(TimeSpan.FromSeconds(20));

        TimeSpan wait = WaitNamedBy(limiter.AttemptAcquire());

        clock.Pass(wait - TimeSpan.FromMilliseconds(1));
        Assert.False(limiter.AttemptAcquire().IsAcquired);

        clock.Pass(TimeSpan.FromMilliseconds(1));
        Assert.True(limiter.AttemptAcquire().IsAcquired);
    }

    [Fact]
    public void The_window_opens_at_the_first_request_rather_than_when_the_limiter_was_made()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(2, Minute, clock);

        // Made, then left alone for most of a minute.
        clock.Pass(TimeSpan.FromSeconds(50));

        limiter.AttemptAcquire();
        limiter.AttemptAcquire();

        // Twenty seconds on is past the minute since it was made, and well
        // inside the minute since anybody asked.
        clock.Pass(TimeSpan.FromSeconds(20));

        Assert.Equal(TimeSpan.FromSeconds(40), WaitNamedBy(limiter.AttemptAcquire()));
    }

    [Fact]
    public void A_new_window_starts_from_nothing()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(2, Minute, clock);

        limiter.AttemptAcquire();
        limiter.AttemptAcquire();
        limiter.AttemptAcquire();

        clock.Pass(Minute);

        Assert.True(limiter.AttemptAcquire().IsAcquired);
        Assert.True(limiter.AttemptAcquire().IsAcquired);
        Assert.False(limiter.AttemptAcquire().IsAcquired);
    }

    [Fact]
    public void Being_refused_does_not_push_the_end_of_the_window_away()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(1, Minute, clock);

        limiter.AttemptAcquire();

        // Somebody who keeps asking is told a shorter wait each time, not the
        // same one for ever.
        for (var second = 10; second <= 50; second += 10)
        {
            clock.Pass(TimeSpan.FromSeconds(10));

            Assert.Equal(TimeSpan.FromSeconds(60 - second), WaitNamedBy(limiter.AttemptAcquire()));
        }

        clock.Pass(TimeSpan.FromSeconds(10));

        Assert.True(limiter.AttemptAcquire().IsAcquired);
    }

    [Fact]
    public async Task Asking_patiently_gets_the_same_answer_at_once()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(1, Minute, clock);

        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.True((await limiter.AcquireAsync(1, ct)).IsAcquired);

        ValueTask<RateLimitLease> second = limiter.AcquireAsync(1, ct);

        Assert.True(second.IsCompleted, "nothing queues here: a request over the limit is answered, not held");
        Assert.Equal(Minute, WaitNamedBy(await second));
    }

    [Fact]
    public void Asking_whether_there_is_room_takes_none()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(1, Minute, clock);

        Assert.True(limiter.AttemptAcquire(0).IsAcquired);
        Assert.True(limiter.AttemptAcquire().IsAcquired);
        Assert.False(limiter.AttemptAcquire(0).IsAcquired);
    }

    /// <summary>The table of partitions drops a limiter that reports itself idle. One dropped while its window still ran would come back empty, which is the limit lifted for whoever waited a few seconds.</summary>
    [Fact]
    public void It_is_not_idle_while_its_window_runs_and_is_once_the_window_is_over()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(1, Minute, clock);

        limiter.AttemptAcquire();

        clock.Pass(TimeSpan.FromSeconds(59));
        Assert.Null(limiter.IdleDuration);

        clock.Pass(TimeSpan.FromSeconds(31));
        Assert.Equal(TimeSpan.FromSeconds(30), limiter.IdleDuration);
    }

    [Fact]
    public void What_it_reports_about_itself_adds_up()
    {
        var clock = new HandClock();
        var limiter = new WindowLimiter(2, Minute, clock);

        limiter.AttemptAcquire();
        limiter.AttemptAcquire();
        limiter.AttemptAcquire();

        RateLimiterStatistics during = limiter.GetStatistics()!;

        Assert.Equal(0, during.CurrentAvailablePermits);
        Assert.Equal(2, during.TotalSuccessfulLeases);
        Assert.Equal(1, during.TotalFailedLeases);

        clock.Pass(Minute);

        Assert.Equal(2, limiter.GetStatistics()!.CurrentAvailablePermits);
    }

    [Fact]
    public void A_limit_of_nothing_or_a_window_of_no_length_is_refused_when_it_is_made()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowLimiter(0, Minute));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WindowLimiter(1, TimeSpan.Zero));
    }
}

/// <summary>A clock that moves only when told to.</summary>
public sealed class HandClock : TimeProvider
{
    private long _ticks;
    private DateTimeOffset _now = new(2026, 12, 3, 9, 0, 0, TimeSpan.Zero);

    public HandClock()
    {
    }

    public HandClock(DateTimeOffset now) => _now = now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Pass(TimeSpan time)
    {
        _ticks += time.Ticks;
        _now += time;
    }
}
