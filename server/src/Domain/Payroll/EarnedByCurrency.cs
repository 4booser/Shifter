using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>What the work of a period came to, a month and a currency at a time: the papers' "earned", which is never one…</summary>
// Tips, the pay of the shifts worked and the share of weekly and monthly
// wages, put under the currency each place is paid in. Two places in two
// currencies are two figures; adding them is the reader's call, at a rate
// they can see, and never a sum made here as if the money were the same.
//
// Narrower than the calendar's earned (Earnings.For): overtime, night and
// holiday premiums, sales, tip-out and deductions are not in it. The tax
// profile and the income statement have always counted it this way, and
// that difference is kept as it was on purpose: putting them on the
// calendar's rule moves sums people have already been shown, which is a
// decision about money of its own and not a part of moving code about.
public static class EarnedByCurrency
{
    /// <summary>One month in one currency.</summary>
    public sealed record Line(string Month, string Currency, int Days, double Hours, decimal Earned, decimal Tips);

    /// <summary>A currency as the papers write it: the code, and the hryvnia for a place or a payment that has none.</summary>
    public static string CurrencyOf(string? code)
    {
        var upper = Currencies.Code(code);

        return upper.Length == 0 ? Currencies.Hryvnia : upper;
    }

    /// <summary>The months of the range, a line per month and currency with work in it.</summary>
    /// <param name="days">The days of the range and the days around it, as far as <see cref="PeriodSalary.ContextOf"/>
    /// reaches: a monthly wage is shared over its whole month.</param>
    /// <param name="places">Every place of the account, archived ones too.</param>
    public static Line[] Of(
        Day[] days, Dictionary<int, Location> places, DateOnly from, DateOnly to, DateOnly today)
    {
        string PlaceCurrency(int place)
            => CurrencyOf(places.TryGetValue(place, out var rules) ? rules.Currency : null);

        var worked = days
            .Where(day => day.Date >= from && day.Date <= to)
            .Where(day => (day.Shifts ?? []).Any(entry => entry.Worked))
            .ToArray();

        // Each place's month, put under the currency the place is paid in.
        // The tips of a day split between places are shared out the way the
        // calendar shares them, which never hands one currency's tips to a
        // place paid in another.
        return days
            .Where(day => day.Date >= from && day.Date <= to)
            .GroupBy(day => day.Date.ToString("yyyy-MM"))
            .SelectMany(month =>
            {
                var workedHere = worked.Where(day => day.Date.ToString("yyyy-MM") == month.Key).ToArray();

                var tips = PlaceTotals.Of(workedHere, places, days, today)
                    .ToDictionary(total => total.LocationId, total => total.Tips);

                // The one correct way to count a weekly or monthly wage, run
                // per month with the surrounding days in view.
                var wages = PeriodSalary.ByPlace([.. month], workedOnly: true, days, today);

                var shifts = workedHere
                    .SelectMany(day => (day.Shifts ?? [])
                        .Where(entry => entry.Worked)
                        .Select(entry => (Day: day.Date, Place: entry.Shift?.LocationId ?? 0, Entry: entry)))
                    .ToArray();

                return shifts.Select(shift => shift.Place)
                    .Concat(tips.Keys)
                    .Concat(wages.Keys)
                    .Distinct()
                    .GroupBy(PlaceCurrency)
                    .Select(currency =>
                    {
                        var mine = currency.ToHashSet();
                        var theirs = shifts.Where(shift => mine.Contains(shift.Place)).ToArray();
                        var tipped = mine.Sum(place => tips.GetValueOrDefault(place));

                        return new Line(
                            month.Key,
                            currency.Key,
                            theirs.Select(shift => shift.Day).Distinct().Count(),
                            Math.Round(theirs.Sum(shift => shift.Entry.PaidDuration.TotalHours), 1),
                            Kopecks.Round(
                                tipped
                                + theirs.Sum(shift => shift.Entry.Pay)
                                + mine.Sum(place => wages.GetValueOrDefault(place))),
                            tipped);
                    });
            })
            .Where(line => line.Days > 0)
            .OrderBy(line => line.Month, StringComparer.Ordinal)
            .ThenBy(line => line.Currency, StringComparer.Ordinal)
            .ToArray();
    }
}
