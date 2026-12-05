using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>How one day divides between the places worked on it.</summary>
public sealed record DaySplit(
    Dictionary<int, double> Weight,
    double Hours,
    decimal Tips,
    decimal Sales,
    decimal GrossSales,
    decimal Fine,
    /// <summary>The places actually worked today, which is not the same as the places on today.</summary>
    HashSet<int> Worked,
    /// <summary>The one place that takes all of the day's tips, where the places of the day are paid in different
    /// currencies; null where they share them by the hours.</summary>
    int? TipsTo)
{
    public double Total => Weight.Values.Sum();

    public decimal Share(int place)
        => Total <= 0 ? 0m : (decimal)(Weight.GetValueOrDefault(place) / Total);

    /// <summary>The place's share of the day's tips: by the hours, or all or nothing where one place takes them.</summary>
    public decimal TipsShare(int place)
        => TipsTo is int owner ? (place == owner ? 1m : 0m) : Share(place);

    /// <summary>Each place's own rule, on its own share of the day.</summary>
    public decimal TipOut(int place, Dictionary<int, Location> locations)
    {
        if (!locations.TryGetValue(place, out Location? rules)) return 0m;

        decimal share = Share(place);

        return Tips * TipsShare(place) * rules.TipOutOfTipsPercent / 100m
            + GrossSales * share * rules.TipOutOfSalesPercent / 100m;
    }

    /// <summary>Each place's tip-out for the day, rounded to the kopeck on its own.</summary>
    // Every place hands on under its own rule, so each is its own line,
    // and the day and any range are sums of those lines. Rounding the
    // day's sum once and sharing it out instead would hand the odd kopeck
    // of a tie to the same place every day.
    public Dictionary<int, decimal> TipOutByPlace(Dictionary<int, Location> locations)
        => Weight.Keys.ToDictionary(place => place, place => Kopecks.Round(TipOut(place, locations)));

    /// <summary>Each place's deductions for the day: its share of the fine, shared out to the kopeck, and its own meal.</summary>
    // The fine follows the hours, because a fine belongs to the day; the
    // meal belongs to the place and is whole on its own.
    public Dictionary<int, decimal> DeductionsByPlace(Dictionary<int, Location> locations)
    {
        decimal fine = Kopecks.Round(Fine);
        Dictionary<int, decimal> fines = Kopecks.Apportion(
            fine,
            Weight.Keys.ToDictionary(place => place, place => fine * Share(place)));

        return Weight.Keys.ToDictionary(
            place => place,
            place => fines[place]
                + (Worked.Contains(place) && locations.TryGetValue(place, out Location? rules)
                    ? Kopecks.Round(rules.MealDeduction)
                    : 0m));
    }

    /// <summary>How the day divides: by the paid hours of its worked shifts, or where there are none, by the shifts on it.</summary>
    public static DaySplit Of(Day day, Dictionary<int, Location> locations)
    {
        DayShift[] worked = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();

        double hours = worked.Sum(entry => entry.PaidDuration.TotalHours);

        // Hours where there are hours. A day whose worked shifts price by the
        // day, or whose only money is tips on a shift still marked planned,
        // still has to land somewhere — otherwise it stays in the total and
        // disappears from every per-place figure, and the parts stop summing
        // to the whole.
        Dictionary<int, double> weight;
        DayShift[] weighed;

        if (hours > 0)
        {
            weighed = worked;
            weight = worked
                .GroupBy(entry => entry.Shift?.LocationId ?? 0)
                .ToDictionary(group => group.Key, group => group.Sum(e => e.PaidDuration.TotalHours));
        }
        else
        {
            weighed = worked.Length > 0 ? worked : (day.Shifts ?? []).ToArray();

            weight = weighed.Length > 0
                ? weighed
                    .GroupBy(entry => entry.Shift?.LocationId ?? 0)
                    .ToDictionary(group => group.Key, group => (double)group.Count())
                : new Dictionary<int, double> { [0] = 1 };
        }

        return new DaySplit(
            weight,
            hours,
            day.Tips ?? 0m,
            (day.Sales ?? []).Sum(entry => entry.Earned),
            (day.Sales ?? []).Sum(entry => entry.Quantity * entry.UnitPrice),
            day.Deductions ?? 0m,
            worked.Select(entry => entry.Shift?.LocationId ?? 0).ToHashSet(),
            TipsOwner(weighed, weight, locations));
    }

    /// <summary>The place that takes all of the day's tips where its places are paid in different currencies, or null…</summary>
    // The day's tips are one figure with no currency on it. Shared out by the
    // hours between a place paid in euros and one paid in hryvnia, part of
    // the euros would be counted as hryvnia, one to one. So on such a day
    // they go whole to the place of the shift that ended last: tips are
    // written down when the day is closed, and the late shift is the one
    // that takes them. A day whose places share a currency shares its tips
    // by the hours, as it always has.
    private static int? TipsOwner(
        DayShift[] weighed, Dictionary<int, double> weight, Dictionary<int, Location> locations)
    {
        if (weight.Count < 2) return null;

        // No currency is the app's own, the hryvnia.
        string CurrencyOf(int place)
        {
            string code = locations.TryGetValue(place, out Location? rules)
                ? Currencies.Code(rules.Currency)
                : string.Empty;

            return code.Length == 0 ? "UAH" : code;
        }

        if (weight.Keys.Select(CurrencyOf).Distinct().Count() < 2) return null;

        // Ended last; on a tie, started last; on that too, the one entered
        // last, by its row rather than by where it came back in a list read
        // without an order. A shift past midnight ends the next day.
        return weighed
            .Select((entry, index) =>
            {
                TimeOnly start = entry.ActualStart is TimeOnly begin && entry.ActualEnd is TimeOnly
                    ? begin
                    : entry.StartTime;

                return (
                    Place: entry.Shift?.LocationId ?? 0,
                    // On the wall: this orders shifts by when the clock said
                    // they ended, which a change of the clocks does not move.
                    End: start.ToTimeSpan() + entry.WallDuration,
                    Start: start,
                    Id: entry.Id,
                    Index: index);
            })
            .OrderBy(shift => shift.End)
            .ThenBy(shift => shift.Start)
            .ThenBy(shift => shift.Id)
            .ThenBy(shift => shift.Index)
            .Last()
            .Place;
    }
}
