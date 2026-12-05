using System.Globalization;
using System.Text.RegularExpressions;

namespace Shifter.Application.Features.Assistant;

/// <summary>
/// Whether every number in the model's words is one the application gave it.
/// </summary>
/// <remarks>
/// The model is told not to count and not to bring numbers of its own, and the caption under its words says only the
/// words are the model's. A sum it got wrong reads as a fact from the app all the same. So its text is shown only when
/// every number in it can be found among the facts it was given, the text our own writer made of them, or the
/// question asked; one that cannot, and the reader gets our own text instead.
///
/// A number may be rounded the way people round when they speak: 12 345,67 said as 12 346 or 12 345, 37,48 hours as
/// 37,5. Anything further from the source — «about 12 300», «12,3 thousand» — does not pass, and the cost of that is
/// only that our own words are shown.
/// </remarks>
public static partial class ModelNumbers
{
    /// <summary>Whether every number in <paramref name="said"/> is found among those in <paramref name="sources"/>.</summary>
    public static bool Agree(string said, params string[] sources)
    {
        var known = sources.SelectMany(In).ToHashSet();

        foreach (var number in In(said))
        {
            if (known.Contains(number)) continue;

            if (!known.Any(source => Rounded(source, number))) return false;
        }

        return true;
    }

    /// <summary>Whether <paramref name="said"/> is <paramref name="source"/> as a person would round it in speech.</summary>
    private static bool Rounded(decimal source, decimal said)
        => said == Math.Round(source, 0, MidpointRounding.AwayFromZero)
            || said == Math.Round(source, 1, MidpointRounding.AwayFromZero)
            || said == Math.Round(source, 2, MidpointRounding.AwayFromZero)
            || said == Math.Truncate(source);

    /// <summary>
    /// Every number in a text, without its sign, as a decimal. Thousands parted by a space of any width, a comma or a
    /// point before the fraction, and a date written as 03.12 or 03.12.2026 read as its day, month and year rather
    /// than as 3,12.
    /// </summary>
    public static IEnumerable<decimal> In(string text)
    {
        // Every space a formatter puts between thousands is an ordinary one here.
        var plain = Spaces().Replace(text, " ");

        foreach (Match date in Dates().Matches(plain))
        {
            int day = int.Parse(date.Groups["day"].Value, CultureInfo.InvariantCulture);
            int month = int.Parse(date.Groups["month"].Value, CultureInfo.InvariantCulture);

            if (day is < 1 or > 31 || month is < 1 or > 12) continue;

            yield return day;
            yield return month;

            if (date.Groups["year"].Success)
                yield return int.Parse(date.Groups["year"].Value, CultureInfo.InvariantCulture);

            plain = plain.Remove(date.Index, date.Length).Insert(date.Index, new string(' ', date.Length));
        }

        foreach (Match number in Numbers().Matches(plain))
        {
            var whole = number.Groups["whole"].Value.Replace(" ", "");
            var fraction = number.Groups["fraction"].Success ? $".{number.Groups["fraction"].Value}" : "";

            if (decimal.TryParse(whole + fraction, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
                yield return value;
        }
    }

    [GeneratedRegex("[    ]")]
    private static partial Regex Spaces();

    /// <summary>«03.12» and «03.12.2026», standing apart from other digits.</summary>
    [GeneratedRegex(@"(?<![\d.,])(?<day>\d{1,2})\.(?<month>\d{2})(?:\.(?<year>\d{4}))?(?![\d.,]*\d)")]
    private static partial Regex Dates();

    /// <summary>«12 345,67», «12345.67», «37,5», «4».</summary>
    [GeneratedRegex(@"(?<!\d)(?<whole>\d{1,3}(?: \d{3})+|\d+)(?:[.,](?<fraction>\d+))?(?!\d)")]
    private static partial Regex Numbers();
}
