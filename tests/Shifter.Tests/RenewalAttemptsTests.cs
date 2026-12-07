using Microsoft.Extensions.Time.Testing;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Auth.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>The attempt that spent a refresh token is known for an hour, and only by its own name.</summary>
public class RenewalAttemptsTests
{
    private static (RenewalAttempts Attempts, FakeTimeProvider Time) Fresh()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero));

        return (new RenewalAttempts(new AppClock(time: time)), time);
    }

    [Fact]
    public void Knows_the_attempt_that_spent_a_token_and_no_other()
    {
        var (attempts, _) = Fresh();

        attempts.Spent("hash-1", "attempt-1");

        Assert.True(attempts.SpentBy("hash-1", "attempt-1"));
        Assert.False(attempts.SpentBy("hash-1", "attempt-2"));
        Assert.False(attempts.SpentBy("hash-1", null));
        Assert.False(attempts.SpentBy("hash-2", "attempt-1"));
    }

    [Fact]
    public void Forgets_it_an_hour_on_and_sweeps_it_out()
    {
        var (attempts, time) = Fresh();

        attempts.Spent("hash-1", "attempt-1");
        time.Advance(RenewalAttempts.KeptFor - TimeSpan.FromSeconds(1));

        Assert.True(attempts.SpentBy("hash-1", "attempt-1"));

        time.Advance(TimeSpan.FromSeconds(1));

        Assert.False(attempts.SpentBy("hash-1", "attempt-1"));

        // Swept on the next write, and a token spent again is known afresh.
        attempts.Spent("hash-1", "attempt-3");

        Assert.True(attempts.SpentBy("hash-1", "attempt-3"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("4f1c2b7e-8a65-4d3a-9f1e-0c2b7e8a654d", "4f1c2b7e-8a65-4d3a-9f1e-0c2b7e8a654d")]
    public void Takes_an_attempt_at_its_word_only_where_it_is_one(string? named, string? taken)
        => Assert.Equal(taken, RenewalAttempts.Named(named));

    [Fact]
    public void Takes_no_attempt_longer_than_any_this_app_makes()
        => Assert.Null(RenewalAttempts.Named(new string('a', RenewalAttempts.LongestAttempt + 1)));
}
