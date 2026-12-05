namespace Shifter.Domain.Entities;

/// <summary>The wall clock of one date in one zone, read as real time: how long a shift written in wall hours really
/// lasted.</summary>
/// <remarks>
/// A shift is written as wall hours on a date, 22:00–06:00, and on most nights that is eight hours. On the night the
/// clocks go back it is nine, and on the night they go forward it is seven, and the person is paid for the hours they
/// worked, as a timesheet counts them. The wall hours stay what is shown; every hour that is paid or priced is measured
/// here, between the two instants the wall readings name.
///
/// Without a zone the clock is the wall itself, which is what a shift no zone was found for, or one built in a test,
/// gets.
/// </remarks>
public readonly record struct ShiftClock(DateOnly Date, TimeZoneInfo? Zone)
{
    private const double Day = 24 * 60;

    /// <summary>Real minutes between two wall readings, each in minutes from the start of <see cref="Date"/>; the later
    /// one may run into the next day.</summary>
    /// <remarks>Never negative: an edge typed inside the hour the spring change skips reads as later than one just
    /// after it, and the stretch between the two is nothing rather than less than nothing.</remarks>
    public double Minutes(double from, double to)
    {
        if (Zone is null) return to - from;

        DateTime midnight = Date.ToDateTime(TimeOnly.MinValue);

        double real = (Instant(midnight.AddMinutes(to), Zone) - Instant(midnight.AddMinutes(from), Zone)).TotalMinutes;

        return Math.Max(0, real);
    }

    /// <summary>Real time from <paramref name="start"/> to <paramref name="end"/> on this date, an end before the start
    /// running into the next day.</summary>
    /// <remarks>Two equal edges are no time at all, as they always were for a shift: a placement with nothing between its
    /// edges is not a day-long one.</remarks>
    public TimeSpan Between(TimeOnly start, TimeOnly end)
    {
        // The circular difference of two clock readings: what the wall says.
        TimeSpan wall = end - start;

        if (Zone is null || wall == TimeSpan.Zero) return wall;

        DateTime from = Date.ToDateTime(start);
        DateTime to = from + wall;

        TimeSpan real = Instant(to, Zone) - Instant(from, Zone);

        return real < TimeSpan.Zero ? TimeSpan.Zero : real;
    }

    /// <summary>What the wall reads <paramref name="span"/> of real time after <paramref name="start"/> on this date:
    /// where a shift that starts then has to end to last that long.</summary>
    /// <remarks>An end that lands in the first pass of the hour the autumn change repeats reads, like any edge there,
    /// as the second pass, and so runs an hour longer; nothing written as wall hours can say otherwise.</remarks>
    public TimeOnly WallAfter(TimeOnly start, TimeSpan span)
    {
        if (Zone is null) return start.Add(span);

        DateTime end = Instant(Date.ToDateTime(start), Zone) + span;

        return TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(end, Zone));
    }

    /// <summary>A shift as wall minutes from the start of the day it begins on, wrapping past midnight.</summary>
    public static (double From, double To) Wall(TimeOnly start, TimeOnly end)
    {
        double from = start.ToTimeSpan().TotalMinutes;
        double to = end.ToTimeSpan().TotalMinutes;

        if (to <= from) to += Day;

        return (from, to);
    }

    /// <summary>The instant a wall clock reading names, for the two readings a change of the clocks makes awkward.</summary>
    /// <remarks>
    /// The hour skipped in spring never happened, so a reading inside it is taken on the offset from before the jump,
    /// as if the clock had not been moved yet: 03:30 on the Kyiv spring night is 04:30 by the new clock. The hour repeated
    /// in autumn happened twice, so a reading inside it is the later of the two: a shift ending at 03:30 that night is
    /// paid the repeated hour, and the automatic close never calls it over before it really is.
    /// </remarks>
    public static DateTime Instant(DateTime local, TimeZoneInfo zone)
    {
        DateTime wall = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);

        TimeSpan offset = zone.IsInvalidTime(wall)
            ? zone.GetUtcOffset(wall.AddDays(-1))
            : zone.IsAmbiguousTime(wall)
                ? zone.GetAmbiguousTimeOffsets(wall).Min()
                : zone.GetUtcOffset(wall);

        return DateTime.SpecifyKind(wall - offset, DateTimeKind.Utc);
    }
}
