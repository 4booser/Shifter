using Shifter.Application.Common.Time;
using Shifter.Application.Features.Telegram;

using Xunit;

namespace Shifter.Tests;

/// <summary>The count of wrong codes, and the bot's pauses. The codes themselves live in the database: TelegramLinkCodesOverDatabaseTests.</summary>
public class TelegramLinkCodesTests
{
    /// <summary>A clock a test moves by hand.</summary>
    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static readonly DateTime Noon = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void A_chat_closes_on_its_fifth_wrong_code_until_its_window_ends()
    {
        var hands = new Hands(Noon);
        var misses = new TelegramLinkMisses(5, 20, new AppClock(time: hands));

        for (var miss = 1; miss <= 4; miss++)
        {
            Assert.True(misses.Open(1));
            Assert.False(misses.Count(1).ChatClosed);
        }

        Assert.True(misses.Count(1).ChatClosed);
        Assert.False(misses.Open(1));

        // Another chat is not this one.
        Assert.True(misses.Open(2));

        hands.Now = Noon + TelegramLinkMisses.ChatWindow - TimeSpan.FromSeconds(1);
        Assert.False(misses.Open(1));

        hands.Now = Noon + TelegramLinkMisses.ChatWindow;
        Assert.True(misses.Open(1));
    }

    [Fact]
    public void Too_many_wrong_codes_across_chats_close_every_chat_until_the_minute_is_out()
    {
        var hands = new Hands(Noon);
        var misses = new TelegramLinkMisses(5, 20, new AppClock(time: hands));
        var closings = 0;

        // Twenty chats, one wrong code each: none of them is over its own limit.
        for (long chat = 1; chat <= 20; chat++)
        {
            if (misses.Count(chat).OverallClosed) closings++;
        }

        Assert.Equal(1, closings);
        Assert.False(misses.Open(21));
        Assert.False(misses.Open(1));

        hands.Now = Noon + TelegramLinkMisses.OverallWindow;

        Assert.True(misses.Open(21));
        Assert.True(misses.Open(1));
    }

    [Theory]
    // Nothing waited yet: the first pause, then doubling up to five minutes.
    [InlineData(null, null, 0, 5)]
    [InlineData(null, null, 5, 10)]
    [InlineData(500, null, 200, 300)]
    [InlineData(null, null, 300, 300)]
    // Telegram's own wait is kept to, however short the doubling would be.
    [InlineData(429, 42, 0, 42)]
    [InlineData(429, 3, 20, 40)]
    // Another poller on the token: at least half a minute.
    [InlineData(409, null, 0, 30)]
    // A token Telegram does not know: ten minutes.
    [InlineData(401, null, 0, 600)]
    [InlineData(404, null, 0, 600)]
    public void A_failed_poll_waits_before_the_next(int? code, int? retryAfter, int previousSeconds, int expectedSeconds)
        => Assert.Equal(
            TimeSpan.FromSeconds(expectedSeconds),
            TelegramBotService.PauseAfter(code, retryAfter, TimeSpan.FromSeconds(previousSeconds)));
}
