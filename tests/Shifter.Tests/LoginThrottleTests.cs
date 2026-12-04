using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Auth.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>The door itself, with the clock in hand.</summary>
public class LoginThrottleTests
{
    [Fact]
    public void The_door_survives_four_misses_and_shuts_on_the_fifth()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        for (var i = 0; i < 4; i++) throttle.RecordFailure("waiter");

        throttle.EnsureOpen("waiter");
        throttle.RecordFailure("waiter");

        var shut = Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("waiter"));

        Assert.True(shut.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public void The_lock_expires_on_its_own_and_the_count_starts_fresh()
    {
        var now = DateTimeOffset.UnixEpoch;
        var throttle = new LoginThrottle(() => now);

        for (var i = 0; i < 5; i++) throttle.RecordFailure("barista");
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("barista"));

        now += TimeSpan.FromMinutes(16);

        throttle.EnsureOpen("barista");

        // Four fresh misses after the sentence — still open: the old five
        // were served, not carried over.
        for (var i = 0; i < 4; i++) throttle.RecordFailure("barista");
        throttle.EnsureOpen("barista");
    }

    [Fact]
    public void Misses_older_than_the_window_stop_counting()
    {
        var now = DateTimeOffset.UnixEpoch;
        var throttle = new LoginThrottle(() => now);

        for (var i = 0; i < 3; i++) throttle.RecordFailure("cook");

        now += TimeSpan.FromMinutes(16);

        // A forgetful typist a shift later is not the same siege.
        for (var i = 0; i < 4; i++) throttle.RecordFailure("cook");

        throttle.EnsureOpen("cook");
    }

    [Fact]
    public void The_key_ignores_case_and_a_success_opens_the_door()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        for (var i = 0; i < 5; i++) throttle.RecordFailure("Chef");
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("chef"));

        throttle.Reset("CHEF");

        throttle.EnsureOpen("chef");
    }
}

/// <summary>Signing in with a password: counted per login and address, and per login from everywhere.</summary>
public class SignInDoorTests
{
    private const string Home = "198.51.100.7";

    private static void Miss(LoginThrottle throttle, string login, string address, int times = 1)
    {
        for (var i = 0; i < times; i++) throttle.RecordFailure(login, address);
    }

    [Fact]
    public void Five_misses_shut_the_login_to_that_address_and_to_no_other()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        Miss(throttle, "waiter", "203.0.113.1", LoginThrottle.Limit);

        var shut = Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("waiter", "203.0.113.1", trustedDevice: false));

        Assert.True(shut.RetryAfter > TimeSpan.Zero);

        // A mark from an earlier sign-in does not reopen a door a wrong
        // password shut on this address: that would be guessing with a mark.
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("waiter", "203.0.113.1", trustedDevice: true));

        throttle.EnsureOpen("waiter", Home, trustedDevice: false);

        // The key is the pair: the same address for another login is open.
        throttle.EnsureOpen("cook", "203.0.113.1", trustedDevice: false);
    }

    /// <summary>"Chef" and "chef" are two accounts to the database, so they are two to the door: one cannot clear, or earn trust for, the other.</summary>
    [Fact]
    public void The_login_is_counted_exactly_as_typed()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        Miss(throttle, "Chef", Home, LoginThrottle.Limit - 1);

        throttle.Succeeded("chef", Home);
        Miss(throttle, "Chef", Home);

        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("Chef", Home, trustedDevice: false));
        throttle.EnsureOpen("chef", Home, trustedDevice: false);

        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "Chef", $"203.0.113.{i + 1}");

        // Home is known for "chef", which says nothing about "Chef".
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("Chef", "192.0.2.9", trustedDevice: false));
        throttle.Succeeded("chef", "192.0.2.9");
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("Chef", "192.0.2.9", trustedDevice: false));
    }

    [Fact]
    public void Misses_from_many_addresses_keep_strangers_out_and_let_the_owner_in()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        throttle.Succeeded("barista", Home);

        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "barista", $"203.0.113.{i + 1}");

        // Not one address got as far as its own lock.
        throttle.EnsureOpen("barista", "203.0.113.1", trustedDevice: true);

        var stranger = Assert.Throws<TooManyAttemptsException>(
            () => throttle.EnsureOpen("barista", "192.0.2.50", trustedDevice: false));

        Assert.True(stranger.RetryAfter > TimeSpan.Zero);

        // The owner from the address they signed in from, and from anywhere
        // on a device that holds a mark.
        throttle.EnsureOpen("barista", Home, trustedDevice: false);
        throttle.EnsureOpen("barista", "192.0.2.50", trustedDevice: true);

        // And another login is none of this.
        throttle.EnsureOpen("host", "192.0.2.50", trustedDevice: false);
    }

    [Fact]
    public void Fewer_misses_than_the_shared_count_keep_nobody_out()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        for (var i = 0; i < LoginThrottle.SharedLimit - 1; i++) Miss(throttle, "runner", $"203.0.113.{i + 1}");

        throttle.EnsureOpen("runner", "192.0.2.50", trustedDevice: false);
    }

    [Fact]
    public void Both_counts_run_out_with_the_window()
    {
        var now = DateTimeOffset.UnixEpoch;
        var throttle = new LoginThrottle(() => now);

        Miss(throttle, "sommelier", Home, LoginThrottle.Limit);
        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "sommelier", $"203.0.113.{i + 1}");

        now += LoginThrottle.Window + TimeSpan.FromSeconds(1);

        throttle.EnsureOpen("sommelier", Home, trustedDevice: false);
        throttle.EnsureOpen("sommelier", "192.0.2.50", trustedDevice: false);
    }

    [Fact]
    public void A_success_clears_its_own_address_and_not_the_count_from_everywhere()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        Miss(throttle, "porter", Home, LoginThrottle.Limit - 1);
        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "porter", $"203.0.113.{i + 1}");

        throttle.Succeeded("porter", Home);

        Miss(throttle, "porter", Home, LoginThrottle.Limit - 1);
        throttle.EnsureOpen("porter", Home, trustedDevice: false);

        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("porter", "192.0.2.50", trustedDevice: false));
    }

    [Fact]
    public void A_release_opens_every_door_on_the_login()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        Miss(throttle, "manager", Home, LoginThrottle.Limit);
        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "manager", $"203.0.113.{i + 1}");
        Miss(throttle, "other", Home, LoginThrottle.Limit);

        throttle.Release("manager");

        throttle.EnsureOpen("manager", Home, trustedDevice: false);
        throttle.EnsureOpen("manager", "192.0.2.50", trustedDevice: false);

        // Only that login.
        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("other", Home, trustedDevice: false));
    }

    [Fact]
    public void A_new_password_forgets_the_addresses_the_old_one_was_typed_at()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        throttle.Succeeded("hostess", Home);
        throttle.Succeeded("busser", Home);

        throttle.ForgetAddresses("hostess");

        for (var i = 0; i < LoginThrottle.SharedLimit; i++)
        {
            Miss(throttle, "hostess", $"203.0.113.{i + 1}");
            Miss(throttle, "busser", $"203.0.113.{i + 1}");
        }

        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("hostess", Home, trustedDevice: false));
        throttle.EnsureOpen("busser", Home, trustedDevice: false);
    }

    [Fact]
    public void A_release_forgets_the_known_addresses_too()
    {
        var throttle = new LoginThrottle(() => DateTimeOffset.UnixEpoch);

        throttle.Succeeded("hostess", Home);
        throttle.Release("hostess");

        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "hostess", $"203.0.113.{i + 1}");

        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("hostess", Home, trustedDevice: false));
    }

    [Fact]
    public void A_known_address_is_forgotten_after_a_month()
    {
        var now = DateTimeOffset.UnixEpoch;
        var throttle = new LoginThrottle(() => now);

        throttle.Succeeded("bartender", Home);

        now += LoginThrottle.KnownFor + TimeSpan.FromMinutes(1);

        for (var i = 0; i < LoginThrottle.SharedLimit; i++) Miss(throttle, "bartender", $"203.0.113.{i + 1}");

        Assert.Throws<TooManyAttemptsException>(() => throttle.EnsureOpen("bartender", Home, trustedDevice: false));
    }
}
