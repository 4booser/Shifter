using System.Globalization;
using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>Extra owed for hours past a place's weekly threshold.</summary>
public static class OvertimeRule
{
    // Used for shifts with no place of work attached.
    public const double DefaultHours = 40;
    public const decimal DefaultMultiplier = 1.5m;

    /// <summary>The hours past the threshold and what they add, per place, for the worked days between from and to.</summary>
    /// <param name="days">Whole weeks around the range, so the threshold is reached where it really is.</param>
    /// <remarks>What each day adds at each place is rounded to the kopeck on its own and the range adds those up, so
    /// a range is the sum of its days and a year the sum of its months.</remarks>
    public static Dictionary<int, (double Hours, decimal Extra)> ByPlace(
        Day[] days,
        Dictionary<int, Location> locations,
        DateOnly? from = null,
        DateOnly? to = null)
    {
        Dictionary<int, (double Hours, decimal Extra)> byPlace = [];

        foreach (var ((_, place), (hours, extra)) in ByDay(days, locations, from, to))
        {
            var (hoursSoFar, extraSoFar) = byPlace.GetValueOrDefault(place);

            byPlace[place] = (hoursSoFar + hours, extraSoFar + extra);
        }

        return byPlace;
    }

    /// <summary>The overtime of each worked day between from and to, per place, what it adds rounded to the kopeck.</summary>
    /// <remarks>The day an hour goes past the week's threshold is the day it is owed on: the shift that crossed the
    /// line carries the part past it, and every shift after it in the week carries all of its hours.</remarks>
    /// <param name="days">Whole weeks around the range, so the threshold is reached where it really is.</param>
    public static Dictionary<(DateOnly Date, int Place), (double Hours, decimal Extra)> ByDay(
        Day[] days,
        Dictionary<int, Location> locations,
        DateOnly? from = null,
        DateOnly? to = null)
    {
        Dictionary<(DateOnly Date, int Place), (double Hours, decimal Extra)> raw = [];
        var byWeek = days
            .SelectMany(day => (day.Shifts ?? []).Select(entry => (day.Date, entry)))
            .Where(pair => pair.entry.Worked)
            .GroupBy(pair => (
                Location: pair.entry.Shift?.LocationId ?? 0,
                Year: ISOWeek.GetYear(pair.Date.ToDateTime(TimeOnly.MinValue)),
                Week: ISOWeek.GetWeekOfYear(pair.Date.ToDateTime(TimeOnly.MinValue))));

        foreach (var week in byWeek)
        {
            locations.TryGetValue(week.Key.Location, out Location? place);

            // The ?? only catches a place that is absent, not one holding a
            // zero — and places that predate the rule hold exactly that. A
            // threshold of zero makes the first hour of the week overtime and
            // every hour after it, which with the old zero multiplier
            // cancelled the month's pay outright.
            double threshold = place?.OvertimeWeeklyHours is double stated and > 0
                ? stated
                : DefaultHours;
            decimal multiplier = place?.OvertimeMultiplier ?? DefaultMultiplier;

            double running = 0;

            foreach (var (on, entry) in week.OrderBy(pair => pair.Date))
            {
                double hours = entry.PaidDuration.TotalHours;
                double before = running;

                running += hours;

                if (running <= threshold) continue;

                // Only the part of this shift that sits past the line.
                double over = running - Math.Max(before, threshold);

                // The whole week is walked so the threshold is reached where
                // it really is; only the days the caller asked about are
                // reported, or a month would count its neighbours' overtime.
                if (from is DateOnly start && on < start) continue;
                if (to is DateOnly end && on > end) continue;

                // Never below zero. A multiplier under 1 makes the factor
                // negative, and then an overtime hour subtracts an hour's pay
                // and the app reports the loss as what the overtime brought.
                // The form has always refused such a value; rows that predate
                // the rule held one anyway, so the arithmetic refuses it too.
                decimal premium = Math.Max(0m, multiplier - 1m);

                decimal paid = entry.SalaryPeriod == SalaryPeriod.Hour
                    ? (decimal)over * (entry.SalaryAmount ?? 0m) * premium
                    : 0m;

                var (hoursSoFar, extraSoFar) = raw.GetValueOrDefault((on, week.Key.Location));

                raw[(on, week.Key.Location)] = (hoursSoFar + over, extraSoFar + paid);
            }
        }

        return raw.ToDictionary(pair => pair.Key, pair => (pair.Value.Hours, Kopecks.Round(pair.Value.Extra)));
    }
}
