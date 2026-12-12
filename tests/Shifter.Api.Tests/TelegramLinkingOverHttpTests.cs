using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Telegram;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Binding a chat to an account, what takes it back, and the shifts a bound chat clocks.</summary>
[Collection("api")]
public sealed class TelegramLinkingOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A clock a test moves by hand.</summary>
    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>Telegram as far as a host with a bot token needs one: getUpdates waits and brings nothing, and nothing leaves the machine.</summary>
    private sealed class QuietTelegram : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/getUpdates")) await Task.Delay(TimeSpan.FromSeconds(20), ct);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ok": true, "result": []}""", Encoding.UTF8, "application/json"),
            };
        }
    }

    /// <summary>Whatever the bot writes to its log.</summary>
    private sealed class Journal : ILogger<TelegramBotService>
    {
        public List<(LogLevel Level, string Text)> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add((logLevel, formatter(state, exception)));
        }
    }

    /// <summary>The application with a bot token, a clock the test holds, and Telegram replaced by <see cref="QuietTelegram"/>.</summary>
    private WebApplicationFactory<Program> Host(Hands hands, Journal? journal = null, bool shipped = false)
    {
        void Configure(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            builder.UseSetting("Telegram:BotToken", "0:tests");
            builder.UseSetting("Telegram:BotName", "shifter_test_bot");

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new AppClock(time: hands));
                services.AddSingleton<IHttpClientFactory>(new QuietTelegram());

                if (journal is not null) services.AddSingleton<ILogger<TelegramBotService>>(journal);
            });
        }

        return shipped ? api.WithShippedLimits(Configure) : api.WithWebHostBuilder(Configure);
    }

    private static TelegramBotService Bot(WebApplicationFactory<Program> host)
        => host.Services.GetRequiredService<TelegramBotService>();

    private static async Task<T> WithDbAsync<T>(WebApplicationFactory<Program> host, Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private static Task<int> UserIdAsync(WebApplicationFactory<Program> host, string login)
        => WithDbAsync(host, db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct));

    private static Task<TelegramLink[]> LinksAsync(WebApplicationFactory<Program> host, int user)
        => WithDbAsync(host, db => db.TelegramLinks.AsNoTracking().Where(link => link.UserId == user).ToArrayAsync(Ct));

    private static Task<TelegramLink?> ChatAsync(WebApplicationFactory<Program> host, long chat)
        => WithDbAsync(host, db => db.TelegramLinks.AsNoTracking().FirstOrDefaultAsync(link => link.ChatId == chat, Ct));

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<(string Code, string Start)> LinkCodeAsync(HttpClient client)
    {
        var issued = await Read(await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { }, Ct));

        return (issued.GetProperty("code").GetString()!, issued.GetProperty("start").GetString()!);
    }

    private static async Task<int> TemplateAsync(HttpClient client, string name, string start = "11:00", string end = "22:00")
    {
        var made = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name,
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = start,
            end_time = end,
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = false,
        }, Ct));

        return made.GetProperty("id").GetInt32();
    }

    private static async Task<JsonElement> PlanAsync(HttpClient client, DateOnly date, int shiftId)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date:yyyy-MM-dd}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shiftId,
                    worked = false,
                    needs_cover = false,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                },
            },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }, Ct));

    private static async Task<JsonElement[]> DaysAsync(HttpClient client, DateOnly from, DateOnly to)
        => (await Read(await client.GetAsync($"/shifter/v1/days?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}", Ct)))
            .GetProperty("days").EnumerateArray().ToArray();

    // Telegram numbers a chat with one person above zero.
    private static long Chat(int user, int which = 0) => 7_400_000_000L + user * 10L + which;

    private static readonly DateTime Noon = new(2031, 1, 14, 10, 0, 0, DateTimeKind.Utc);

    // ==== Codes ====

    [Fact]
    public async Task A_code_asked_for_in_Ukrainian_binds_a_chat_that_answers_in_Ukrainian()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tguk", host);
        var user = await UserIdAsync(host, login);

        var issued = await Read(await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { language = "uk" }, Ct));

        Assert.StartsWith("Готово — цей чат", await Bot(host).HandleAsync(Chat(user), issued.GetProperty("code").GetString()!, Ct));
        Assert.Equal("uk", Assert.Single(await LinksAsync(host, user)).Language);

        Assert.Equal("Сьогодні (14.01) — вихідний.", await Bot(host).HandleAsync(Chat(user), "сьогодні", Ct));
        Assert.StartsWith("Розумію: сьогодні", await Bot(host).HandleAsync(Chat(user), "довідка", Ct));

        // And the person can change it, after which the bot speaks as before.
        Assert.Equal("Буду отвечать по-русски.", await Bot(host).HandleAsync(Chat(user), "/lang ru", Ct));
        Assert.Equal("ru", Assert.Single(await LinksAsync(host, user)).Language);
        Assert.Equal("Сегодня (14.01) — выходной.", await Bot(host).HandleAsync(Chat(user), "сегодня", Ct));
        Assert.StartsWith("Отвечаю по-русски", await Bot(host).HandleAsync(Chat(user), "/lang de", Ct));
    }

    [Fact]
    public async Task Where_the_page_names_no_language_the_sender_s_Telegram_does_and_else_the_bot_speaks_Russian()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tgfrom", host);
        var user = await UserIdAsync(host, login);
        var (other, otherLogin) = await api.SignInAsync("tgplain", host);
        var plain = await UserIdAsync(host, otherLogin);

        var (code, _) = await LinkCodeAsync(client);

        // Not linked yet: the only thing to go by is what Telegram says.
        Assert.StartsWith("Цей чат не прив’язаний", await Bot(host).HandleAsync(Chat(user), "сьогодні", Ct, "uk"));

        Assert.StartsWith("Готово — цей чат", await Bot(host).HandleAsync(Chat(user), code, Ct, "uk-UA"));
        Assert.Equal("uk", Assert.Single(await LinksAsync(host, user)).Language);

        var (plainCode, _) = await LinkCodeAsync(other);

        Assert.StartsWith("Готово — этот чат", await Bot(host).HandleAsync(Chat(plain), plainCode, Ct, "pl"));
        Assert.Equal("ru", Assert.Single(await LinksAsync(host, plain)).Language);
    }

    [Fact]
    public async Task The_page_gets_a_short_code_and_a_long_bot_link_code_and_a_new_pair_ends_the_old_one()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tgpair", host);
        var user = await UserIdAsync(host, login);

        var first = await LinkCodeAsync(client);
        var second = await LinkCodeAsync(client);

        Assert.Equal(TelegramLinkCodes.CodeLength, second.Code.Length);
        Assert.Matches("^[A-Za-z0-9_-]{22,64}$", second.Start);

        // The first pair is gone from the moment the second was asked for.
        Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(Chat(user), first.Code, Ct));
        Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(Chat(user), $"/start {first.Start}", Ct));
        Assert.Empty(await LinksAsync(host, user));

        // The bot link is how the page sends people, and it binds.
        Assert.StartsWith("Готово", await Bot(host).HandleAsync(Chat(user), $"/start {second.Start}", Ct));
        Assert.Equal(Chat(user), Assert.Single(await LinksAsync(host, user)).ChatId);

        // And once bound, the pair is spent.
        Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(Chat(user, 1), second.Code, Ct));
    }

    [Fact]
    public async Task After_five_wrong_codes_a_chat_is_not_answered_about_codes_until_its_window_ends()
    {
        var hands = new Hands(Noon);
        await using var host = Host(hands);
        var (client, login) = await api.SignInAsync("tgguess", host);
        var user = await UserIdAsync(host, login);
        var chat = Chat(user);
        var (code, _) = await LinkCodeAsync(client);

        for (var miss = 1; miss <= 4; miss++)
            Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(chat, $"ZZZZ{miss + 1}222", Ct));

        Assert.Contains("15 минут", await Bot(host).HandleAsync(chat, "ZZZZ7222", Ct));

        // The right code from the same chat is not even looked at.
        Assert.Null(await Bot(host).HandleAsync(chat, code, Ct));
        Assert.Empty(await LinksAsync(host, user));

        hands.Now = Noon.AddMinutes(14);
        Assert.Null(await Bot(host).HandleAsync(chat, code, Ct));

        // It was not spent by being refused, and once the window is over the
        // chat is answered again. A code lives five minutes, so a new one.
        hands.Now = Noon.AddMinutes(15);
        (code, _) = await LinkCodeAsync(client);

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(chat, code, Ct));
    }

    [Fact]
    public async Task Too_many_wrong_codes_across_chats_stop_every_chat_for_the_minute_and_say_so_in_the_log()
    {
        var hands = new Hands(Noon);
        var journal = new Journal();
        await using var host = Host(hands, journal);
        var (client, login) = await api.SignInAsync("tgflood", host);
        var user = await UserIdAsync(host, login);
        var (code, _) = await LinkCodeAsync(client);

        // Twenty chats, one wrong code each: none of them over its own limit.
        for (var chat = 1; chat <= 20; chat++)
            Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(8_000_000_000L + chat, "QQQQ2222", Ct));

        Assert.Contains(journal.Lines, line => line.Level == LogLevel.Warning && line.Text.Contains("too many wrong ones"));

        // Now a chat that never sent anything, with the right code, is not answered.
        Assert.Null(await Bot(host).HandleAsync(Chat(user), code, Ct));
        Assert.Empty(await LinksAsync(host, user));

        hands.Now = Noon.AddMinutes(1);

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(Chat(user), code, Ct));
    }

    [Fact]
    public async Task Codes_for_the_bot_are_ten_an_hour_for_an_account()
    {
        await using var host = Host(new Hands(Noon), shipped: true);
        var (client, _) = await api.SignInAsync("tgcodes", host, Api.SomeAddress());

        for (var issue = 1; issue <= 10; issue++)
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { }, Ct)).StatusCode);

        var refused = await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { }, Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
    }

    [Fact]
    public async Task A_code_asked_for_by_an_account_removed_before_it_is_written_is_refused_as_an_account_gone()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tggone", host);
        var user = await UserIdAsync(host, login);

        HttpResponseMessage answer;

        await using (await AccountGoneMidWriteOverHttpTests.GoesAsItWritesAsync(host, "TelegramLinkCodes", user))
        {
            answer = await client.PostAsJsonAsync("/shifter/v1/telegram/link-code", new { }, Ct);
        }

        var body = await answer.Content.ReadAsStringAsync(Ct);

        Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{(int)answer.StatusCode} {body}");
        Assert.Equal("auth.no_account", JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    // ==== Which chat ====

    [Fact]
    public async Task The_account_page_is_told_which_chat_is_bound_and_since_when()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tgname", host);
        var user = await UserIdAsync(host, login);

        var before = await Read(await client.GetAsync("/shifter/v1/telegram", Ct));

        Assert.False(before.GetProperty("linked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("chat").ValueKind);
        Assert.Equal("shifter_test_bot", before.GetProperty("bot").GetString());

        var (code, _) = await LinkCodeAsync(client);
        var answer = await Bot(host).AnswerAsync(Chat(user), code, "@olya_bar", Ct);

        Assert.StartsWith("Готово", answer.Reply);

        var after = await Read(await client.GetAsync("/shifter/v1/telegram", Ct));

        Assert.True(after.GetProperty("linked").GetBoolean());
        Assert.Equal("@olya_bar", after.GetProperty("chat").GetString());
        Assert.Equal(Noon, after.GetProperty("linked_at").GetDateTime().ToUniversalTime());
    }

    [Fact]
    public async Task A_code_from_a_second_chat_moves_the_account_there_and_tells_the_first()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tgmove", host);
        var user = await UserIdAsync(host, login);
        var (old, fresh) = (Chat(user, 1), Chat(user, 2));

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(old, (await LinkCodeAsync(client)).Code, Ct));

        var answer = await Bot(host).AnswerAsync(fresh, (await LinkCodeAsync(client)).Code, "Новый телефон", Ct);

        Assert.StartsWith("Готово", answer.Reply);

        var told = Assert.Single(answer.Elsewhere);

        Assert.Equal(old, told.ChatId);
        Assert.Contains("отвязан", told.Text);

        var link = Assert.Single(await LinksAsync(host, user));

        Assert.Equal(fresh, link.ChatId);
        Assert.Equal("Новый телефон", link.ChatName);
        Assert.StartsWith("Этот чат не привязан", await Bot(host).HandleAsync(old, "сегодня", Ct));
    }

    [Fact]
    public async Task A_chat_bound_to_one_account_takes_the_code_of_another_that_has_a_chat_of_its_own()
    {
        await using var host = Host(new Hands(Noon));
        var (first, firstLogin) = await api.SignInAsync("tgx", host);
        var (second, secondLogin) = await api.SignInAsync("tgy", host);
        var x = await UserIdAsync(host, firstLogin);
        var y = await UserIdAsync(host, secondLogin);
        var (a, b) = (Chat(x), Chat(y));

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(a, (await LinkCodeAsync(first)).Code, Ct));
        Assert.StartsWith("Готово", await Bot(host).HandleAsync(b, (await LinkCodeAsync(second)).Code, Ct));

        await TemplateAsync(first, "Вечер");
        Assert.StartsWith("Засёк", await Bot(host).HandleAsync(a, "начал", Ct));

        var answer = await Bot(host).AnswerAsync(a, (await LinkCodeAsync(second)).Code, null, Ct);

        Assert.StartsWith("Готово", answer.Reply);
        Assert.Equal(b, Assert.Single(answer.Elsewhere).ChatId);

        var link = Assert.Single(await LinksAsync(host, y));

        Assert.Equal(a, link.ChatId);
        Assert.Null(link.ClockInAtUtc);
        Assert.Empty(await LinksAsync(host, x));
    }

    // ==== What takes it back ====

    public static TheoryData<string> Endings => ["password", "everywhere", "reset", "replay"];

    [Theory]
    [MemberData(nameof(Endings))]
    public async Task Whatever_ends_every_session_unbinds_the_chat_and_drops_the_code_not_yet_used(string ending)
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync($"tgend{ending[..3]}", host);
        var user = await UserIdAsync(host, login);
        var chat = Chat(user);

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(chat, (await LinkCodeAsync(client)).Code, Ct));

        var waiting = await LinkCodeAsync(client);

        switch (ending)
        {
            case "password":
                Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
                    "/shifter/v1/account/password",
                    new { current_password = "Integration1@x", new_password = "Another1@pass" },
                    Ct)).StatusCode);
                break;

            case "everywhere":
                Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/shifter/v1/auth/logout/all", new { }, Ct)).StatusCode);
                break;

            case "replay":
            {
                // A refresh token presented again after it was renewed: it
                // leaked, and every session of the account ends.
                var pair = await Sessions.EnterAsync(host, login);

                Assert.Equal(HttpStatusCode.OK, (await host.RefreshAsync(pair.Refresh)).StatusCode);

                using (var scope = host.Services.CreateScope())
                {
                    await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Tokens
                        .Where(row => row.UserId == user && row.RevokedAt != null)
                        .ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedAt, row => row.RevokedAt!.Value.AddMinutes(-1)), Ct);
                }

                Assert.Equal(HttpStatusCode.Unauthorized, (await host.RefreshAsync(pair.Refresh)).StatusCode);
                break;
            }

            case "reset":
            {
                var email = $"{login}@example.test";

                Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct)).StatusCode);

                var asked = await Read(await host.CreateClient().PostAsJsonAsync("/shifter/v1/auth/password/forgot", new { email }, Ct));
                var token = asked.GetProperty("dev_token").GetString();

                Assert.Equal(HttpStatusCode.NoContent, (await host.CreateClient().PostAsJsonAsync(
                    "/shifter/v1/auth/password/reset", new { token, password = "Another1@pass" }, Ct)).StatusCode);
                break;
            }
        }

        Assert.Empty(await LinksAsync(host, user));
        Assert.StartsWith("Этот чат не привязан", await Bot(host).HandleAsync(chat, "сегодня", Ct));
        Assert.StartsWith("Код не подошёл или истёк", await Bot(host).HandleAsync(Chat(user, 1), waiting.Code, Ct));
        Assert.StartsWith("Код не подошёл или истёк", await Bot(host).HandleAsync(Chat(user, 1), $"/start {waiting.Start}", Ct));
    }

    [Fact]
    public async Task Signing_out_everywhere_while_a_chat_is_being_bound_takes_that_chat_too()
    {
        var breaker = new Breaker();
        await using var host = breaker.On(Host(new Hands(Noon)));
        var (client, login) = await api.SignInAsync("tgrace", host);
        var user = await UserIdAsync(host, login);
        var (code, _) = await LinkCodeAsync(client);

        Task<HttpResponseMessage>? everywhere = null;

        // The bot has looked at the code a last time and is about to write
        // the chat. Signing out everywhere here used to find the code still
        // good and no chat yet, drop the one and delete none of the other, and
        // the chat was bound after the person had ended every session.
        breaker.BeforeCommitOf("INSERT INTO \"TelegramLinks\"", async () =>
        {
            Task held = breaker.Sent("FOR NO KEY UPDATE");

            everywhere = client.PostAsJsonAsync("/shifter/v1/auth/logout/all", new { }, Ct);

            // Either it finishes, or it reaches the account's row and waits
            // there for the binding to end.
            await Task.WhenAny(everywhere, held);
            await Task.WhenAny(everywhere, Task.Delay(TimeSpan.FromMilliseconds(300), Ct));
        });

        var answer = await Bot(host).HandleAsync(Chat(user), code, Ct) ?? "";

        // Bound and then taken away, or taken away before the greeting: the
        // bot says one or the other, and the chat is not left bound.
        Assert.True(
            answer.StartsWith("Готово", StringComparison.Ordinal) || answer.StartsWith("Код не подошёл", StringComparison.Ordinal),
            answer);

        Assert.NotNull(everywhere);
        Assert.Equal(HttpStatusCode.OK, (await everywhere).StatusCode);
        Assert.Empty(await LinksAsync(host, user));
    }

    [Fact]
    public async Task A_code_not_yet_sent_goes_with_a_deleted_account()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tggone", host);
        var user = await UserIdAsync(host, login);
        var waiting = await LinkCodeAsync(client);

        var deleted = await client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
        {
            Content = JsonContent.Create(new { password = "Integration1@x", confirm_login = login }),
        }, Ct);

        Assert.True(deleted.IsSuccessStatusCode, $"{(int)deleted.StatusCode}");
        Assert.StartsWith("Код не подошёл", await Bot(host).HandleAsync(Chat(user), waiting.Code, Ct));
        Assert.Empty(await LinksAsync(host, user));
    }

    // ==== The chat's clock ====

    [Fact]
    public async Task A_new_chat_speaks_the_zone_of_the_newest_phone_and_files_a_night_start_on_its_own_day()
    {
        // 23:30 in Warsaw on 7 December is already the 8th in Kyiv.
        var hands = new Hands(new DateTime(2026, 12, 7, 20, 0, 0, DateTimeKind.Utc));
        await using var host = Host(hands);
        var (client, login) = await api.SignInAsync("tgwarsaw", host);
        var user = await UserIdAsync(host, login);
        var chat = Chat(user);

        await TemplateAsync(client, "Ночь", "22:00", "06:00");

        await WithDbAsync(host, async db =>
        {
            db.DeviceTokens.Add(new DeviceToken
            {
                UserId = user,
                Token = $"ExponentPushToken[{login}]",
                Platform = "ios",
                TimeZone = "Europe/Warsaw",
            });

            return await db.SaveChangesAsync(Ct);
        });

        var linked = await Bot(host).HandleAsync(chat, (await LinkCodeAsync(client)).Code, Ct);

        Assert.Contains("Europe/Warsaw", linked);
        Assert.Contains("/tz", linked);
        Assert.Equal("Europe/Warsaw", (await ChatAsync(host, chat))!.TimeZone);

        hands.Now = new DateTime(2026, 12, 7, 22, 30, 0, DateTimeKind.Utc);
        Assert.StartsWith("Засёк 23:30", await Bot(host).HandleAsync(chat, "начал", Ct));

        hands.Now = new DateTime(2026, 12, 8, 5, 30, 0, DateTimeKind.Utc);
        Assert.Equal("Записал: Ночь · 23:30–06:30 ✅", await Bot(host).HandleAsync(chat, "закончил", Ct));

        var day = Assert.Single(await DaysAsync(client, new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8)));

        Assert.Equal("2026-12-07", day.GetProperty("date").GetString());
        Assert.Equal("23:30", day.GetProperty("shifts")[0].GetProperty("actual_start").GetString());
    }

    [Fact]
    public async Task A_new_chat_with_no_phone_or_browser_speaks_the_app_s_zone()
    {
        await using var host = Host(new Hands(Noon));
        var (client, login) = await api.SignInAsync("tgappzone", host);
        var user = await UserIdAsync(host, login);

        var linked = await Bot(host).HandleAsync(Chat(user), (await LinkCodeAsync(client)).Code, Ct);
        var zone = host.Services.GetRequiredService<AppClock>().Zone.Id;

        Assert.Equal(zone, (await ChatAsync(host, Chat(user)))!.TimeZone);
        Assert.Contains($"Часовой пояс: {zone}", linked);

        // Every list of commands names the week and the pay.
        Assert.Contains("неделя", linked);
        Assert.Contains("зарплата", linked);

        var help = await Bot(host).HandleAsync(Chat(user), "помощь", Ct);

        Assert.Contains("неделя", help);
        Assert.Contains("зарплата", help);

        Assert.Equal("Часовой пояс: Europe/Warsaw", await Bot(host).HandleAsync(Chat(user), "часовой пояс Europe/Warsaw", Ct));
    }

    // ==== Which shift «начал» is ====

    private async Task<(WebApplicationFactory<Program> Host, HttpClient Client, int User, long Chat)> BoundAsync(
        string who, Hands hands)
    {
        var host = Host(hands);
        var (client, login) = await api.SignInAsync(who, host);
        var user = await UserIdAsync(host, login);

        Assert.StartsWith("Готово", await Bot(host).HandleAsync(Chat(user), (await LinkCodeAsync(client)).Code, Ct));

        return (host, client, user, Chat(user));
    }

    private static readonly DateOnly Tuesday = new(2031, 1, 14);

    /// <summary>A moment on the Kyiv wall clock, two hours ahead of UTC in January.</summary>
    private static DateTime Kyiv(DateOnly date, int hour, int minute = 0)
        => new DateTime(date.Year, date.Month, date.Day, hour, minute, 0, DateTimeKind.Utc).AddHours(-2);

    [Fact]
    public async Task With_two_templates_the_one_planned_for_today_is_the_one_clocked()
    {
        var hands = new Hands(Kyiv(Tuesday, 17, 4));
        var (host, client, _, chat) = await BoundAsync("tgplanned", hands);
        await using var owned = host;

        await TemplateAsync(client, "Утро", "08:00", "16:00");
        var evening = await TemplateAsync(client, "Вечер", "16:00", "23:00");

        await PlanAsync(client, Tuesday, evening);

        Assert.StartsWith("Засёк 17:04 — Вечер.", await Bot(host).HandleAsync(chat, "начал", Ct));

        hands.Now = Kyiv(Tuesday, 23, 1);
        Assert.Equal("Записал: Вечер · 17:04–23:01 ✅", await Bot(host).HandleAsync(chat, "закончил", Ct));

        var shift = Assert.Single(await DaysAsync(client, Tuesday, Tuesday)).GetProperty("shifts")[0];

        Assert.Equal(evening, shift.GetProperty("shift_id").GetInt32());
        Assert.True(shift.GetProperty("worked").GetBoolean());
    }

    [Fact]
    public async Task With_two_templates_and_no_plan_a_bare_start_asks_which_and_a_named_one_is_taken()
    {
        var hands = new Hands(Kyiv(Tuesday, 9, 0));
        var (host, client, _, chat) = await BoundAsync("tgchoose", hands);
        await using var owned = host;

        await TemplateAsync(client, "Утро", "08:00", "16:00");
        var evening = await TemplateAsync(client, "Вечер", "16:00", "23:00");

        Assert.Equal("Какая смена? Напишите: начал утро · начал вечер", await Bot(host).HandleAsync(chat, "начал", Ct));
        Assert.Null((await ChatAsync(host, chat))!.ClockInAtUtc);

        Assert.StartsWith("Не нашёл такой смены", await Bot(host).HandleAsync(chat, "начал банкет", Ct));
        Assert.Null((await ChatAsync(host, chat))!.ClockInAtUtc);

        Assert.StartsWith("Засёк 09:00 — Вечер.", await Bot(host).HandleAsync(chat, "начал ВЕЧЕР", Ct));

        var link = (await ChatAsync(host, chat))!;

        Assert.Equal(evening, link.ShiftId);
        Assert.NotNull(link.ClockInAtUtc);
    }

    [Fact]
    public async Task With_no_template_a_start_is_refused_at_once()
    {
        var (host, _, _, chat) = await BoundAsync("tgnone", new Hands(Kyiv(Tuesday, 9, 0)));
        await using var owned = host;

        Assert.StartsWith("Сначала создайте шаблон", await Bot(host).HandleAsync(chat, "начал", Ct));
        Assert.Null((await ChatAsync(host, chat))!.ClockInAtUtc);
    }

    [Fact]
    public async Task A_template_archived_after_the_start_gets_both_times_back_and_nothing_written()
    {
        var hands = new Hands(Kyiv(Tuesday, 9, 0));
        var (host, client, user, chat) = await BoundAsync("tgarchive", hands);
        await using var owned = host;

        var morning = await TemplateAsync(client, "Утро", "08:00", "16:00");

        Assert.StartsWith("Засёк 09:00", await Bot(host).HandleAsync(chat, "начал", Ct));

        await WithDbAsync(host, async db =>
        {
            (await db.Shifts.SingleAsync(shift => shift.Id == morning, Ct)).ToArchive();

            return await db.SaveChangesAsync(Ct);
        });

        hands.Now = Kyiv(Tuesday, 17, 30);

        var reply = await Bot(host).HandleAsync(chat, "закончил", Ct);

        Assert.Contains("09:00", reply);
        Assert.Contains("17:30", reply);
        Assert.Contains("в приложении", reply);

        var link = (await ChatAsync(host, chat))!;

        Assert.Null(link.ClockInAtUtc);
        Assert.Null(link.ShiftId);
        Assert.Empty(await DaysAsync(client, Tuesday, Tuesday));
    }

    [Fact]
    public async Task A_second_start_within_the_limit_says_which_start_it_replaced()
    {
        var hands = new Hands(Kyiv(Tuesday, 13, 56));
        var (host, client, _, chat) = await BoundAsync("tgagain", hands);
        await using var owned = host;

        await TemplateAsync(client, "Вечер");

        Assert.StartsWith("Засёк 13:56", await Bot(host).HandleAsync(chat, "начал", Ct));

        hands.Now = Kyiv(Tuesday, 16, 56);
        Assert.Contains("Прежний «начал» в 13:56 сброшен", await Bot(host).HandleAsync(chat, "начал", Ct));

        // One long forgotten goes without a word.
        hands.Now = Kyiv(Tuesday.AddDays(1), 9, 0);

        var fresh = await Bot(host).HandleAsync(chat, "начал", Ct);

        Assert.StartsWith("Засёк 09:00", fresh);
        Assert.DoesNotContain("Прежний", fresh);
    }
}
