using Microsoft.Extensions.Options;

using Shifter.Application.Common.Options;
using Shifter.Application.Features.Auth.Services;

using Xunit;

namespace Shifter.Tests;

/// <summary>The mark a device earns by signing in: good for its login, for a while, and only as signed.</summary>
public class TrustedDeviceTests
{
    private static TrustedDevice Device(Func<DateTimeOffset> now, string key = "unit-tests-key-thirty-two-chars!!!")
        => new(Options.Create(new TokenOptions { Key = key }), now);

    private const string Hash = "$2a$11$abcdefghijklmnopqrstuuABCDEFGHIJKLMNOPQRSTUVWXYZ01234";

    [Fact]
    public void A_mark_holds_for_its_own_login_exactly_and_its_own_password()
    {
        var device = Device(() => DateTimeOffset.UnixEpoch);
        var mark = device.Mint("Waiter", Hash);

        Assert.True(device.Verify(mark, "Waiter", Hash));

        // "waiter" is another account; a new password is a new start.
        Assert.False(device.Verify(mark, "waiter", Hash));
        Assert.False(device.Verify(mark, "cook", Hash));
        Assert.False(device.Verify(mark, "Waiter", Hash + "x"));
        Assert.False(device.Verify(mark, "Waiter", null));
    }

    [Fact]
    public void A_mark_runs_out()
    {
        var now = DateTimeOffset.UnixEpoch;
        var device = Device(() => now);
        var mark = device.Mint("waiter", Hash);

        now += TrustedDevice.Lifetime + TimeSpan.FromMinutes(1);

        Assert.False(device.Verify(mark, "waiter", Hash));
    }

    [Theory]
    [InlineData("")]
    [InlineData("no-dot")]
    [InlineData(".signature")]
    [InlineData("99999999999999999999.sig")]
    [InlineData("253402300800.sig")]
    [InlineData("-5.sig")]
    public void Anything_that_is_not_a_mark_is_no_mark(string mark)
    {
        Assert.False(Device(() => DateTimeOffset.UnixEpoch).Verify(mark, "waiter", Hash));
    }

    [Fact]
    public void A_mark_with_its_date_changed_or_signed_by_another_key_is_no_mark()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(10);
        var device = Device(() => now);
        var mark = device.Mint("waiter", Hash);
        var dot = mark.IndexOf('.');

        Assert.False(device.Verify($"{long.Parse(mark[..dot]) + 1}{mark[dot..]}", "waiter", Hash));
        Assert.False(Device(() => now, "another-key-of-thirty-two-chars!!!").Verify(mark, "waiter", Hash));
    }
}
