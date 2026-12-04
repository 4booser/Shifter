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
        => ByDay(days, workedOnly, around, today)
            .GroupBy(pair => pair.Key.Place)
            .ToDictionary(group => group.Key, group => group.Sum(pair => pair.Value));

    /// <summary>Each day's share of the weekly and monthly wages, per place, in whole kopecks.</summary>
    /// <remarks>A period's wage is shared out between the shifts it is divided between in whole kopecks: a month of
    /// 30 000 over 23 shifts is 23 shares that add up to 30 000 exactly, and any range of its days, a week, a month or
    /// a year, is the sum of its days' shares. Rounded once per range instead, a year could come out a kopeck off the
    /// twelve months it is made of.</remarks>
    public static Dictionary<(DateOnly Date, int Place), decimal> ByDay(
        Day[] days,
        bool workedOnly,
        Day[]? around = null,
        DateOnly? today = null)
    {
        Dictionary<(DateOnly Date, int Place), decimal> byDay = [];

        if (days.Length == 0) return byDay;

        // Which shifts the earned share is divided between: the worked ones,
        // and where a today is known, the ones still ahead of it as well.
        bool Divides(DayShift entry, DateOnly date)
            => !workedOnly || entry.Worked || (today is DateOnly now && date >= now);

        // The shifts of a day that divide a wage, each named by the day, the
        // template and how many of that template came before it on the day:
        // the days of the range and the days around it are read apart, and
        // this is what tells one shift of both readings for the same one.
        IEnumerable<(DayShift Entry, (DateOnly, int, int) Key)> Dividing(Day day)
        {
            Dictionary<int, int> seen = [];

            foreach (DayShift entry in (day.Shifts ?? []).OrderBy(entry => entry.Id))
            {
                if (!entry.IsPeriodSalary) continue;
                if (!Divides(entry, day.Date)) continue;

                int nth = seen[entry.ShiftId] = seen.GetValueOrDefault(entry.ShiftId) + 1;

                yield return (entry, (day.Date, entry.ShiftId, nth));
            }
        }

        // The shifts of each period, counted over a window wider than the
        // range. A salary is earned across the whole month, so ten days of it
        // are worth ten days' share — asking for the first third of August
        // and being told the whole month's wage is the one place in the app
        // where the answer depended on where you drew the line, and two
        // adjacent ranges added up to twice the truth.
        Dictionary<(int, int, int), List<((DateOnly, int, int) Key, decimal Amount)>> inPeriod = [];

        foreach (Day day in (around ?? days).OrderBy(day => day.Date))
        {
            foreach (var (entry, key) in Dividing(day))
            {
                var slot = SlotOf(entry, day.Date);

                if (!inPeriod.TryGetValue(slot, out var shifts)) inPeriod[slot] = shifts = [];

                shifts.Add((key, entry.SalaryAmount ?? 0m));
            }
        }

        // Each shift's share of its period's wage. Shifts in the period, not
        // calendar days: a month with five shifts in it pays the salary over
        // those five, so any range containing them adds up to the salary and
        // no range containing none of them claims a penny of it. A month
        // still running counts the shifts still ahead in it too, so its
        // shares grow evenly.
        Dictionary<(DateOnly, int, int), decimal> shares = [];

        //
        // Each share is what the period's wage up to and including its shift
        // rounds to, less what it rounded to up to the shift before. The
        // shares are whole kopecks, the period's add up to its wage rounded,
        // and the shifts of any run of days — the first week, the days before
        // today — add up to their exact part of it rounded, never a kopeck
        // more for being early in the month.
        foreach (var shifts in inPeriod.Values)
        {
            decimal exact = 0m;
            decimal rounded = 0m;

            foreach (var (key, amount) in shifts)
            {
                exact += amount / shifts.Count;

                decimal upTo = Kopecks.Round(exact);

                shares[key] = upTo - rounded;
                rounded = upTo;
            }
        }

        foreach (Day day in days)
        {
            foreach (var (entry, key) in Dividing(day))
            {
                if (workedOnly && !entry.Worked) continue;
                if (!shares.TryGetValue(key, out decimal share)) continue;

                var at = (day.Date, entry.Shift?.LocationId ?? 0);

                byDay[at] = byDay.GetValueOrDefault(at) + share;
            }
        }

        return byDay;
    }
}
