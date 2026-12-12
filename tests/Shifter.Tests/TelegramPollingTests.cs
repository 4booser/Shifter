using System.Net;
using System.Text;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Telegram;

using Xunit;

namespace Shifter.Tests;

/// <summary>The loop that reads Telegram, with Telegram replaced by a script and the clock by one the test turns.</summary>
/// <remarks>No test here waits on the machine's own seconds: the loop pauses on the app's clock, the test moves that
/// clock by hand, and every gap between two polls is read off it, so a busy machine cannot make a pause look short.</remarks>
public class TelegramPollingTests
{
    private const string Token = "123456:SECRET-bot-token";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers getUpdates from a script, one entry per call; past its end it holds the call open the way a long poll with nothing new does.</summary>
    private sealed class Telegram(FakeTimeProvider time, params Func<HttpResponseMessage>[] script)
        : HttpMessageHandler, IHttpClientFactory
    {
        private readonly DateTimeOffset _start = time.GetUtcNow();

        public List<(TimeSpan At, string Path)> Polls { get; } = [];

        public int PollCount
        {
            get
            {
                lock (Polls) return Polls.Count;
            }
        }

        public List<string> Sent { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;

            if (path.Contains("/sendMessage"))
            {
                var body = await request.Content!.ReadAsStringAsync(ct);

                lock (Sent) Sent.Add(body);

                return Json(HttpStatusCode.OK, """{"ok": true, "result": {}}""");
            }

            int call;

            lock (Polls)
            {
                call = Polls.Count;
                Polls.Add((time.GetUtcNow() - _start, path));
            }

            if (call < script.Length) return script[call]();

            await Task.Delay(Timeout.Infinite, ct);

            throw new InvalidOperationException("unreachable");
        }
    }

    private static bool Logged(Journal log, string text)
    {
        lock (log.Lines) return log.Lines.Any(line => line.Text.Contains(text));
    }

    private static int SentCount(Telegram telegram)
    {
        lock (telegram.Sent) return telegram.Sent.Count;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Func<HttpResponseMessage> Refused(int code, string description, string parameters = "")
        => () => Json(
            (HttpStatusCode)code,
            $$"""{"ok": false, "error_code": {{code}}, "description": "{{description}}"{{parameters}}}""");

    private static Func<HttpResponseMessage> Updates(string result = "[]")
        => () => Json(HttpStatusCode.OK, $$"""{"ok": true, "result": {{result}}}""");

    /// <summary>A database that is never there: anything that needs one fails.</summary>
    private sealed class NoScopes : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => throw new InvalidOperationException("no database here");
    }

    /// <summary>The bot is this process's; which process holds it is TelegramLeaseOverDatabaseTests' business.</summary>
    private sealed class Held : ITelegramLease
    {
        public Task<bool> HoldAsync(CancellationToken ct) => Task.FromResult(true);

        public ValueTask LetGoAsync() => ValueTask.CompletedTask;
    }

    /// <summary>The bot's place, in memory; how it is kept for the next process is TelegramAcrossProcessesOverDatabaseTests' business.</summary>
    private sealed class Kept : ITelegramPosition
    {
        private long _next;

        public Task<long> NextAsync(CancellationToken ct) => Task.FromResult(Interlocked.Read(ref _next));

        public Task<bool> TakeAsync(long updateId, CancellationToken ct)
        {
            lock (this)
            {
                if (updateId < _next) return Task.FromResult(false);

                _next = updateId + 1;

                return Task.FromResult(true);
            }
        }
    }

    private sealed class Journal : ILogger<TelegramBotService>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add((logLevel, formatter(state, exception) + " " + exception));
        }
    }

    private static TelegramBotService Bot(Telegram telegram, Journal log, FakeTimeProvider time)
    {
        var clock = new AppClock(time: time);

        return new TelegramBotService(
            Options.Create(new TelegramOptions { BotToken = Token, BotName = "shifter_test_bot" }),
            telegram,
            new NoScopes(),
            log,
            new TelegramLinkMisses(5, 20, clock),
            clock,
            new Held(),
            new Kept());
    }

    /// <summary>Runs the loop until <paramref name="done"/> says so, doing <paramref name="meanwhile"/> on every look.</summary>
    /// <remarks>The machine's time only bounds how long a broken loop is given before the test gives up on it; nothing
    /// asserted here is measured on it.</remarks>
    private static async Task RunAsync(TelegramBotService bot, Func<bool> done, Action? meanwhile = null)
    {
        await bot.StartAsync(Ct);

        try
        {
            await Until(done, meanwhile);
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
        }
    }

    private static async Task Until(Func<bool> done, Action? meanwhile = null)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);

        while (!done())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("The loop never got there.");

            meanwhile?.Invoke();

            await Task.Delay(5, Ct);
        }
    }

    [Theory]
    [InlineData(401, "Unauthorized", "")]
    [InlineData(404, "Not Found", "")]
    [InlineData(409, "Conflict: terminated by other getUpdates request", "")]
    [InlineData(429, "Too Many Requests: retry after 1", """, "parameters": {"retry_after": 1}""")]
    public async Task A_refusal_is_waited_out_and_written_down_without_the_token(int code, string description, string parameters)
    {
        // The same refusal however many times it is asked.
        var time = new FakeTimeProvider();
        var telegram = new Telegram(time, Enumerable.Repeat(Refused(code, description, parameters), 1000).ToArray());
        var log = new Journal();

        await RunAsync(Bot(telegram, log, time), () => Logged(log, code.ToString()));

        // A second can pass without a second poll: no pause after a refusal is
        // shorter than the loop's own first one.
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50, Ct);

        Assert.Equal(1, telegram.PollCount);

        var line = Assert.Single(log.Lines, entry => entry.Text.Contains(code.ToString()));

        Assert.True(line.Level >= LogLevel.Warning);
        Assert.DoesNotContain(log.Lines, entry => entry.Text.Contains("SECRET"));
    }

    [Fact]
    public async Task A_429_is_asked_again_no_sooner_than_it_says_and_a_good_answer_ends_the_waiting()
    {
        var time = new FakeTimeProvider();
        var telegram = new Telegram(
            time,
            Refused(429, "Too Many Requests: retry after 6", """, "parameters": {"retry_after": 6}"""),
            Updates(),
            Updates());

        var bot = Bot(telegram, new Journal(), time);

        await bot.StartAsync(Ct);

        try
        {
            // The clock is moved a second at a time until the loop asks again,
            // and then left alone, so the next poll can only come straight on.
            await Until(() => telegram.PollCount >= 1);
            await Until(() => telegram.PollCount >= 2, () => time.Advance(TimeSpan.FromSeconds(1)));
            await Until(() => telegram.PollCount >= 3);
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
        }

        // Six seconds as asked, which is longer than the first pause of the
        // loop's own; then straight on once Telegram answers. The second can
        // land between a look and the step of the clock that follows it, so
        // the third may carry that one step: never a pause of six.
        Assert.True(telegram.Polls[1].At - telegram.Polls[0].At >= TimeSpan.FromSeconds(6));
        Assert.True(telegram.Polls[2].At - telegram.Polls[1].At <= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task An_update_the_bot_trips_over_is_answered_and_the_rest_of_the_batch_goes_on()
    {
        var time = new FakeTimeProvider();
        var telegram = new Telegram(time, Updates("""
            [
              {"update_id": 10, "message": {"chat": {"id": 501, "type": "private"}, "text": "сегодня"}},
              {"update_id": 11, "message": {"chat": {"id": 502, "type": "private"}, "text": "месяц"}}
            ]
            """));
        var log = new Journal();

        await RunAsync(Bot(telegram, log, time), () => telegram.PollCount >= 2 && SentCount(telegram) >= 2);

        // Both people are told something went wrong, rather than one of them
        // and then nobody for ten seconds.
        Assert.Equal(2, telegram.Sent.Count);
        Assert.Contains("\"chat_id\":501", telegram.Sent[0]);
        Assert.Contains("\"chat_id\":502", telegram.Sent[1]);
        Assert.All(telegram.Sent, sent => Assert.Contains("Что-то пошло не так", System.Text.RegularExpressions.Regex.Unescape(sent)));

        // And the next poll went out at once, past both of them.
        Assert.Equal(2, telegram.Polls.Count);
        Assert.Contains("offset=12", telegram.Polls[1].Path);
        Assert.Equal(TimeSpan.Zero, telegram.Polls[1].At - telegram.Polls[0].At);
        Assert.Equal(2, log.Lines.Count(entry => entry.Level == LogLevel.Error));
    }
}
