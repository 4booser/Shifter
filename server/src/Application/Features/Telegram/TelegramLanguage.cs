using Shifter.Application.Common.Text;

namespace Shifter.Application.Features.Telegram;

/// <summary>Which language the bot answers a chat in.</summary>
// The account has no language of its own: the page and the phone keep it in
// their settings. So the bot learns it the two ways it can: from the page that
// asked for the link code, and else from the language Telegram says the person
// uses. What it learns is kept on the link, and the person can change it.
public static class TelegramLanguage
{
    /// <summary>One of the languages the app is written in, read out of a page's setting or a Telegram tag like "uk" or "pt-br"; null for any other.</summary>
    public static string? Of(string? language)
    {
        var tag = (language ?? "").Trim().ToLowerInvariant();
        var dash = tag.IndexOf('-');

        if (dash > 0) tag = tag[..dash];

        return tag is "ru" or "uk" or "en" ? tag : null;
    }

    /// <summary>
    /// What a person asked for with «/lang …»: "ru" or "uk", or null where
    /// it is neither. English is not offered here, because the bot's
    /// answers are written in Russian and Ukrainian only.
    /// </summary>
    public static string? Asked(string argument)
        => argument.Trim().ToLowerInvariant() switch
        {
            "uk" or "ua" or "укр" or "українська" or "украинский" or "украинская" => "uk",
            "ru" or "рус" or "русский" or "російська" => "ru",
            _ => null,
        };

    /// <summary>The commands the bot answers to, in the language it answers in.</summary>
    public static string Line(Say say)
        => say.Of(
            TelegramCommands.Line + " · /lang uk",
            "сьогодні · завтра · тиждень · місяць · зарплатня · почав · закінчив · /tz <зона> · /lang ru");

    /// <summary>Monday-first short weekday names.</summary>
    public static string[] Weekdays(Say say)
        => say.IsUk
            ? ["пн", "вт", "ср", "чт", "пт", "сб", "нд"]
            : ["пн", "вт", "ср", "чт", "пт", "сб", "вс"];

    public static string Shifts(int count, Say say)
        => say.Of(
            TelegramCommands.Plural(count, "смена", "смены", "смен"),
            TelegramCommands.Plural(count, "зміна", "зміни", "змін"));

    public static string Days(int count, Say say)
        => say.Of(
            TelegramCommands.Plural(count, "день", "дня", "дней"),
            TelegramCommands.Plural(count, "день", "дні", "днів"));
}
