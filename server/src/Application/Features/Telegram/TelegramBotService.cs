using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.Services;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Telegram;

public sealed class TelegramOptions
{
    public const string Section = "Telegram";

    public string BotToken { get; set; } = "";

    /// <summary>Without the @; builds the t.me deep link on the account page.</summary>
    public string BotName { get; set; } = "";

    public bool Enabled => BotToken != "";
}

/// <summary>What the bot says back to one message: the reply in that chat, and anything it has to tell another chat because of it.</summary>
public sealed record TelegramAnswer(string? Reply, IReadOnlyList<TelegramMessage> Elsewhere)
{
    public TelegramAnswer(string? reply) : this(reply, []) { }
}

/// <summary>getUpdates answered, but with ok:false: Telegram refusing the bot rather than the network failing it.</summary>
public sealed class TelegramRefusedException(int? code, string? description, int? retryAfter)
    : Exception($"Telegram refused getUpdates: {code} {description}")
{
    public int? Code { get; } = code;

    public string? Description { get; } = description;

    /// <summary>Seconds Telegram asked to wait before the next request, with a 429.</summary>
    public int? RetryAfter { get; } = retryAfter;
}

/// <summary>The bot, long-polling getUpdates: no webhook, no public endpoint, one outbound connection — the shape that…</summary>
public sealed class TelegramBotService : BackgroundService
{
    private readonly TelegramOptions _options;
    private readonly IHttpClientFactory _http;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<TelegramBotService> _logger;
    private readonly TelegramLinkMisses _misses;
    private readonly ITelegramLease _lease;
    private readonly ITelegramPosition _position;
    private readonly AppClock _clock;

    public TelegramBotService(
        IOptions<TelegramOptions> options,
        IHttpClientFactory http,
        IServiceScopeFactory scopes,
        ILogger<TelegramBotService> logger,
        TelegramLinkMisses misses,
        AppClock clock,
        ITelegramLease lease,
        ITelegramPosition position)
    {
        _options = options.Value;
        _http = http;
        _scopes = scopes;
        _logger = logger;
        _misses = misses;
        _clock = clock;
        _lease = lease;
        _position = position;
    }

    public bool Enabled => _options.Enabled;

    private static string PrivateOnly(Say say) => say.Of(
        "Я работаю только в личных сообщениях: откройте чат со мной и пишите туда.",
        "Я працюю лише в особистих повідомленнях: відкрийте чат зі мною і пишіть туди.");

    private static string WrongCode(Say say) => say.Of(
        "Код не подошёл или истёк. Возьмите свежий на странице аккаунта.",
        "Код не підійшов або застарів. Візьміть свіжий на сторінці акаунта.");

    private static string NotLinked(Say say) => say.Of(
        "Этот чат не привязан. Откройте Аккаунт → Telegram в Shifter и нажмите «Открыть бота» или пришлите мне код оттуда.",
        "Цей чат не прив’язаний. Відкрийте Акаунт → Telegram у Shifter і натисніть «Відкрити бота» або надішліть мені код звідти.");

    private static string MovedAway(Say say) => say.Of(
        "Этот чат отвязан: Shifter теперь привязан к другому чату Telegram. Если это были не вы, смените пароль в Shifter.",
        "Цей чат відв’язано: Shifter тепер прив’язаний до іншого чату Telegram. Якщо це були не ви, змініть пароль у Shifter.");

    private static string Broken(Say say) => say.Of(
        "Что-то пошло не так, попробуйте ещё раз.",
        "Щось пішло не так, спробуйте ще раз.");

    /// <summary>The first pause after a failed poll; each failure in a row doubles it, up to <see cref="LongestPause"/>.</summary>
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan LongestPause = TimeSpan.FromMinutes(5);

    /// <summary>Another poller or a webhook holds this token, and that does not clear in seconds.</summary>
    private static readonly TimeSpan ConflictPause = TimeSpan.FromSeconds(30);

    /// <summary>How often a process that does not hold the bot asks whether it is free; also how long the bot may go unread when the process holding it dies.</summary>
    public static readonly TimeSpan StandbyPause = TimeSpan.FromSeconds(15);

    /// <summary>The token is wrong or revoked, which only a person can mend.</summary>
    private static readonly TimeSpan RefusedPause = TimeSpan.FromMinutes(10);

    /// <summary>The same failure is written to the log at most this often.</summary>
    private static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!_options.Enabled) return;

        _logger.LogInformation("Telegram bot polling started.");

        try
        {
            await LoopAsync(ct);
        }
        finally
        {
            // Let go at once rather than when the process ends, so another
            // one can take the bot on its next look.
            await _lease.LetGoAsync();
        }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        var pause = TimeSpan.Zero;
        string? lastFailure = null;
        var lastLogged = DateTime.MinValue;
        var standing = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!await _lease.HoldAsync(ct))
                {
                    if (!standing) _logger.LogInformation("Telegram bot is read by another process; this one stands by.");

                    standing = true;

                    await Task.Delay(StandbyPause, _clock.Time, ct);

                    continue;
                }

                if (standing) _logger.LogInformation("Telegram bot is read by this process now.");

                standing = false;

                await PollAsync(ct);

                pause = TimeSpan.Zero;
                lastFailure = null;
            }
            // A request that ran out of time is an OperationCanceledException
            // too, and only the one that comes from shutting down ends the loop.
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                var refused = exception as TelegramRefusedException;

                pause = PauseAfter(refused?.Code, refused?.RetryAfter, pause);

                // A poll that keeps failing fails every few seconds; once a
                // minute is enough to see it, and a change of failure is
                // written at once. Nothing here carries the URL, which
                // carries the token.
                var failure = refused is null ? exception.GetType().Name : $"refused {refused.Code}";
                var now = _clock.UtcNow;

                if (failure != lastFailure || now - lastLogged >= LogEvery)
                {
                    lastFailure = failure;
                    lastLogged = now;

                    if (refused is null)
                        _logger.LogWarning(exception, "Telegram poll failed; next try in {Pause}.", pause);
                    else if (refused.Code is 401 or 404)
                        _logger.LogError(
                            "Telegram refused the bot token ({ErrorCode} {Description}); next try in {Pause}.",
                            refused.Code, refused.Description, pause);
                    else if (refused.Code is 409)
                        _logger.LogWarning(
                            "Telegram refused getUpdates ({ErrorCode} {Description}): another poller or a webhook is on this token; next try in {Pause}.",
                            refused.Code, refused.Description, pause);
                    else
                        _logger.LogWarning(
                            "Telegram refused getUpdates ({ErrorCode} {Description}); next try in {Pause}.",
                            refused.Code, refused.Description, pause);
                }

                // On the app's clock, so the wait can be checked against the
                // clock that measured it rather than against a busy machine.
                await Task.Delay(pause, _clock.Time, ct);
            }
        }
    }

    /// <summary>How long to wait before polling again, after a failure that followed a wait of <paramref name="previous"/>.</summary>
    public static TimeSpan PauseAfter(int? code, int? retryAfter, TimeSpan previous)
    {
        var doubled = previous <= TimeSpan.Zero
            ? FirstPause
            : TimeSpan.FromTicks(Math.Min(previous.Ticks * 2, LongestPause.Ticks));

        return code switch
        {
            // Telegram names the wait itself, and a request sooner than that
            // is one more refusal and a step closer to the bot being banned.
            429 when retryAfter is > 0 => Longer(TimeSpan.FromSeconds(retryAfter.Value), doubled),
            409 => Longer(ConflictPause, doubled),
            401 or 404 => Longer(RefusedPause, doubled),
            _ => doubled,
        };
    }

    private static TimeSpan Longer(TimeSpan one, TimeSpan other) => one > other ? one : other;

    private async Task PollAsync(CancellationToken ct)
    {
        using var client = _http.CreateClient();

        client.Timeout = TimeSpan.FromSeconds(40);

        // Read each time rather than kept here: the bot may have been with
        // another process since this one last polled.
        var offset = await _position.NextAsync(ct);

        var url = $"https://api.telegram.org/bot{_options.BotToken}/getUpdates?timeout=25&offset={offset}";
        using var response = await client.GetAsync(url, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = document.RootElement;

        if (!root.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True)
        {
            int? Number(JsonElement element, string name)
                => element.ValueKind == JsonValueKind.Object
                   && element.TryGetProperty(name, out var value)
                   && value.TryGetInt32(out var number)
                    ? number
                    : null;

            throw new TelegramRefusedException(
                Number(root, "error_code") ?? (int)response.StatusCode,
                root.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String
                    ? description.GetString()
                    : null,
                root.TryGetProperty("parameters", out var parameters) ? Number(parameters, "retry_after") : null);
        }

        foreach (var update in root.GetProperty("result").EnumerateArray())
        {
            var updateId = update.GetProperty("update_id").GetInt64();

            // Taken before it is answered: one that this process or another
            // already took is not answered again.
            if (!await _position.TakeAsync(updateId, ct)) continue;

            // A group or a channel goes no further than this: nothing in it
            // is read, and nothing is said back into it.
            if (TelegramUpdates.Read(update) is not { } message) continue;

            TelegramAnswer answer;

            // One message the bot trips over is that message's problem. The
            // rest of the batch is answered as usual, and nobody else waits.
            try
            {
                answer = await AnswerAsync(message.ChatId, message.Text, message.Name, ct, message.Language);
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(exception, "Telegram update {UpdateId} failed.", updateId);
                answer = new TelegramAnswer(Broken(Say.In(message.Language)));
            }

            if (answer.Reply is not null) await SendAsync(message.ChatId, answer.Reply, ct);

            foreach (var other in answer.Elsewhere) await SendAsync(other.ChatId, other.Text, ct);
        }
    }

    /// <summary>One message in, one reply out. Public so a test can talk to the bot without Telegram in between.</summary>
    public async Task<string?> HandleAsync(long chatId, string text, CancellationToken ct, string? language = null)
        => (await AnswerAsync(chatId, text, null, ct, language)).Reply;

    /// <summary>One message in: the reply, and whatever another chat is to be told because of it. <paramref name="language"/> is what the sender's Telegram is set to, read only where the chat has no language of its own yet.</summary>
    public async Task<TelegramAnswer> AnswerAsync(
        long chatId, string text, string? chatName, CancellationToken ct, string? language = null)
    {
        // Nothing has been looked up yet, so the sender's own Telegram is all
        // there is to go by.
        var unknown = Say.In(language);

        // Telegram numbers a chat with one person above zero and every group
        // below it. Polling drops group messages already; this keeps the rule
        // with the one method everything is answered by. Asked before
        // anything is looked up, so a code sent here is not spent, a group
        // bound before this rule existed reads nothing back, and the answer
        // is the same whatever was asked.
        if (chatId <= 0) return new TelegramAnswer(PrivateOnly(unknown));

        var (command, argument) = TelegramCommands.Parse(text);

        if (command is TelegramCommand.Link) return await LinkAsync(chatId, argument, chatName, language, ct);

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        var link = await db.TelegramLinks.FirstOrDefaultAsync(entry => entry.ChatId == chatId, ct);

        if (link is null) return new TelegramAnswer(NotLinked(unknown));

        return new TelegramAnswer(await CommandAsync(scope.ServiceProvider, db, link, command, argument, ct));
    }

    /// <summary>A code or a bot link: binds this chat to the account it was issued for.</summary>
    private async Task<TelegramAnswer> LinkAsync(
        long chatId, string presented, string? chatName, string? senderLanguage, CancellationToken ct)
    {
        var unknown = Say.In(senderLanguage);

        // A chat that has sent too many wrong codes, or any chat while the
        // whole bot has, is not answered about codes: not even a right one is
        // looked at, so trying more teaches nothing.
        if (!_misses.Open(chatId)) return new TelegramAnswer(null);

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        var codes = scope.ServiceProvider.GetRequiredService<TelegramLinkCodes>();

        if (await codes.FindAsync(presented, ct) is not int userId)
        {
            var counted = _misses.Count(chatId);

            if (counted.OverallClosed)
                _logger.LogWarning(
                    "Telegram link codes: too many wrong ones across all chats; none is taken for {Window}.",
                    TelegramLinkMisses.OverallWindow);

            return new TelegramAnswer(counted.ChatClosed
                ? WrongCode(unknown) + " " + unknown.Of(
                    $"Слишком много неверных кодов: до {TelegramLinkMisses.ChatWindow.TotalMinutes:0} минут коды из этого чата я не принимаю.",
                    $"Забагато неправильних кодів: до {TelegramLinkMisses.ChatWindow.TotalMinutes:0} хвилин коди з цього чату я не приймаю.")
                : WrongCode(unknown));
        }

        // Where the person last said they are, read before anything moves: a
        // phone, else a browser, else the chat this account had until now.
        var zones = await UserZones.OfAsync(db, [userId], ct);
        var zone = ZoneId(_clock.ZoneOr(zones.GetValueOrDefault(userId)));

        // The page that asked for the code knows the language its person
        // reads; where it did not say, the sender's Telegram does; where
        // neither does, the bot speaks Russian, as it always has.
        var language = await codes.LanguageOfAsync(userId, ct) ?? TelegramLanguage.Of(senderLanguage);

        long[]? left;

        try
        {
            left = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                db.ChangeTracker.Clear();

                await using var transaction = await db.Database.BeginTransactionAsync(ct);

                // The account's row is held until the chat is written, the
                // way ending the account's chats holds it: signing out
                // everywhere while this runs either comes first and leaves no
                // code to bind with, or waits and takes this chat away with
                // the rest. An account removed since the code was given out
                // has no row to hold, and nothing is bound to it.
                if (!await TelegramAccess.HoldAsync(db, userId, ct))
                {
                    await transaction.RollbackAsync(ct);

                    return null;
                }

                // An account has one chat. Sending its code from another one
                // moves it there — a new phone, a new Telegram account — and
                // the chat it leaves is told, below.
                var elsewhere = await db.TelegramLinks
                    .Where(row => row.UserId == userId && row.ChatId != chatId)
                    .Select(row => row.ChatId)
                    .ToArrayAsync(ct);

                await db.TelegramLinks
                    .Where(row => row.UserId == userId && row.ChatId != chatId)
                    .ExecuteDeleteAsync(ct);

                var here = await db.TelegramLinks.FirstOrDefaultAsync(row => row.ChatId == chatId, ct);

                if (here is null)
                {
                    db.TelegramLinks.Add(new TelegramLink
                    {
                        UserId = userId,
                        ChatId = chatId,
                        TimeZone = zone,
                        ChatName = chatName,
                        LinkedAt = _clock.UtcNow,
                        Language = language ?? Say.Default,
                    });
                }
                else
                {
                    // A chat bound to another account until now starts clean:
                    // a «начал» said for that account is not this one's.
                    if (here.UserId != userId)
                    {
                        here.UserId = userId;
                        here.TimeZone = zone;
                        here.ClockInAtUtc = null;
                        here.ShiftId = null;
                    }

                    here.ChatName = chatName ?? here.ChatName;
                    here.LinkedAt = _clock.UtcNow;
                    here.Language = language ?? here.Language;
                }

                await db.SaveChangesAsync(ct);

                // Spent just before the binding counts, with the account
                // held: signing out everywhere that got there first dropped
                // the code, and then nothing is bound. Of two processes given
                // the same code, the second finds it spent.
                if (!await codes.SpendAsync(userId, presented, ct))
                {
                    await transaction.RollbackAsync(ct);

                    return null;
                }

                await transaction.CommitAsync(ct);

                return elsewhere;
            });
        }
        // Two codes of one account arriving from two chats at the same moment:
        // one of them is bound, and the other is asked to send its code again
        // rather than left without an answer. The code is not spent.
        catch (DbUpdateException exception)
            when (exception.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            _logger.LogInformation("Telegram link for user {UserId} lost a race; asked to send the code again.", userId);

            return new TelegramAnswer(unknown.Of(
                "Не получилось привязать чат — пришлите код ещё раз.",
                "Не вдалося прив’язати чат — надішліть код ще раз."));
        }

        if (left is null) return new TelegramAnswer(WrongCode(unknown));

        // Signing out everywhere that waited for this binding takes the chat
        // away the moment it is written, and then there is nothing to greet.
        var linked = await db.TelegramLinks.AsNoTracking()
            .FirstOrDefaultAsync(row => row.ChatId == chatId && row.UserId == userId, ct);

        if (linked is null) return new TelegramAnswer(WrongCode(unknown));

        var say = Say.In(linked.Language);

        // The chat that lost the account is told in the language this one
        // was linked in: it belonged to the same person.
        return new TelegramAnswer(
            say.Of(
                $"Готово — этот чат привязан к вашему Shifter. Часовой пояс: {linked.TimeZone} (сменить: /tz <зона>).\nКоманды: {TelegramLanguage.Line(say)}",
                $"Готово — цей чат прив’язаний до вашого Shifter. Часовий пояс: {linked.TimeZone} (змінити: /tz <зона>).\nКоманди: {TelegramLanguage.Line(say)}"),
            left.Select(chat => new TelegramMessage(chat, MovedAway(say))).ToArray());
    }

    private async Task<string> CommandAsync(
        IServiceProvider services,
        ShifterDbContext db,
        TelegramLink link,
        TelegramCommand command,
        string argument,
        CancellationToken ct)
    {
        var days = services.GetRequiredService<IDayHandler>();
        var zone = ZoneOf(link);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(new DateTimeOffset(_clock.UtcNow), zone).Date);
        var say = Say.In(link.Language);
        // Nobody can tell the bot how the page writes money, so it writes it
        // the way an account that never opened its settings sees it, in the
        // chat's language.
        var style = MoneyStyle.Default.In(say.Lang);

        switch (command)
        {
            case TelegramCommand.Today:
                return await DayLineAsync(days, link.UserId, today, say.Of("Сегодня", "Сьогодні"), say, ct);

            case TelegramCommand.Tomorrow:
                return await DayLineAsync(days, link.UserId, today.AddDays(1), "Завтра", say, ct);

            case TelegramCommand.Week:
            {
                // Monday-first, like every other week in the product.
                var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
                var summary = await days.ListAsync(link.UserId, monday, monday.AddDays(6), ct);
                var names = TelegramLanguage.Weekdays(say);

                var lines = Enumerable.Range(0, 7).Select(offset =>
                {
                    var date = monday.AddDays(offset);
                    var shifts = summary.days.FirstOrDefault(day => day.date == date)?.shifts ?? [];
                    var text = shifts.Length == 0
                        ? "—"
                        : string.Join(", ", shifts.Select(entry =>
                            $"{entry.name} {entry.start_time}–{entry.end_time}{(entry.worked ? " ✅" : "")}"));

                    return $"{names[offset]} {date:dd.MM} · {text}";
                });

                return say.Of("Неделя", "Тиждень") + $" {monday:dd.MM}–{monday.AddDays(6):dd.MM}:\n"
                    + string.Join('\n', lines)
                    + "\n" + say.Of("Итого", "Разом")
                    + $": {summary.days_worked} {TelegramLanguage.Shifts(summary.days_worked, say)} · {Math.Round(summary.hours)} {say.Of("ч", "год")}";
            }

            case TelegramCommand.Month:
            {
                var from = new DateOnly(today.Year, today.Month, 1);
                var to = from.AddMonths(1).AddDays(-1);
                var summary = await days.ListAsync(link.UserId, from, to, ct);

                return say.Of("Месяц", "Місяць")
                    + $": {summary.days_worked} {TelegramLanguage.Shifts(summary.days_worked, say)} · {Figures.Count(summary.hours)} {say.Of("ч", "год")} · {Shifter.Application.Features.business.DTOs.RangeMoney.Earned(summary, style)}";
            }

            case TelegramCommand.ClockIn:
                return await ClockInAsync(db, link, zone, today, argument, ct);

            case TelegramCommand.ClockOut:
                return await ClockOutAsync(services, db, link, zone, ct);

            case TelegramCommand.Pay:
            {
                // The same NextPayout the payouts page, the brief and the
                // assistant read — a fourth reader, not a fourth opinion.
                var reconciliation = services
                    .GetRequiredService<Shifter.Application.Features.business.Services.Interfaces.IReconciliationHandler>();
                var schedule = await reconciliation.BuildAsync(
                    link.UserId, today.AddDays(-45), today.AddDays(60), ct);
                var due = Shifter.Application.Features.business.DTOs.NextPayout.From(schedule, today);

                if (due is null)
                    return say.Of(
                        "Сверка выплат молчит: либо всё уже выплачено, либо у мест не задан день зарплаты.",
                        "Звірка виплат мовчить: або все вже виплачено, або в місць не задано день зарплати.");

                var wait = due.due_on.DayNumber - today.DayNumber;
                // Each place's money in its own currency: a payday shared by
                // a place paying hryvnia and one paying złoty is two sums.
                var amount = Figures.Sums(due.amounts, style);

                return wait == 0
                    ? say.Of(
                        $"Деньги должны прийти сегодня — {amount} ({due.location_name}).",
                        $"Гроші мають прийти сьогодні — {amount} ({due.location_name}).")
                    : say.Of(
                        $"Ближайшие деньги {due.due_on:dd.MM} — через {wait} {TelegramLanguage.Days(wait, say)}: {amount} ({due.location_name}).",
                        $"Найближчі гроші {due.due_on:dd.MM} — через {wait} {TelegramLanguage.Days(wait, say)}: {amount} ({due.location_name}).");
            }

            case TelegramCommand.TimeZone:
            {
                TimeZoneInfo found;

                try
                {
                    found = TimeZoneInfo.FindSystemTimeZoneById(argument);
                }
                catch (Exception exception)
                    when (exception is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
                {
                    return say.Of(
                        "Не знаю такого пояса. Пример: /tz Europe/Warsaw",
                        "Не знаю такого поясу. Приклад: /tz Europe/Warsaw");
                }

                link.TimeZone = ZoneId(found);
                await db.SaveChangesAsync(ct);

                return say.Of("Часовой пояс", "Часовий пояс") + $": {link.TimeZone}";
            }

            case TelegramCommand.Language:
            {
                if (TelegramLanguage.Asked(argument) is not { } asked)
                    return say.Of(
                        "Отвечаю по-русски или по-украински: /lang ru или /lang uk.",
                        "Відповідаю українською або російською: /lang uk або /lang ru.");

                link.Language = asked;
                await db.SaveChangesAsync(ct);

                return Say.In(asked).Of(
                    "Буду отвечать по-русски.",
                    "Відповідатиму українською.");
            }

            case TelegramCommand.Help:
            case TelegramCommand.None:
            default:
                return say.Of("Понимаю", "Розумію") + $": {TelegramLanguage.Line(say)}";
        }
    }

    /// <summary>The name a zone is kept under: the IANA one, which every client reads, even where the zone was found by its Windows name.</summary>
    private static string ZoneId(TimeZoneInfo zone)
        => zone.HasIanaId
            ? zone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana) ? iana : zone.Id;

    /// <summary>The chat's clock, or the app's where the name it holds means nothing here.</summary>
    private TimeZoneInfo ZoneOf(TelegramLink link) => _clock.ZoneOr(link.TimeZone);

    private static async Task<string> DayLineAsync(
        IDayHandler days, int userId, DateOnly date, string label, Say say, CancellationToken ct)
    {
        var summary = await days.ListAsync(userId, date, date, ct);
        var shifts = summary.days.FirstOrDefault()?.shifts ?? [];

        if (shifts.Length == 0) return $"{label} ({date:dd.MM}) — {say.Of("выходной", "вихідний")}.";

        var lines = shifts.Select(entry =>
            $"{entry.name} · {entry.start_time}–{entry.end_time}{(entry.worked ? " ✅" : "")}");

        return $"{label} ({date:dd.MM}):\n" + string.Join('\n', lines);
    }

    /// <summary>The date a clocked shift is filed on. It belongs to the day it started: filed under the day «закончил» arrived, a finish past midnight pays a second placement beside the one the close already recorded.</summary>
    public static DateOnly ClockInDate(DateTime startedUtc, TimeZoneInfo zone)
        => DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(new DateTimeOffset(startedUtc, TimeSpan.Zero), zone).DateTime);

    /// <summary>The local wall clock at a moment, to the minute, the way the app and the templates write edges.</summary>
    private static DateTime Local(DateTime utc, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), zone).DateTime;

        return new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
    }

    private static TimeOnly Minute(DateTime local) => new(local.Hour, local.Minute);

    /// <summary>«Начал»: which of the person's shifts this is, and the moment it started.</summary>
    private async Task<string> ClockInAsync(
        ShifterDbContext db,
        TelegramLink link,
        TimeZoneInfo zone,
        DateOnly today,
        string named,
        CancellationToken ct)
    {
        var say = Say.In(link.Language);
        var templates = await db.Shifts
            .AsNoTracking()
            .Where(shift => shift.UserId == link.UserId && !shift.Archived)
            .OrderBy(shift => shift.Id)
            .ToArrayAsync(ct);

        // Asked at the start, not discovered at the end: «закончил» files the
        // shift at one template's rate, and there has to be one to file it under.
        if (templates.Length == 0)
            return say.Of(
                "Сначала создайте шаблон смены в приложении — мне не во что записать часы.",
                "Спочатку створіть шаблон зміни в застосунку — мені нікуди записати години.");

        Shift? chosen;

        if (named.Length > 0)
        {
            chosen = templates.FirstOrDefault(shift =>
                string.Equals(shift.Name.Trim(), named, StringComparison.OrdinalIgnoreCase));

            if (chosen is null) return say.Of("Не нашёл такой смены. ", "Не знайшов такої зміни. ") + Choice(templates, say);
        }
        else
        {
            // A plan for today answers the question by itself, as long as it
            // names one template and not several.
            var planned = await db.DayShifts
                .AsNoTracking()
                .Where(entry => entry.Day!.UserId == link.UserId && entry.Day.Date == today)
                .Select(entry => entry.ShiftId)
                .Distinct()
                .ToArrayAsync(ct);

            var plannedTemplates = templates.Where(shift => planned.Contains(shift.Id)).ToArray();

            chosen = plannedTemplates.Length == 1
                ? plannedTemplates[0]
                : templates.Length == 1 ? templates[0] : null;

            if (chosen is null) return Choice(templates, say);
        }

        var now = _clock.UtcNow;

        // A start still running is replaced, and the reply says which one went;
        // one past the limit was forgotten long ago and goes without a word.
        var replaced = link.ClockInAtUtc is DateTime before && now - before <= ShiftCloser.ForgottenAfter
            ? " " + say.Of(
                $"Прежний «начал» в {Local(before, zone):HH:mm} сброшен.",
                $"Попереднє «почав» о {Local(before, zone):HH:mm} скинуто.")
            : "";

        link.ClockInAtUtc = now;
        link.ShiftId = chosen.Id;
        await db.SaveChangesAsync(ct);

        return say.Of(
            $"Засёк {Local(now, zone):HH:mm} — {chosen.Name}.{replaced} Напишите «закончил», когда смена кончится.",
            $"Засік {Local(now, zone):HH:mm} — {chosen.Name}.{replaced} Напишіть «закінчив», коли зміна скінчиться.");
    }

    private static string Choice(Shift[] templates, Say say)
        => say.Of("Какая смена? Напишите: ", "Яка зміна? Напишіть: ")
           + string.Join(" · ", templates.Select(shift => $"{say.Of("начал", "почав")} {shift.Name.Trim().ToLowerInvariant()}"));

    /// <summary>«Закончил»: the remembered clock-in and now become the actual edges of the template «начал» was said for, merged onto the day the shift started.</summary>
    private async Task<string> ClockOutAsync(
        IServiceProvider services,
        ShifterDbContext db,
        TelegramLink link,
        TimeZoneInfo zone,
        CancellationToken ct)
    {
        var say = Say.In(link.Language);
        var nothing = say.Of("Я не видел «начал» — нечего закрывать.", "Я не бачив «почав» — нічого закривати.");

        if (link.ClockInAtUtc is not DateTime startedUtc)
            return nothing;

        var now = _clock.UtcNow;
        var startLocal = Local(startedUtc, zone);
        var endLocal = Local(now, zone);

        async Task<string> DropAsync(string reply)
        {
            link.ClockInAtUtc = null;
            link.ShiftId = null;
            await db.SaveChangesAsync(ct);

            return reply;
        }

        // The line the rest of the product draws: sixteen hours on the clock
        // is a «закончил» that never came. The edges are clock times on the
        // day the shift started, so anything longer would be written as a
        // wrapped shift of any length, over whatever the day already holds.
        if (now - startedUtc > ShiftCloser.ForgottenAfter)
            return await DropAsync(
                say.Of(
                    $"Смена с {startLocal:dd.MM HH:mm} идёт больше {ShiftCloser.ForgottenAfter.TotalHours:0} часов — я её не записал. Закройте её в приложении.",
                    $"Зміна з {startLocal:dd.MM HH:mm} триває понад {ShiftCloser.ForgottenAfter.TotalHours:0} годин — я її не записав. Закрийте її в застосунку."));

        // A start ahead of the clock cannot have been said; there is nothing
        // honest to write from it.
        if (startedUtc > now)
            return await DropAsync(nothing);

        Shift? template;

        if (link.ShiftId is int chosen)
        {
            template = await db.Shifts
                .AsNoTracking()
                .FirstOrDefaultAsync(shift => shift.Id == chosen && shift.UserId == link.UserId && !shift.Archived, ct);
        }
        else
        {
            // A start from before «начал» named its shift: the one template,
            // where there is just one.
            var templates = await db.Shifts
                .AsNoTracking()
                .Where(shift => shift.UserId == link.UserId && !shift.Archived)
                .Take(2)
                .ToArrayAsync(ct);

            template = templates.Length == 1 ? templates[0] : null;
        }

        if (template is null)
            return await DropAsync(say.Of(
                $"Начали в {startLocal:HH:mm}, закончили в {endLocal:HH:mm} — запишите смену в приложении: ",
                $"Почали о {startLocal:HH:mm}, закінчили о {endLocal:HH:mm} — запишіть зміну в застосунку: ")
                + (link.ShiftId is null
                    ? say.Of("я не знаю, по какому из шаблонов её считать.", "я не знаю, за яким із шаблонів її рахувати.")
                    : say.Of("шаблона, по которому я её засёк, больше нет.", "шаблону, за яким я її засік, більше немає.")));

        var commands = services.GetRequiredService<IShifterCommand>();
        var date = ClockInDate(startedUtc, zone);
        var placement = DayShift.From(template, worked: true, date);

        placement.ActualStart = Minute(startLocal);
        placement.ActualEnd = Minute(endLocal);
        placement.Shift = null;

        var day = await commands.MergeDayShiftAsync(link.UserId, date, placement, new MergeTerms(), ct);

        var audit = services.GetRequiredService<Shifter.Application.Features.business.Services.DayAuditWriter>();

        await audit.WriteAsync(link.UserId, day, "telegram", ct);

        await DropAsync("");

        return say.Of("Записал", "Записав") + $": {template.Name} · {placement.ActualStart:HH\\:mm}–{placement.ActualEnd:HH\\:mm} ✅";
    }

    /// <summary>Says something in a chat. A message that does not go is written to the log and is not the next message's problem; without a token there is nobody to say it to.</summary>
    private async Task SendAsync(long chatId, string text, CancellationToken ct)
    {
        if (!_options.Enabled) return;

        try
        {
            using var client = _http.CreateClient();
            var payload = JsonSerializer.Serialize(new { chat_id = chatId, text });

            using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(
                $"https://api.telegram.org/bot{_options.BotToken}/sendMessage", content, ct);

            if (!response.IsSuccessStatusCode)
                _logger.LogWarning("Telegram sendMessage answered {Status}.", (int)response.StatusCode);
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "Telegram sendMessage failed.");
        }
    }
}
