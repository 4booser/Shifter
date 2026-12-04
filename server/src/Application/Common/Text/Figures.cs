using System.Globalization;

namespace Shifter.Application.Common.Text;

/// <summary>How this application writes a number for somebody to read.</summary>
public static class Figures
{
    /// <summary>ru-RU with a plain space between thousands and a real minus.</summary>
    public static readonly CultureInfo Ru = Spaced("ru-RU");

    /// <summary>The same for Ukrainian.</summary>
    public static readonly CultureInfo Uk = Spaced("uk-UA");

    private static CultureInfo Spaced(string name)
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo(name).Clone();

        culture.NumberFormat.NumberGroupSeparator = " ";
        culture.NumberFormat.NegativeSign = "−";

        return culture;
    }

    /// <summary>A sum in the default style: hryvnia, the mark in front, to the kopeck.</summary>
    public static string Money(decimal value) => Money(value, MoneyStyle.Default);

    /// <summary>The same, for a page that knows which language it is in.</summary>
    public static string Money(decimal value, CultureInfo culture)
        => Money(value, MoneyStyle.Default.In(culture.TwoLetterISOLanguageName));

    /// <summary>A sum in the currency it is in: the person's own mark for their own money, the ISO code behind the figure for any other.</summary>
    public static string Money(decimal value, string? currency, MoneyStyle style)
    {
        string code = style.CodeOf(currency);

        return code == style.Base ? Money(value, style) : Money(value, style with { Mark = code, Before = false });
    }

    /// <summary>A sum written by the one rule the web and the phone write by too.</summary>
    // shared/money/money.ts is the clients' copy, and the three run the cases
    // in shared/money/money.cases.json. Half a kopeck goes up, as Kopecks
    // rounds it; a sum with kopecks shows all of them («₴842,80», never
    // «₴842,8») and a whole one none; thousands are kept together by a
    // no-break space; the minus stands in front of the mark.
    public static string Money(decimal value, MoneyStyle style)
    {
        int places = Math.Clamp(style.Decimals, 0, 6);
        decimal rounded = Math.Round(value, places, MidpointRounding.AwayFromZero);
        bool whole = rounded == decimal.Truncate(rounded);
        string digits = Math.Abs(rounded).ToString(whole ? "F0" : $"F{places}", CultureInfo.InvariantCulture);
        bool english = style.Language == "en";
        string[] parts = digits.Split('.');
        string head = style.Group ? Grouped(parts[0], english ? ',' : NoBreak) : parts[0];
        string text = parts.Length == 1 ? head : $"{head}{(english ? '.' : ',')}{parts[1]}";
        string sign = rounded < 0 ? "−" : "";

        if (style.Mark.Length == 0) return $"{sign}{text}";

        return style.Before ? $"{sign}{style.Mark}{text}" : $"{sign}{text} {style.Mark}";
    }

    /// <summary>Sums in several currencies, each in its own and never added together: «₴12 000 + 640 PLN». The person's own money first.</summary>
    public static string Sums(IEnumerable<CurrencyAmount> amounts, MoneyStyle style)
        => string.Join(" + ", amounts
            .GroupBy(amount => style.CodeOf(amount.Currency))
            .OrderBy(group => group.Key == style.Base ? 0 : 1)
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => Money(group.Sum(amount => amount.Amount), group.Key, style)));

    private const char NoBreak = '\u00a0';

    private static string Grouped(string digits, char separator)
    {
        var text = new System.Text.StringBuilder(digits.Length + digits.Length / 3);

        for (int index = 0; index < digits.Length; index++)
        {
            if (index > 0 && (digits.Length - index) % 3 == 0) text.Append(separator);

            text.Append(digits[index]);
        }

        return text.ToString();
    }

    /// <summary>A plain count, grouped the way the money beside it is.</summary>
    public static string Count(double value) => Count(value, Ru);

    /// <summary>The same, for a page that knows which language it is in.</summary>
    public static string Count(double value, CultureInfo culture) =>
        Math.Round(value).ToString("N0", culture);

    /// <summary>Hours, to a tenth under ten and whole above it.</summary>
    public static string Hours(double value) =>
        Math.Round(value, value < 10 ? 1 : 0).ToString(value < 10 ? "N1" : "N0", Ru);
}
