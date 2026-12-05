using System.Text.Json;

using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Telegram;

/// <summary>One message the bot is to answer: the chat it came from, what was typed, and what the chat is called, for the account page to show which chat is bound.</summary>
public sealed record TelegramMessage(long ChatId, string Text, string? Name = null, string? Language = null);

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

        return new TelegramMessage(chatId, text.GetString() ?? "", NameOf(chat), LanguageOf(message));
    }

    /// <summary>The language the sender's Telegram is set to, for a chat whose page never said which it reads.</summary>
    private static string? LanguageOf(JsonElement message)
        => message.TryGetProperty("from", out var from)
           && from.ValueKind == JsonValueKind.Object
           && from.TryGetProperty("language_code", out var code)
           && code.ValueKind == JsonValueKind.String
            ? TelegramLanguage.Of(code.GetString())
            : null;

    /// <summary>How the person in a private chat is known: their @username where they have one, which is what anybody would search for, else the name they gave Telegram.</summary>
    private static string? NameOf(JsonElement chat)
    {
        string? Field(string name)
            => chat.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim()
                : null;

        var name = Field("username") is { Length: > 0 } username
            ? "@" + username
            // A name can say anything, «@somebody» included; without the
            // mark it cannot pass for a username on the account page.
            : string.Join(' ', new[] { Field("first_name"), Field("last_name") }
                .Select(part => part?.TrimStart('@').Trim())
                .Where(part => !string.IsNullOrEmpty(part)));

        if (name.Length == 0) return null;

        return name.Length > TelegramLink.ChatNameLength ? name[..TelegramLink.ChatNameLength] : name;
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
    Language,
    Help,
}

/// <summary>Turns whatever a person typed into one of the few things the bot does.</summary>
public static class TelegramCommands
{
    /// <summary>Everything the bot answers to, in the one line every list of them is built from: the reply to a new link, the help, and the hint on the account page say the same thing.</summary>
    public const string Line = "сегодня · завтра · неделя · месяц · зарплата · начал · закончил · /tz <зона>";

    /// <summary>The ways to say «my time zone is», each followed by the zone itself.</summary>
    private static readonly string[] ZonePrefixes = ["tz ", "часовой пояс ", "часовий пояс "];

    /// <summary>The ways to say «answer me in», each followed by the language.</summary>
    private static readonly string[] LanguagePrefixes = ["lang ", "language ", "язык ", "мова "];

    private static readonly string[] ClockInWords = ["in", "start", "начал", "начала", "почав", "почала"];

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

        var bare = cleaned.TrimStart('/');
        var lower = bare.ToLowerInvariant();

        // The zone is whatever follows the words that asked for it, so a
        // prefix of two words leaves both of them behind, not just the first.
        foreach (var prefix in ZonePrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
                return (TelegramCommand.TimeZone, bare[prefix.Length..].Trim());
        }

        foreach (var prefix in LanguagePrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
                return (TelegramCommand.Language, bare[prefix.Length..].Trim());
        }

        // «начал вечер»: the start, and which of the person's shifts it is.
        var space = lower.IndexOf(' ');

        if (space > 0 && ClockInWords.Contains(lower[..space]))
            return (TelegramCommand.ClockIn, bare[(space + 1)..].Trim());

        var command = lower switch
        {
            "today" or "сегодня" or "сьогодні" => TelegramCommand.Today,
            "pay" or "зарплата" or "зарплатня" or "деньги" or "гроші" or "выплата" or "виплата"
                => TelegramCommand.Pay,
            "tomorrow" or "завтра" => TelegramCommand.Tomorrow,
            "week" or "неделя" or "тиждень" => TelegramCommand.Week,
            "month" or "месяц" or "місяць" => TelegramCommand.Month,
            _ when ClockInWords.Contains(lower) => TelegramCommand.ClockIn,
            "out" or "stop" or "закончил" or "закончила" or "закінчив" or "закінчила" => TelegramCommand.ClockOut,
            "help" or "помощь" or "довідка" => TelegramCommand.Help,
            "lang" or "language" or "язык" or "мова" => TelegramCommand.Language,
            _ => TelegramCommand.None,
        };

        if (command is not TelegramCommand.None) return (command, "");

        // Only once it is no word the bot knows: «tomorrow» is eight letters
        // as well, and is not anybody's code.
        return TelegramLinkCodes.LooksLikeCode(bare) is { } code
            ? (TelegramCommand.Link, code)
            : (TelegramCommand.None, "");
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
