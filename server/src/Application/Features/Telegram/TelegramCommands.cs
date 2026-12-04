using System.Text.Json;

namespace Shifter.Application.Features.Telegram;

/// <summary>One message the bot is to answer: the chat it came from and what was typed.</summary>
public sealed record TelegramMessage(long ChatId, string Text);

/// <summary>Reads what the bot is to answer out of one update from getUpdates.</summary>
public static class TelegramUpdates
{
    /// <summary>
    /// The message in this update, or null when there is nothing for the bot
    /// to answer. Only a chat with one person is answered. A link binds a
    /// chat to an account, and everything the bot says after that — the
    /// month's money, the shifts, the hours — goes to whoever is in that
    /// chat; in a group that is everybody in it, and anybody there could
    /// clock the account's owner in. Telegram says which kind of chat a
    /// message came from, and a private one is the only kind where the
    /// person writing is the only person reading.
    /// </summary>
    public static TelegramMessage? Read(JsonElement update)
    {
        if (!update.TryGetProperty("message", out var message)) return null;
        if (!message.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) return null;
        if (!message.TryGetProperty("chat", out var chat)) return null;

        if (!chat.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String
            || type.GetString() != "private")
            return null;

        if (!chat.TryGetProperty("id", out var id) || !id.TryGetInt64(out var chatId)) return null;

        return new TelegramMessage(chatId, text.GetString() ?? "");
    }
}

public enum TelegramCommand
{
    None,
    Link,
    Today,
    Week,
    Tomorrow,
    Month,
    ClockIn,
    ClockOut,
    Pay,
    TimeZone,
    Help,
}

/// <summary>Turns whatever a person typed into one of the few things the bot does.</summary>
public static class TelegramCommands
{
    public static (TelegramCommand Command, string Argument) Parse(string? text)
    {
        var cleaned = (text ?? "").Trim();

        if (cleaned.Length == 0) return (TelegramCommand.None, "");

        // "/start ABC123" is how Telegram delivers a deep-link payload.
        if (cleaned.StartsWith("/start", StringComparison.OrdinalIgnoreCase))
        {
            var payload = cleaned[6..].Trim();

            return payload.Length > 0 ? (TelegramCommand.Link, payload) : (TelegramCommand.Help, "");
        }

        var lower = cleaned.TrimStart('/').ToLowerInvariant();

        if (lower.Length == 6 && lower.All(char.IsAsciiDigit))
            return (TelegramCommand.Link, lower);

        if (lower.StartsWith("tz ") || lower.StartsWith("часовой пояс "))
            return (TelegramCommand.TimeZone, cleaned[(cleaned.IndexOf(' ') + 1)..].Trim());

        return lower switch
        {
            "today" or "сегодня" or "сьогодні" => (TelegramCommand.Today, ""),
            "pay" or "зарплата" or "зарплатня" or "деньги" or "гроші" or "выплата" or "виплата"
                => (TelegramCommand.Pay, ""),
            "tomorrow" or "завтра" => (TelegramCommand.Tomorrow, ""),
            "week" or "неделя" or "тиждень" => (TelegramCommand.Week, ""),
            "month" or "месяц" or "місяць" => (TelegramCommand.Month, ""),
            "in" or "start" or "начал" or "начала" or "почав" or "почала" => (TelegramCommand.ClockIn, ""),
            "out" or "stop" or "закончил" or "закончила" or "закінчив" or "закінчила" => (TelegramCommand.ClockOut, ""),
            "help" or "помощь" or "довідка" => (TelegramCommand.Help, ""),
            _ => (TelegramCommand.None, ""),
        };
    }

    /// <summary>Russian/Ukrainian three-way declension: 1 смена, 2 смены, 5 смен — with the teens trap (11–14 always take the…</summary>
    public static string Plural(int count, string one, string few, string many)
    {
        var tens = count % 100;
        var units = count % 10;

        if (tens is >= 11 and <= 14) return many;

        return units switch
        {
            1 => one,
            >= 2 and <= 4 => few,
            _ => many,
        };
    }
}
