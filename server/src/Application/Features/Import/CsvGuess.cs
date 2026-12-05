using System.Globalization;
using System.Text.RegularExpressions;

namespace Shifter.Application.Features.Import;

/// <summary>Which way round a date like 03/04/2025 is written: the day first, or the month.</summary>
public enum DateOrder
{
    DayFirst,
    MonthFirst,
}

/// <summary>Which column is which, guessed and then shown to a person for correction.</summary>
public static partial class CsvGuess
{
    /// <summary>The things a row can be understood as. Everything else is ignored.</summary>
    public static readonly string[] Fields =
        ["date", "hours", "earned", "tips", "place", "currency", "note"];

    private static readonly Dictionary<string, string[]> Words = new()
    {
        ["date"] = ["дата", "день", "date", "day", "число"],
        ["hours"] = ["час", "hours", "hrs", "часы", "години", "продолжит"],
        ["earned"] = ["зарплат", "заработ", "зароб", "оплат", "earned", "pay", "wage", "ставка", "сумма", "amount", "salary"],
        ["tips"] = ["чаев", "чайов", "tips", "tip", "типы"],
        // The shift's name stands for the place too: a sheet of shifts names
        // each by the template it was worked under, which is what this column
        // becomes, and the app's own export writes it as «Смена».
        ["place"] = ["мест", "заведен", "place", "venue", "location", "работа", "job", "бар", "точка", "смен", "змін", "shift", "шаблон", "template"],
        ["currency"] = ["валют", "currency"],
        ["note"] = ["замет", "нотатк", "коммент", "note", "comment", "примеч"],
    };

    /// <summary>
    /// Words that make a column about the shift's clock rather than its name:
    /// «Начало смены» and «Shift start» hold times, and taken for the place
    /// they would make a template of every start time in the file.
    /// </summary>
    private static readonly string[] NotAPlace =
        ["начал", "конец", "оконч", "почат", "кінец", "закінч", "start", "end", "time", "врем", "час"];

    /// <summary>A column index per field, or −1 where nothing looked like it.</summary>
    public static Dictionary<string, int> Map(string[] header)
    {
        var lowered = header.Select(name => name.Trim().ToLowerInvariant()).ToArray();
        var taken = new HashSet<int>();

        Dictionary<string, int> map = [];

        // Tips before wages on purpose: "сумма чаевых" contains both "сумма"
        // and "чаев", and of the two readings only one is ever right.
        foreach (var field in new[] { "date", "tips", "hours", "earned", "place", "currency", "note" })
        {
            var found = -1;

            for (var index = 0; index < lowered.Length; index += 1)
            {
                if (taken.Contains(index)) continue;
                if (!Words[field].Any(word => lowered[index].Contains(word))) continue;
                if (field == "place" && NotAPlace.Any(word => lowered[index].Contains(word))) continue;

                found = index;
                break;
            }

            if (found >= 0) taken.Add(found);

            map[field] = found;
        }

        return map;
    }

    /// <summary>
    /// Which way round the dates of a column are written, read from the whole
    /// column rather than from each date alone. One date whose first number is
    /// past twelve settles it as day first, one whose second is past twelve as
    /// month first. A column where no date says either way is read day first,
    /// as everywhere this app is used writes it, and is called ambiguous so
    /// the person can be asked.
    /// </summary>
    public static (DateOrder Order, bool Ambiguous) Order(IEnumerable<string> values)
    {
        var dayFirst = false;
        var monthFirst = false;
        var any = false;

        foreach (var value in values)
        {
            if (TwoNumbersThenYear().Match(value.Trim()) is not { Success: true } match) continue;

            any = true;

            if (int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) > 12) dayFirst = true;
            if (int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) > 12) monthFirst = true;
        }

        // Both at once is a column of mixed writing, which no order reads
        // whole. Day first stays, and the rows it cannot read are said.
        if (monthFirst && !dayFirst) return (DateOrder.MonthFirst, false);

        return (DateOrder.DayFirst, any && !dayFirst && !monthFirst);
    }

    /// <summary>A date in whatever the other app wrote, read day first unless the column says otherwise.</summary>
    public static DateOnly? Date(string value, DateOrder order = DateOrder.DayFirst)
    {
        var text = value.Trim();

        if (text.Length == 0) return null;

        if (YearFirst().Match(text) is { Success: true } iso)
            return Made(Int(iso.Groups[1]), Int(iso.Groups[3]), Int(iso.Groups[4]));

        if (TwoNumbersThenYear().Match(text) is { Success: true } local)
        {
            var (first, second) = (Int(local.Groups[1]), Int(local.Groups[3]));
            var year = Int(local.Groups[4]);

            // Two digits of a year the way .NET reads them: up to 49 is this
            // century, the rest the last.
            if (local.Groups[4].Value.Length == 2) year = CultureInfo.InvariantCulture.Calendar.ToFourDigitYear(year);

            return order == DateOrder.MonthFirst
                ? Made(year, first, second)
                : Made(year, second, first);
        }

        // How Excel keeps a date: days since the end of 1899, with the time
        // of day, where there is one, as the fraction.
        if (Serial().IsMatch(text))
        {
            var days = (int)Math.Floor(double.Parse(text, CultureInfo.InvariantCulture));

            return new DateOnly(1899, 12, 30).AddDays(days);
        }

        foreach (var format in new[] { "dd MMM yyyy", "d MMM yyyy" })
        {
            if (DateOnly.TryParseExact(text, format, CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var parsed))
                return parsed;
        }

        return null;
    }

    /// <summary>A date that exists, or none: the thirty-first of February is a typing slip, not the third of March.</summary>
    private static DateOnly? Made(int year, int month, int day)
        => year is >= 1 and <= 9999 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month)
            ? new DateOnly(year, month, day)
            : null;

    private static int Int(Group group) => int.Parse(group.Value, CultureInfo.InvariantCulture);

    /// <summary>
    /// The length of a day in hours, as a sheet writes it: «8», «8,5», «8.5 ч»
    /// or «8:30». Null where the cell is something else; a number read out of
    /// «8 ч 30 мин» by dropping the letters would be 830.
    /// </summary>
    public static decimal? Hours(string value)
    {
        var text = value.Trim();

        if (Clock().Match(text) is { Success: true } clock)
        {
            var minutes = Int(clock.Groups[2]);
            var seconds = clock.Groups[3].Success ? Int(clock.Groups[3]) : 0;

            if (minutes > 59 || seconds > 59) return null;

            return Int(clock.Groups[1]) + minutes / 60m + seconds / 3600m;
        }

        if (Decimal().Match(text) is { Success: true } number)
            return decimal.Parse(number.Groups[1].Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture);

        return null;
    }

    /// <summary>A currency as a sheet writes it: a code, or one of the signs nobody can mistake.</summary>
    public static string? Currency(string value)
    {
        var text = value.Trim().ToUpperInvariant();

        return text switch
        {
            "" => null,
            "₴" or "ГРН" or "ГРН." or "ГРИВНЯ" or "ГРИВНА" => "UAH",
            "€" or "EURO" or "ЕВРО" or "ЄВРО" => "EUR",
            "$" or "US$" or "ДОЛЛ." or "ДОЛ." => "USD",
            "£" => "GBP",
            "₽" or "РУБ" or "РУБ." => "RUB",
            "ZŁ" or "ZL" => "PLN",
            _ => Money.IsoCurrencies.Contains(text) ? text : null,
        };
    }

    /// <summary>A number in whatever the other app wrote: spaces inside it, a comma for the decimal point, a currency symbol…</summary>
    public static decimal? Number(string value)
    {
        var trimmed = value.Trim();

        // The minus a word processor puts in, and the brackets an
        // accountant's sheet puts round a negative, are both a minus: read as
        // the figure without them, a refund would come in as money earned.
        var negative = trimmed.StartsWith('(') && trimmed.EndsWith(')');

        var text = new string(trimmed
            .Replace('\u2212', '-')
            .Where(letter => char.IsDigit(letter) || letter is '.' or ',' or '-')
            .ToArray());

        // Both marks in one figure: the last is the decimal point and the
        // other groups the thousands, «1,234.56» and «1.234,56» alike.
        if (text.Contains('.') && text.Contains(','))
        {
            var point = Math.Max(text.LastIndexOf('.'), text.LastIndexOf(','));
            var grouping = text[point] == '.' ? ',' : '.';

            text = text.Replace(grouping.ToString(), string.Empty);
        }

        text = text.Replace(',', '.');

        // A stray minus in the middle of a currency string is not a negative
        // number, and "1.234.56" is a thousands separator somebody's export
        // wrote; neither is worth guessing at.
        if (text.Count(letter => letter == '.') > 1) return null;
        if (text.LastIndexOf('-') > 0) return null;

        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)) return null;

        return negative ? -Math.Abs(parsed) : parsed;
    }

    /// <summary>03.04.2025, 3/4/25, 03-04-2025, with a time of day after it or without.</summary>
    [GeneratedRegex(@"^(\d{1,2})([./-])(\d{1,2})\2(\d{4}|\d{2})(?:[ T].*)?$")]
    private static partial Regex TwoNumbersThenYear();

    /// <summary>2025-04-03 and 2025/04/03, with a time of day after it or without.</summary>
    [GeneratedRegex(@"^(\d{4})([./-])(\d{1,2})\2(\d{1,2})(?:[ T].*)?$")]
    private static partial Regex YearFirst();

    [GeneratedRegex(@"^\d{5}(?:\.\d+)?$")]
    private static partial Regex Serial();

    [GeneratedRegex(@"^(\d{1,2}):(\d{2})(?::(\d{2}))?$")]
    private static partial Regex Clock();

    [GeneratedRegex(@"^(\d{1,3}(?:[.,]\d+)?)\s*(?:h|hr|hrs|hours?|ч|час|часа|часов|год|годин|години)?\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex Decimal();
}
