using Shifter.Application.Features.business.DTOs;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

namespace Shifter.Application.Features.business.Services;

/// <summary>The figures the badges are measured against, from the days themselves.</summary>
public static class BadgeFigures
{
    /// <param name="days">Every day the account has.</param>
    /// <param name="parts">Each day's part of the overtime and the period wages over the same days.</param>
    public static BadgeFiguresDto Of(
        Day[] days, Dictionary<int, Location> locations, Dictionary<DateOnly, DayParts> parts)
    {
        int shifts = 0;
        decimal earned = 0m;
        decimal tips = 0m;
        int salesUnits = 0;
        double longestDay = 0;
        int nightShifts = 0;
        int earlyShifts = 0;

        HashSet<DayOfWeek> weekdays = [];
        Dictionary<(int Year, int Month), double> months = [];
        Dictionary<DateOnly, int> weeks = [];
        List<DateOnly> workedDates = [];

        foreach (Day day in days)
        {
            // The day's figures as the calendar shows them, so a badge for
            // money or hours is earned at the number the person can see.
            DayTotals totals = DayTotals.Of(day, locations);
            DayParts? part = parts.GetValueOrDefault(day.Date);

            earned += totals.Earned + (part?.Overtime ?? 0m) + (part?.Salary ?? 0m);
            tips += (Kopecks.Round(day.Tips) ?? 0m) + (Kopecks.Round(day.TipsCash) ?? 0m);
            salesUnits += (day.Sales ?? []).Sum(entry => entry.Quantity);

            DayShift[] worked = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();

            if (worked.Length == 0) continue;

            shifts += worked.Length;
            longestDay = Math.Max(longestDay, totals.Hours);
            workedDates.Add(day.Date);
            weekdays.Add(day.Date.DayOfWeek);

            var month = (day.Date.Year, day.Date.Month);

            months[month] = months.GetValueOrDefault(month) + totals.Hours;

            DateOnly monday = day.Date.AddDays(-(((int)day.Date.DayOfWeek + 6) % 7));

            weeks[monday] = weeks.GetValueOrDefault(monday) + 1;

            foreach (DayShift entry in worked)
            {
                int hour = entry.StartTime.Hour;

                if (hour >= 20 || hour < 4) nightShifts += 1;
                if (hour >= 4 && hour < 7) earlyShifts += 1;
            }
        }

        workedDates.Sort();

        int longestStreak = 0;
        int run = 0;

        for (int index = 0; index < workedDates.Count; index += 1)
        {
            run = index > 0 && workedDates[index - 1].AddDays(1) == workedDates[index] ? run + 1 : 1;
            longestStreak = Math.Max(longestStreak, run);
        }

        return new BadgeFiguresDto(
            shifts,
            earned,
            tips,
            salesUnits,
            longestStreak,
            longestDay,
            months.Count == 0 ? 0 : months.Values.Max(),
            nightShifts,
            earlyShifts,
            weekdays.Count,
            weeks.Count == 0 ? 0 : weeks.Values.Max());
    }
}
