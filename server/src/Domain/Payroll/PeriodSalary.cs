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

    /// <summary>The wage still ahead in a range: the shares of its planned shifts, per place.</summary>
    /// <remarks>Where a period has anything to share its earned wage between, the planned shifts still ahead in it take
    /// their shares of that same division, so the earned and the ahead of any range never overlap and neither is ever
    /// below zero; a shift planned on a day already past and never worked is in neither. A period with nothing worked
    /// and nothing ahead — a month gone by with its shifts never ticked — has earned nothing yet, and its whole wage is
    /// still to come over the shifts planned in it. Read over every shift instead, less the earned, a slice of a running
    /// month that held more worked shifts than its share of the month came out negative.</remarks>
    public static Dictionary<int, decimal> Ahead(Day[] days, Day[]? around, DateOnly today)
        => ByDay(days, workedOnly: true, around, today, ahead: true)
            .GroupBy(pair => pair.Key.Place)
            .ToDictionary(group => group.Key, group => group.Sum(pair => pair.Value));

    /// <summary>Each day's share of the weekly and monthly wages, per place, in whole kopecks.</summary>
    /// <remarks>A period's wage is shared out between the shifts it is divided between in whole kopecks: a month of
    /// 30 000 over 23 shifts is 23 shares that add up to 30 000 exactly, and any range of its days, a week, a month or
    /// a year, is the sum of its days' shares. Rounded once per range instead, a year could come out a kopeck off the
    /// twelve months it is made of.</remarks>
    /// <param name="ahead">With <paramref name="workedOnly"/>, the shares of the planned shifts still ahead rather
    /// than of the worked ones.</param>
    public static Dictionary<(DateOnly Date, int Place), decimal> ByDay(
        Day[] days,
        bool workedOnly,
        Day[]? around = null,
        DateOnly? today = null,
        bool ahead = false)
    {
        Dictionary<(DateOnly Date, int Place), decimal> byDay = [];

        if (days.Length == 0) return byDay;

        // Which shifts the earned share is divided between: the worked ones,
        // and where a today is known, the ones still ahead of it as well.
        bool Divides(DayShift entry, DateOnly date)
            => !workedOnly || entry.Worked || (today is DateOnly now && date >= now);

        // The salaried shifts of a day, each named by the day, the template and
        // how many of that template came before it on the day: the days of the
        // range and the days around it are read apart, and this is what tells
        // one shift of both readings for the same one.
        IEnumerable<(DayShift Entry, (DateOnly, int, int) Key)> Salaried(Day day)
        {
            Dictionary<int, int> seen = [];

            foreach (DayShift entry in (day.Shifts ?? []).OrderBy(entry => entry.Id))
            {
                if (!entry.IsPeriodSalary) continue;

                int nth = seen[entry.ShiftId] = seen.GetValueOrDefault(entry.ShiftId) + 1;

                yield return (entry, (day.Date, entry.ShiftId, nth));
            }
        }

        // Each shift's share of its period's wage, divided between the shifts
        // of the period the rule picks. Counted over a window wider than the
        // range: a salary is earned across the whole month, so ten days of it
        // are worth ten days' share — asking for the first third of August
        // and being told the whole month's wage is the one place in the app
        // where the answer depended on where you drew the line, and two
        // adjacent ranges added up to twice the truth.
        //
        // Shifts in the period, not calendar days: a month with five shifts in
        // it pays the salary over those five, so any range containing them adds
        // up to the salary and no range containing none of them claims a penny
        // of it. A month still running counts the shifts still ahead in it too,
        // so its shares grow evenly.
        //
        // Each share is what the period's wage up to and including its shift
        // rounds to, less what it rounded to up to the shift before. The
        // shares are whole kopecks, the period's add up to its wage rounded,
        // and the shifts of any run of days — the first week, the days before
        // today — add up to their exact part of it rounded, never a kopeck
        // more for being early in the month.
        (Dictionary<(DateOnly, int, int), decimal> Shares, HashSet<(int, int, int)> Slots) Divide(
            Func<DayShift, DateOnly, bool> divides)
        {
            Dictionary<(int, int, int), List<((DateOnly, int, int) Key, decimal Amount)>> inPeriod = [];

            foreach (Day day in (around ?? days).OrderBy(day => day.Date))
            {
                foreach (var (entry, key) in Salaried(day))
                {
                    if (!divides(entry, day.Date)) continue;

                    var slot = SlotOf(entry, day.Date);

                    if (!inPeriod.TryGetValue(slot, out var shifts)) inPeriod[slot] = shifts = [];

                    shifts.Add((key, entry.SalaryAmount ?? 0m));
                }
            }

            Dictionary<(DateOnly, int, int), decimal> shares = [];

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

            return (shares, [.. inPeriod.Keys]);
        }

        var (earned, sharing) = Divide(Divides);

        // A period nobody has worked or planned ahead in shares its wage over
        // every shift planned in it, all of it still to come.
        var (whole, _) = ahead ? Divide((_, _) => true) : ([], []);

        foreach (Day day in days)
        {
            foreach (var (entry, key) in Salaried(day))
            {
                decimal share;

                if (!workedOnly)
                {
                    if (!earned.TryGetValue(key, out share)) continue;
                }
                else if (!ahead)
                {
                    if (!entry.Worked || !earned.TryGetValue(key, out share)) continue;
                }
                else
                {
                    if (entry.Worked) continue;

                    bool shared = sharing.Contains(SlotOf(entry, day.Date));

                    if (!(shared ? earned : whole).TryGetValue(key, out share)) continue;
                }

                var at = (day.Date, entry.Shift?.LocationId ?? 0);

                byDay[at] = byDay.GetValueOrDefault(at) + share;
            }
        }

        return byDay;
    }
}
