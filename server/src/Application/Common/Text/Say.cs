namespace Shifter.Application.Common.Text;

/// <summary>A phrase in the language somebody reads.</summary>
public readonly record struct Say(string Lang)
{
    public const string Default = "ru";

    /// <summary>
    /// Only what the app itself writes: Russian and Ukrainian. "ua" is the
    /// country, not the language, but clients have sent it for Ukrainian, so
    /// it is read as such. English and anything else read as Russian.
    /// </summary>
    public static string Known(string? lang) => lang is "uk" or "ua" ? "uk" : Default;

    public static Say In(string? lang) => new(Known(lang));

    public bool IsUk => Lang == "uk";

    public string Of(string ru, string uk) => IsUk ? uk : ru;

    /// <summary>The word after a number, in whichever language is read: both bend it three ways (1 зміна, 2 зміни, 5 змін).</summary>
    public string Word(int count, (string One, string Few, string Many) ru, (string One, string Few, string Many) uk)
    {
        var (one, few, many) = IsUk ? uk : ru;

        return Shifter.Application.Features.Telegram.TelegramCommands.Plural(count, one, few, many);
    }
}
