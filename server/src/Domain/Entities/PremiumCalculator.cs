namespace Shifter.Domain.Entities;

/// <summary>Night and public-holiday premiums: the two extras Ukrainian hospitality actually pays and nobody counts by…</summary>
/// <remarks>Every count here finds the stretches of the shift in wall hours — the night window and the holiday day are
/// wall-clock rules — and measures each stretch on the shift's <see cref="ShiftClock"/>, so on the nights the clocks
/// change the night and holiday hours are real hours, the same hours the shift is paid for. A default clock is the wall
/// itself.</remarks>
public static class PremiumCalculator
{
    private const double Day = 24 * 60;

    /// <summary>The real length of a shift, in hours.</summary>
    public static double Span(TimeOnly start, TimeOnly end, ShiftClock clock = default)
    {
        var (from, to) = ShiftClock.Wall(start, end);

        return clock.Minutes(from, to) / 60;
    }

    /// <summary>Hours of a shift that fall inside the night window.</summary>
    public static double NightHours(TimeOnly start, TimeOnly end, TimeOnly from, TimeOnly to, ShiftClock clock = default)
    {
        var (shiftStart, shiftEnd) = ShiftClock.Wall(start, end);

        double minutes = 0;

        foreach (var (overlapStart, overlapEnd) in NightStretches(shiftStart, shiftEnd, from, to))
            minutes += clock.Minutes(overlapStart, overlapEnd);

        return Math.Round(minutes / 60, 4);
    }

    /// <summary>Hours of a shift that fall on public-holiday days, counting the day it starts and the day it runs into.</summary>
    /// <remarks>An end at or before the start runs into the next day, as it does for the night window, but an end at exactly
    /// midnight leaves the next day untouched: 10:00–00:00 before a holiday has no minute on it.</remarks>
    public static double HolidayHours(
        TimeOnly start,
        TimeOnly end,
        bool startDayIsHoliday,
        bool nextDayIsHoliday,
        ShiftClock clock = default)
    {
        var (shiftStart, shiftEnd) = ShiftClock.Wall(start, end);

        return Math.Round(HolidayMinutes(shiftStart, shiftEnd, startDayIsHoliday, nextDayIsHoliday, clock) / 60, 4);
    }

    /// <summary>Hours of a shift that are both inside the night window and on a public-holiday day.</summary>
    public static double NightHoursOnHoliday(
        TimeOnly start,
        TimeOnly end,
        TimeOnly from,
        TimeOnly to,
        bool startDayIsHoliday,
        bool nextDayIsHoliday,
        ShiftClock clock = default)
    {
        var (shiftStart, shiftEnd) = ShiftClock.Wall(start, end);

        double minutes = 0;

        foreach (var (overlapStart, overlapEnd) in NightStretches(shiftStart, shiftEnd, from, to))
            minutes += HolidayMinutes(overlapStart, overlapEnd, startDayIsHoliday, nextDayIsHoliday, clock);

        return Math.Round(minutes / 60, 4);
    }

    /// <summary>The stretches of a shift, in wall minutes from the start of its first day, that lie in the night window.</summary>
    private static IEnumerable<(double Start, double End)> NightStretches(
        double shiftStart,
        double shiftEnd,
        TimeOnly from,
        TimeOnly to)
    {
        var windowStart = from.ToTimeSpan().TotalMinutes;
        var windowEnd = to.ToTimeSpan().TotalMinutes;

        if (windowEnd <= windowStart) windowEnd += Day;

        // Yesterday's window can still cover this morning, and tomorrow's can
        // cover an overnight shift — three copies cover every real case.
        for (var day = -1; day <= 1; day++)
        {
            var offset = day * Day;
            var overlapStart = Math.Max(shiftStart, windowStart + offset);
            var overlapEnd = Math.Min(shiftEnd, windowEnd + offset);

            if (overlapEnd > overlapStart) yield return (overlapStart, overlapEnd);
        }
    }

    /// <summary>How much of a stretch of wall minutes, counted from the start of the first day, lies on a holiday day,
    /// measured on the clock.</summary>
    private static double HolidayMinutes(double start, double end, bool firstDay, bool secondDay, ShiftClock clock)
    {
        double minutes = 0;

        if (firstDay && Math.Min(end, Day) > Math.Max(start, 0))
            minutes += clock.Minutes(Math.Max(start, 0), Math.Min(end, Day));

        if (secondDay && Math.Min(end, 2 * Day) > Math.Max(start, Day))
            minutes += clock.Minutes(Math.Max(start, Day), Math.Min(end, 2 * Day));

        return minutes;
    }

    /// <summary>What the two premiums add to one shift.</summary>
    /// <remarks>
    /// The holiday rate is paid on the hours that fall on the holiday and the night rate on the night hours, each on the
    /// base rate. Where the two meet, a place decides: with <paramref name="stack"/> both are paid, as the Ukrainian Labour
    /// Code has it (night pay is owed on top of the doubled holiday pay); without it the holiday rate replaces the night
    /// rate on the hours they share, the rule every place was priced by before it could choose. A night hour on an
    /// ordinary day keeps its night rate either way, even when the same shift crossed into or out of a holiday.
    /// </remarks>
    public static decimal Extra(
        double nightHours,
        double holidayHours,
        double nightHoursOnHoliday,
        decimal hourlyRate,
        decimal nightMultiplier,
        decimal holidayMultiplier,
        bool stack = false)
    {
        if (hourlyRate <= 0) return 0m;

        decimal extra = 0m;
        double nightPaid = NightPaid(nightHours, holidayHours, nightHoursOnHoliday, holidayMultiplier, stack);

        if (holidayMultiplier > 1m && holidayHours > 0)
            extra += (decimal)holidayHours * hourlyRate * (holidayMultiplier - 1m);

        if (nightMultiplier > 1m && nightPaid > 0)
            extra += (decimal)nightPaid * hourlyRate * (nightMultiplier - 1m);

        return extra;
    }

    /// <summary>The night hours that earn the night rate: all of them, less the ones a holiday rate replaced.</summary>
    public static double NightPaid(
        double nightHours,
        double holidayHours,
        double nightHoursOnHoliday,
        decimal holidayMultiplier,
        bool stack)
        => !stack && holidayMultiplier > 1m && holidayHours > 0
            ? Math.Max(0, nightHours - nightHoursOnHoliday)
            : nightHours;
}
