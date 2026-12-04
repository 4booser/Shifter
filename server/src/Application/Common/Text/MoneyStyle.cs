namespace Shifter.Application.Common.Text;

/// <summary>The way a person asked for money to be written, as the page they read it on knows it.</summary>
// The settings live in the browser, so a page asks for its text in them: the
// brief and the assistant take them as query parameters. Pushes, the bot and
// the letters have nobody to ask and write in the default, which is what an
// account that never opened its settings sees on the page too.
public sealed record MoneyStyle(string Mark, bool Before, int Decimals, bool Group, string Language, string Base)
{
    /// <summary>Hryvnia, the mark in front, to the kopeck: the page's own defaults.</summary>
    public static readonly MoneyStyle Default = new("₴", true, 2, true, Say.Default, "UAH");

    private const int MarkMaxLength = 8;

    /// <summary>The same style in another language: only the comma and the space between thousands change.</summary>
    public MoneyStyle In(string? language) => this with { Language = language is "uk" or "en" ? language : Say.Default };

    /// <summary>A style from what a page sent, anything missing or unreadable left at the default.</summary>
    public static MoneyStyle Read(string? mark, bool? before, int? decimals, bool? group, string? currency, string? language)
    {
        string? code = currency?.Trim().ToUpperInvariant();

        return new MoneyStyle(
            mark is not null && mark.Length <= MarkMaxLength ? mark.Trim() : Default.Mark,
            before ?? Default.Before,
            decimals is 0 or 2 ? decimals.Value : Default.Decimals,
            group ?? Default.Group,
            Default.Language,
            code is { Length: 3 } && code.All(char.IsAsciiLetterUpper) ? code : Default.Base)
            .In(language);
    }

    /// <summary>The currency a sum written in this style is in: a place with no code is the person's own money.</summary>
    public string CodeOf(string? currency)
    {
        string code = (currency ?? string.Empty).Trim().ToUpperInvariant();

        return code.Length == 0 ? Base : code;
    }
}

/// <summary>A sum in the currency it is in: an ISO code, or empty for the app's own currency.</summary>
public sealed record CurrencyAmount(string Currency, decimal Amount);
