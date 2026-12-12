using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Telegram;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The bot with more than one process behind it, or one that restarted: the
/// link codes used to live in the memory of the process that gave them out,
/// and every process polled Telegram for itself.
/// </summary>
[Collection("api")]
public sealed class TelegramAcrossProcessesOverDatabaseTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A clock a test moves by hand.</summary>
    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static readonly DateTime Noon = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Telegram for one process: counts that process's getUpdates and holds each open, the way a long poll with nothing new does.</summary>
    private sealed class Telegram : HttpMessageHandler, IHttpClientFactory
    {
        private int _polls;

        public int Polls => Volatile.Read(ref _polls);

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getUpdates"))
            {
                Interlocked.Increment(ref _polls);

                await Task.Delay(Timeout.Infinite, ct);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok": true, "result": []}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>Whatever one bot writes to its log.</summary>
    private sealed class Journal : ILogger<TelegramBotService>
    {
        private readonly List<string> _lines = [];

        public bool Says(string text)
        {
            lock (_lines) return _lines.Any(line => line.Contains(text));
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines) _lines.Add(formatter(state, exception));
        }
    }

    /// <summary>The application with a bot token; Telegram itself is never reached.</summary>
    private WebApplicationFactory<Program> Host()
        => api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Telegram:BotToken", "0:tests");
            builder.UseSetting("Telegram:BotName", "shifter_test_bot");
            builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(new Telegram()));
        });

    private async Task<int> PersonAsync(string who)
    {
        var (_, login) = await api.SignInAsync(who);

        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct);
    }

    /// <summary>Codes on a clock of the test's own, over the suite's database.</summary>
    private static async Task<T> CodesAsync<T>(IServiceProvider services, TimeProvider time, Func<TelegramLinkCodes, Task<T>> work)
    {
        using var scope = services.CreateScope();

        return await work(new TelegramLinkCodes(
            scope.ServiceProvider.GetRequiredService<ShifterDbContext>(), new AppClock(time: time)));
    }

    [Fact]
    public async Task A_pair_is_a_typed_code_and_a_long_link_code_for_the_same_account()
    {
        var hands = new Hands(Noon);
        int user = await PersonAsync("tgpair");

        var issued = await CodesAsync(api.Services, hands, codes => codes.IssueAsync(user, null, Ct));

        Assert.Equal(TelegramLinkCodes.CodeLength, issued.Code.Length);
        Assert.Contains(issued.Code, char.IsAsciiDigit);
        Assert.Equal(issued.Code, TelegramLinkCodes.LooksLikeCode(issued.Code));

        // At least 128 bits in the link: 22 characters of base64url, which
        // is what Telegram carries in a bot link.
        Assert.True(issued.Start.Length >= 22);
        Assert.Matches("^[A-Za-z0-9_-]+$", issued.Start);

        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code, Ct)));
        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code.ToLowerInvariant(), Ct)));
        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Start, Ct)));
        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Start + "x", Ct)));
        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Start[..^1], Ct)));

        // Only hashes are kept: a dump of the table binds nothing.
        using var scope = api.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().TelegramLinkCodes
            .AsNoTracking()
            .SingleAsync(code => code.UserId == user, Ct);

        Assert.DoesNotContain(issued.Code, row.CodeHash);
        Assert.NotEqual(issued.Start, row.StartHash);
    }

    [Fact]
    public async Task A_second_code_for_the_same_account_ends_the_first_and_another_account_s_is_its_own()
    {
        var hands = new Hands(Noon);
        int user = await PersonAsync("tgsecond");
        int other = await PersonAsync("tgother");

        var first = await CodesAsync(api.Services, hands, codes => codes.IssueAsync(user, null, Ct));
        var second = await CodesAsync(api.Services, hands, codes => codes.IssueAsync(user, null, Ct));
        var theirs = await CodesAsync(api.Services, hands, codes => codes.IssueAsync(other, null, Ct));

        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(first.Code, Ct)));
        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(first.Start, Ct)));
        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(second.Code, Ct)));
        Assert.Equal(other, await CodesAsync(api.Services, hands, codes => codes.FindAsync(theirs.Code, Ct)));
    }

    [Fact]
    public async Task A_code_lives_five_minutes_finding_it_spends_nothing_and_forgetting_the_account_drops_it()
    {
        var hands = new Hands(Noon);
        int user = await PersonAsync("tgfive");

        var issued = await CodesAsync(api.Services, hands, codes => codes.IssueAsync(user, null, Ct));

        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code, Ct)));
        Assert.Equal(user, await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code, Ct)));

        hands.Now = Noon.AddMinutes(5);

        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code, Ct)));

        hands.Now = Noon;
        await CodesAsync(api.Services, hands, async codes => { await codes.ForgetAsync(user, Ct); return 0; });

        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Code, Ct)));
        Assert.Null(await CodesAsync(api.Services, hands, codes => codes.FindAsync(issued.Start, Ct)));
    }

    [Fact]
    public async Task A_code_given_out_before_a_restart_binds_on_another_process_and_only_once()
    {
        string code;
        int user;

        // The account page asks one process for a code, and that process goes.
        await using (var before = Host())
        {
            var (client, login) = await api.SignInAsync("tgrestart", before);

            var issued = await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { }, Ct);

            Assert.True(issued.IsSuccessStatusCode, await issued.Content.ReadAsStringAsync(Ct));

            code = (await issued.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString()!;

            using var scope = before.Services.CreateScope();

            user = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
                .Where(row => row.Login == login)
                .Select(row => row.Id)
                .SingleAsync(Ct);
        }

        await using var after = Host();
        await using var beside = Host();

        long chat = 7_400_000_000L + user;

        var bound = await after.Services.GetRequiredService<TelegramBotService>().HandleAsync(chat, code, Ct);

        Assert.StartsWith("Готово", bound);

        // The same code to the process beside it, from another chat: spent.
        var again = await beside.Services.GetRequiredService<TelegramBotService>().HandleAsync(chat + 1, code, Ct);

        Assert.StartsWith("Код не подошёл", again);

        using var check = after.Services.CreateScope();
        var links = await check.ServiceProvider.GetRequiredService<ShifterDbContext>().TelegramLinks
            .AsNoTracking()
            .Where(link => link.UserId == user)
            .Select(link => link.ChatId)
            .ToArrayAsync(Ct);

        Assert.Equal([chat], links);
    }

    [Fact]
    public async Task Of_two_processes_with_one_bot_only_one_polls_and_the_other_takes_over_when_it_goes()
    {
        // A bot of this test's own, so that nothing else in the database
        // holds its lock.
        var options = Options.Create(new TelegramOptions { BotToken = $"0:lease-{Guid.NewGuid():N}", BotName = "shifter_test_bot" });
        var scopes = api.Services.GetRequiredService<IServiceScopeFactory>();

        (TelegramBotService Bot, Telegram Telegram, Journal Log, FakeTimeProvider Time) Process()
        {
            var time = new FakeTimeProvider();
            var clock = new AppClock(time: time);
            var telegram = new Telegram();
            var log = new Journal();

            var bot = new TelegramBotService(
                options, telegram, scopes, log, new TelegramLinkMisses(5, 20, clock), clock,
                new TelegramLease(scopes, options), new TelegramPositions(scopes, clock, options));

            return (bot, telegram, log, time);
        }

        var first = Process();
        var second = Process();

        await first.Bot.StartAsync(Ct);

        try
        {
            await Until(() => first.Telegram.Polls > 0);

            await second.Bot.StartAsync(Ct);

            try
            {
                await Until(() => second.Log.Says("stands by"));

                // However long the second one waits, it does not poll while
                // the first is there.
                for (var look = 0; look < 3; look += 1)
                {
                    second.Time.Advance(TelegramBotService.StandbyPause);
                    await Task.Delay(100, Ct);
                }

                Assert.Equal(0, second.Telegram.Polls);
                Assert.Equal(1, first.Telegram.Polls);

                // The first goes, as a process does in a deploy.
                await first.Bot.StopAsync(CancellationToken.None);

                await Until(() => second.Telegram.Polls > 0, () => second.Time.Advance(TelegramBotService.StandbyPause));

                Assert.True(second.Log.Says("read by this process now"));
            }
            finally
            {
                await second.Bot.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            await first.Bot.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>
    /// Telegram for one process, as it stands when the process before did not
    /// get to ask for one past an update: that update is handed out to any
    /// poll that does not ask past it. Every other poll is held open.
    /// </summary>
    private sealed class Unconfirmed(long updateId, long chat) : HttpMessageHandler, IHttpClientFactory
    {
        private readonly List<string> _polls = [];
        private int _sent;

        public int Sent => Volatile.Read(ref _sent);

        public string[] Polls
        {
            get
            {
                lock (_polls) return [.. _polls];
            }
        }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;

            if (uri.AbsolutePath.EndsWith("/sendMessage"))
            {
                Interlocked.Increment(ref _sent);

                return Ok("""{"ok": true, "result": {}}""");
            }

            lock (_polls) _polls.Add(uri.Query);

            var offset = long.Parse(System.Web.HttpUtility.ParseQueryString(uri.Query)["offset"] ?? "0");

            if (offset <= updateId)
                return Ok($$$"""{"ok": true, "result": [{"update_id": {{{updateId}}}, "message": {"chat": {"id": {{{chat}}}, "type": "private"}, "text": "сегодня"}}]}""");

            await Task.Delay(Timeout.Infinite, ct);

            throw new InvalidOperationException("unreachable");
        }

        private static HttpResponseMessage Ok(string body)
            => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task An_update_answered_before_a_restart_is_not_answered_again_by_the_process_after_it()
    {
        var options = Options.Create(new TelegramOptions { BotToken = $"0:place-{Guid.NewGuid():N}", BotName = "shifter_test_bot" });
        var scopes = api.Services.GetRequiredService<IServiceScopeFactory>();
        const long update = 8_100;
        const long chat = 8_100_000_001;

        (TelegramBotService Bot, Unconfirmed Telegram) Process()
        {
            var clock = new AppClock(time: new Hands(Noon));
            var telegram = new Unconfirmed(update, chat);

            return (
                new TelegramBotService(
                    options, telegram, scopes, new Journal(), new TelegramLinkMisses(5, 20, clock), clock,
                    new TelegramLease(scopes, options), new TelegramPositions(scopes, clock, options)),
                telegram);
        }

        // The first process answers the message, asks for what comes after
        // it, and goes before Telegram has heard that the message was read.
        var before = Process();

        await before.Bot.StartAsync(Ct);

        try
        {
            await Until(() => before.Telegram.Polls.Length >= 2);
        }
        finally
        {
            await before.Bot.StopAsync(CancellationToken.None);
        }

        Assert.Equal(1, before.Telegram.Sent);
        Assert.Contains($"offset={update + 1}", before.Telegram.Polls[1]);

        // The next process, on the same Telegram, asks from past it and
        // answers nothing.
        var after = Process();

        await after.Bot.StartAsync(Ct);

        try
        {
            await Until(() => after.Telegram.Polls.Length >= 1);
            await Task.Delay(200, Ct);
        }
        finally
        {
            await after.Bot.StopAsync(CancellationToken.None);
        }

        Assert.Equal([$"?timeout=25&offset={update + 1}"], after.Telegram.Polls);
        Assert.Equal(0, after.Telegram.Sent);
    }

    [Fact]
    public async Task Of_two_processes_handed_the_same_update_one_takes_it()
    {
        var options = Options.Create(new TelegramOptions { BotToken = $"0:take-{Guid.NewGuid():N}", BotName = "shifter_test_bot" });
        var scopes = api.Services.GetRequiredService<IServiceScopeFactory>();
        var clock = new AppClock(time: new Hands(Noon));

        var one = new TelegramPositions(scopes, clock, options);
        var two = new TelegramPositions(scopes, clock, options);

        Assert.Equal(0, await one.NextAsync(Ct));

        var taken = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => (i % 2 == 0 ? one : two).TakeAsync(40, Ct)));

        Assert.Equal(1, taken.Count(took => took));
        Assert.Equal(41, await two.NextAsync(Ct));

        // An earlier one is behind the place, a later one ahead of it.
        Assert.False(await two.TakeAsync(39, Ct));
        Assert.True(await one.TakeAsync(42, Ct));
        Assert.Equal(43, await two.NextAsync(Ct));

        // Another bot in the same database keeps a place of its own.
        var other = new TelegramPositions(
            scopes, clock, Options.Create(new TelegramOptions { BotToken = $"0:take-{Guid.NewGuid():N}", BotName = "shifter_test_bot" }));

        Assert.Equal(0, await other.NextAsync(Ct));
        Assert.True(await other.TakeAsync(5, Ct));
    }

    [Fact]
    public async Task A_place_untouched_for_days_is_let_go_so_numbering_started_anew_is_read()
    {
        var options = Options.Create(new TelegramOptions { BotToken = $"0:stale-{Guid.NewGuid():N}", BotName = "shifter_test_bot" });
        var scopes = api.Services.GetRequiredService<IServiceScopeFactory>();
        var hands = new Hands(Noon);
        var positions = new TelegramPositions(scopes, new AppClock(time: hands), options);

        Assert.True(await positions.TakeAsync(900, Ct));

        hands.Now = Noon + TelegramPositions.Remembered - TimeSpan.FromMinutes(1);

        Assert.Equal(901, await positions.NextAsync(Ct));
        Assert.False(await positions.TakeAsync(12, Ct));

        // Telegram may number updates from somewhere else after a quiet
        // week; a place kept past that would have every new one skipped.
        hands.Now = Noon + TelegramPositions.Remembered;

        Assert.Equal(0, await positions.NextAsync(Ct));
        Assert.True(await positions.TakeAsync(12, Ct));
        Assert.Equal(13, await positions.NextAsync(Ct));
    }

    /// <summary>Waits for <paramref name="done"/>, doing <paramref name="meanwhile"/> on every look; the machine's time only bounds how long a broken loop is given.</summary>
    private static async Task Until(Func<bool> done, Action? meanwhile = null)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(30);

        while (!done())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException("The bot never got there.");

            meanwhile?.Invoke();

            await Task.Delay(20, Ct);
        }
    }
}
