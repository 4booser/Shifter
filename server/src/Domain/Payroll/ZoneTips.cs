using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>Tips and paid hours in one zone of the floor across a range.</summary>
public sealed record ZoneTotal(
    ShiftZone Zone,
    double Hours,
    decimal Tips,
    /// <summary>Tips per paid hour there — the figure the argument is about.</summary>
    decimal TipsPerHour,
    int Shifts);

/// <summary>Where on the floor the tips came from.</summary>
public static class ZoneTips
{
    /// <summary>Each zone worked in the range, the best-tipping hour first.</summary>
    public static ZoneTotal[] Of(Day[] days)
    {
        // Tips follow the hours inside a day: a night split between the bar
        // and the terrace splits its tips the same way, because that is the
        // only division the data supports and inventing another would be
        // deciding on somebody's behalf which half of the evening earned it.
        //
        // Walked from the days rather than from the flattened placements: a
        // placement does not reliably carry a way back to its day, and a
        // silent zero here would read as "the terrace tips nothing".
        Dictionary<ShiftZone, (double Hours, decimal Tips, int Shifts)> zones = [];

        foreach (Day day in days)
        {
            DayShift[] on = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();
            double dayHours = on.Sum(entry => entry.PaidDuration.TotalHours);

            foreach (DayShift entry in on)
            {
                double hours = entry.PaidDuration.TotalHours;
                decimal share = dayHours <= 0
                    ? 0m
                    : (day.Tips ?? 0m) * (decimal)(hours / dayHours);

                var (had, tips, count) = zones.GetValueOrDefault(entry.Zone);

                zones[entry.Zone] = (had + hours, tips + share, count + 1);
            }
        }

        return zones
            .Select(pair => new ZoneTotal(
                pair.Key,
                Math.Round(pair.Value.Hours, 2),
                Kopecks.Round(pair.Value.Tips),
                pair.Value.Hours <= 0
                    ? 0m
                    : Kopecks.Round(pair.Value.Tips / (decimal)pair.Value.Hours),
                pair.Value.Shifts))
            .OrderByDescending(row => row.TipsPerHour)
            .ToArray();
    }
}
