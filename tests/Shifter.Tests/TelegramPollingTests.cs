using System.Diagnostics;
using System.Net;
using System.Text;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Telegram;

using Xunit;

namespace Shifter.Tests;

/// <summary>The loop that reads Telegram, with Telegram replaced by a script.</summary>
public class TelegramPollingTests
{
    private const string Token = "123456:SECRET-bot-token";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers getUpdates from a script, one entry per call; past its end it holds the call open the way a long poll with nothing new does.</summary>
    private sealed class Telegram(params Func<HttpResponseMessage>[] script) : HttpMessageHandler, IHttpClientFactory
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public List<(TimeSpan At, string Path)> Polls { get; } = [];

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
                Polls.Add((_clock.Elapsed, path));
            }

            if (call < script.Length) return script[call]();

            await Task.Delay(Timeout.Infinite, ct);

            throw new InvalidOperationException("unreachable");
        }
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

    private static TelegramBotService Bot(Telegram telegram, Journal log)
    {
        var clock = new AppClock();

        return new TelegramBotService(
            Options.Create(new TelegramOptions { BotToken = Token, BotName = "shifter_test_bot" }),
            telegram,
            new NoScopes(),
            log,
            new TelegramLinkCodes(clock),
            new TelegramLinkMisses(5, 20, clock),
            clock);
    }

    private static async Task RunAsync(TelegramBotService bot, TimeSpan time)
    {
        await bot.StartAsync(Ct);

        try
        {
            await Task.Delay(time, Ct);
        }
        finally
        {
            await bot.StopAsync(CancellationToken.None);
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
        var telegram = new Telegram(Enumerable.Repeat(Refused(code, description, parameters), 1000).ToArray());
        var log = new Journal();

        await RunAsync(Bot(telegram, log), TimeSpan.FromSeconds(1));

        Assert.InRange(telegram.Polls.Count, 1, 2);

        var line = Assert.Single(log.Lines, entry => entry.Text.Contains(code.ToString()));

        Assert.True(line.Level >= LogLevel.Warning);
        Assert.DoesNotContain(log.Lines, entry => entry.Text.Contains("SECRET"));
    }

    [Fact]
    public async Task A_429_is_asked_again_no_sooner_than_it_says_and_a_good_answer_ends_the_waiting()
    {
        var telegram = new Telegram(
            Refused(429, "Too Many Requests: retry after 6", """, "parameters": {"retry_after": 6}"""),
            Updates(),
            Updates());

        await RunAsync(Bot(telegram, new Journal()), TimeSpan.FromSeconds(7.5));

        Assert.True(telegram.Polls.Count >= 3, $"{telegram.Polls.Count} polls");

        // Six seconds as asked, which is longer than the first pause of the
        // loop's own; then straight on once Telegram answers.
        Assert.True(telegram.Polls[1].At - telegram.Polls[0].At >= TimeSpan.FromSeconds(6));
        Assert.True(telegram.Polls[2].At - telegram.Polls[1].At < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task An_update_the_bot_trips_over_is_answered_and_the_rest_of_the_batch_goes_on()
    {
        var telegram = new Telegram(Updates("""
            [
              {"update_id": 10, "message": {"chat": {"id": 501, "type": "private"}, "text": "сегодня"}},
              {"update_id": 11, "message": {"chat": {"id": 502, "type": "private"}, "text": "месяц"}}
            ]
            """));
        var log = new Journal();

        await RunAsync(Bot(telegram, log), TimeSpan.FromSeconds(1));

        // Both people are told something went wrong, rather than one of them
        // and then nobody for ten seconds.
        Assert.Equal(2, telegram.Sent.Count);
        Assert.Contains("\"chat_id\":501", telegram.Sent[0]);
        Assert.Contains("\"chat_id\":502", telegram.Sent[1]);
        Assert.All(telegram.Sent, sent => Assert.Contains("Что-то пошло не так", System.Text.RegularExpressions.Regex.Unescape(sent)));

        // And the next poll went out at once, past both of them.
        Assert.Equal(2, telegram.Polls.Count);
        Assert.Contains("offset=12", telegram.Polls[1].Path);
        Assert.True(telegram.Polls[1].At - telegram.Polls[0].At < TimeSpan.FromSeconds(1));
        Assert.Equal(2, log.Lines.Count(entry => entry.Level == LogLevel.Error));
    }
}
