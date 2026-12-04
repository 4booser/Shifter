using System.Globalization;
using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>Weekly and monthly wages, which belong to the period they cover and not to any one shift in it.</summary>
public static class PeriodSalary
{
    /// <summary>A weekly or monthly wage is earned once per period, however many shifts fall inside it.</summary>
    private static (int ShiftId, int Year, int Slot) SlotOf(DayShift entry, DateOnly date)
    {
        DateTime moment = date.ToDateTime(TimeOnly.MinValue);

        return entry.SalaryPeriod == SalaryPeriod.Week
            ? (entry.ShiftId, ISOWeek.GetYear(moment), ISOWeek.GetWeekOfYear(moment))
            : (entry.ShiftId, date.Year, date.Month);
    }

    /// <summary>The whole range's share of its weekly and monthly wages: the only correct way to count one, and there is more…</summary>
    public static decimal Total(Day[] days, bool workedOnly, Day[]? around = null, DateOnly? today = null)
        => ByPlace(days, workedOnly, around, today).Values.Sum();

    /// <summary>The days a range's wages and overtime depend on: every calendar month and every ISO week it touches.</summary>
    // Whoever asks what a range
    // of days came to has to hand over the days around it as well, and the
    // callers that measured that margin for themselves each measured it
    // differently: a week either side is enough for a range that opens on the
    // first of a month and closes on the last, and for no other.
    public static (DateOnly From, DateOnly To) ContextOf(DateOnly from, DateOnly to)
    {
        DateOnly monthStart = new(from.Year, from.Month, 1);
        DateOnly monthEnd = new DateOnly(to.Year, to.Month, 1).AddMonths(1).AddDays(-1);

        // A week reaches at most six days past either end of a month.
        return (monthStart.AddDays(-7), monthEnd.AddDays(7));
    }

    /// <summary>Weekly and monthly wages, counted once per period they cover and attributed to the place that owes them.</summary>
    // The chronicle needs each place's share of the period wages, and
    // reimplementing the split there would fork the one formula this
    // guard-tested file owns.
    /// <remarks>What was earned in a period still running is shared between the shifts worked in it and the shifts still
    /// planned on its remaining days, from today on. Shared between the worked ones alone, the first shift of a month was
    /// worth the whole month's wage and "earned so far" read the full salary on the 2nd. A shift planned on a day already
    /// past and never worked is not part of that count. A finished period has no remaining days, so it is shared between
    /// the shifts worked in it, as it always was. The planned reading, over every shift, is unchanged: the whole wage
    /// less what is earned is what is still ahead.</remarks>
    public static Dictionary<int, decimal> ByPlace(
        Day[] days,
        bool workedOnly,
        Day[]? around = null,
        DateOnly? today = null)
    {
        Dictionary<int, decimal> byPlace = [];

        if (days.Length == 0) return byPlace;

        // Which shifts the earned share is divided between: the worked ones,
        // and where a today is known, the ones still ahead of it as well.
        bool Divides(DayShift entry, DateOnly date)
            => !workedOnly || entry.Worked || (today is DateOnly now && date >= now);

        // How many days of each period were worked, counted over a window
        // wider than the range. A salary is earned across the whole month, so
        // ten days of it are worth ten days' share — asking for the first
        // third of August and being told the whole month's wage is the one
        // place in the app where the answer depended on where you drew the
        // line, and two adjacent ranges added up to twice the truth.
        Dictionary<(int, int, int), int> inPeriod = [];

        foreach (Day day in around ?? days)
        {
            foreach (DayShift entry in day.Shifts ?? [])
            {
                if (!entry.IsPeriodSalary) continue;
                if (!Divides(entry, day.Date)) continue;

                var key = SlotOf(entry, day.Date);

                inPeriod[key] = inPeriod.GetValueOrDefault(key) + 1;
            }
        }

        foreach (Day day in days)
        {
            foreach (DayShift entry in day.Shifts ?? [])
            {
                if (!entry.IsPeriodSalary) continue;
                if (workedOnly && !entry.Worked) continue;

                var slot = SlotOf(entry, day.Date);

                // The day's share of its period's wage. Days worked in the
                // period, not calendar days: a month with five shifts in it
                // pays the salary over those five, so any range containing
                // them adds up to the salary and no range containing none of
                // them claims a penny of it. A month still running counts the
                // shifts still ahead in it too, so its shares grow evenly.
                int worked = inPeriod.GetValueOrDefault(slot);

                if (worked <= 0) continue;

                int place = entry.Shift?.LocationId ?? 0;

                byPlace[place] = byPlace.GetValueOrDefault(place)
                    + (entry.SalaryAmount ?? 0m) / worked;
            }
        }

        return byPlace;
    }
}
