namespace Shifter.Domain.Entities;

/// <summary>Night and public-holiday premiums: the two extras Ukrainian hospitality actually pays and nobody counts by…</summary>
public static class PremiumCalculator
{
    /// <summary>Hours of a shift that fall inside the night window.</summary>
    public static double Span(TimeOnly start, TimeOnly end)
    {
        double minutes = end.ToTimeSpan().TotalMinutes - start.ToTimeSpan().TotalMinutes;

        if (minutes <= 0) minutes += 24 * 60;

        return minutes / 60;
    }

    public static double NightHours(TimeOnly start, TimeOnly end, TimeOnly from, TimeOnly to)
    {
        var shiftStart = start.ToTimeSpan().TotalMinutes;
        var shiftEnd = end.ToTimeSpan().TotalMinutes;

        if (shiftEnd <= shiftStart) shiftEnd += 24 * 60; // past midnight

        var windowStart = from.ToTimeSpan().TotalMinutes;
        var windowEnd = to.ToTimeSpan().TotalMinutes;

        if (windowEnd <= windowStart) windowEnd += 24 * 60;

        double minutes = 0;

        // Yesterday's window can still cover this morning, and tomorrow's can
        // cover an overnight shift — three copies cover every real case.
        for (var day = -1; day <= 1; day++)
        {
            var offset = day * 24 * 60;
            var overlapStart = Math.Max(shiftStart, windowStart + offset);
            var overlapEnd = Math.Min(shiftEnd, windowEnd + offset);

            if (overlapEnd > overlapStart) minutes += overlapEnd - overlapStart;
        }

        return Math.Round(minutes / 60, 4);
    }

    /// <summary>Hours of a shift that fall on public-holiday days, counting the day it starts and the day it runs into.</summary>
    /// <remarks>An end at or before the start runs into the next day, as it does for the night window, but an end at exactly
    /// midnight leaves the next day untouched: 10:00–00:00 before a holiday has no minute on it.</remarks>
    public static double HolidayHours(TimeOnly start, TimeOnly end, bool startDayIsHoliday, bool nextDayIsHoliday)
    {
        var (shiftStart, shiftEnd) = Minutes(start, end);

        return Math.Round(HolidayMinutes(shiftStart, shiftEnd, startDayIsHoliday, nextDayIsHoliday) / 60, 4);
    }

    /// <summary>Hours of a shift that are both inside the night window and on a public-holiday day.</summary>
    public static double NightHoursOnHoliday(
        TimeOnly start,
        TimeOnly end,
        TimeOnly from,
        TimeOnly to,
        bool startDayIsHoliday,
        bool nextDayIsHoliday)
    {
        var (shiftStart, shiftEnd) = Minutes(start, end);

        var windowStart = from.ToTimeSpan().TotalMinutes;
        var windowEnd = to.ToTimeSpan().TotalMinutes;

        if (windowEnd <= windowStart) windowEnd += 24 * 60;

        double minutes = 0;

        for (var day = -1; day <= 1; day++)
        {
            var offset = day * 24 * 60;
            var overlapStart = Math.Max(shiftStart, windowStart + offset);
            var overlapEnd = Math.Min(shiftEnd, windowEnd + offset);

            if (overlapEnd > overlapStart)
                minutes += HolidayMinutes(overlapStart, overlapEnd, startDayIsHoliday, nextDayIsHoliday);
        }

        return Math.Round(minutes / 60, 4);
    }

    /// <summary>A shift as minutes from the start of the day it begins on, wrapping past midnight.</summary>
    private static (double Start, double End) Minutes(TimeOnly start, TimeOnly end)
    {
        var shiftStart = start.ToTimeSpan().TotalMinutes;
        var shiftEnd = end.ToTimeSpan().TotalMinutes;

        if (shiftEnd <= shiftStart) shiftEnd += 24 * 60;

        return (shiftStart, shiftEnd);
    }

    /// <summary>How much of a stretch of minutes, counted from the start of the first day, lies on a holiday day.</summary>
    private static double HolidayMinutes(double start, double end, bool firstDay, bool secondDay)
    {
        const double Day = 24 * 60;

        double minutes = 0;

        if (firstDay) minutes += Math.Max(0, Math.Min(end, Day) - Math.Max(start, 0));
        if (secondDay) minutes += Math.Max(0, Math.Min(end, 2 * Day) - Math.Max(start, Day));

        return minutes;
    }

    /// <summary>What the two premiums add to one shift.</summary>
    /// <remarks>The holiday rate is paid on the hours that fall on the holiday, and where it is paid it replaces the night
    /// rate rather than stacking on it — but only for the hours they share. A night hour on an ordinary day keeps its
    /// night rate even when the same shift crossed into or out of a holiday.</remarks>
    public static decimal Extra(
        double nightHours,
        double holidayHours,
        double nightHoursOnHoliday,
        decimal hourlyRate,
        decimal nightMultiplier,
        decimal holidayMultiplier)
    {
        if (hourlyRate <= 0) return 0m;

        decimal extra = 0m;
        double nightPaid = nightHours;

        if (holidayMultiplier > 1m && holidayHours > 0)
        {
            extra += (decimal)holidayHours * hourlyRate * (holidayMultiplier - 1m);
            nightPaid = Math.Max(0, nightHours - nightHoursOnHoliday);
        }

        if (nightMultiplier > 1m && nightPaid > 0)
            extra += (decimal)nightPaid * hourlyRate * (nightMultiplier - 1m);

        return extra;
    }
}
