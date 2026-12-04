namespace Shifter.Application.Common.Text;

/// <summary>How the sums in one piece of text are written: the person's style, and the one currency they are all in.</summary>
// A period paid in złoty is written in złoty, not with a hryvnia mark, and a
// period paid in two currencies has no one sum to write: For returns null for
// it, and the text says so and writes each place in its own instead.
public sealed record Purse(MoneyStyle Style, string? Currency = null)
{
    /// <summary>Hryvnia, the page's default style.</summary>
    public static readonly Purse Default = new(MoneyStyle.Default);

    /// <summary>A sum in this text's currency.</summary>
    public string Of(decimal value) => Figures.Money(value, Currency, Style);

    /// <summary>A sum in a currency of its own.</summary>
    public string In(string? currency, decimal value) => Figures.Money(value, currency, Style);

    /// <summary>Sums in several currencies, each in its own.</summary>
    public string Sums(IEnumerable<CurrencyAmount> amounts) => Figures.Sums(amounts, Style);

    /// <summary>The currencies a set of codes comes to, an empty one read as the person's own.</summary>
    public static string[] Codes(MoneyStyle style, IEnumerable<string?> currencies)
        => currencies.Select(style.CodeOf).Distinct().Order(StringComparer.Ordinal).ToArray();

    /// <summary>The purse for money in these currencies, or null where they are more than one and cannot be added.</summary>
    public static Purse? For(MoneyStyle style, IEnumerable<string?> currencies)
    {
        string[] codes = Codes(style, currencies);

        return codes.Length > 1 ? null : new Purse(style, codes.FirstOrDefault());
    }
}
