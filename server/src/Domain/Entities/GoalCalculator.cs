namespace Shifter.Domain.Entities;

/// <summary>Which goal applies to a stretch of time, and what it is worth over it.</summary>
public static class GoalCalculator
{
    /// <summary>Largest first: a range that is a whole year is read by a yearly goal before twelve monthly ones.</summary>
    private static readonly GoalPeriod[] Largest = [GoalPeriod.Year, GoalPeriod.Month, GoalPeriod.Week, GoalPeriod.Day];

    /// <summary>The period a date falls in, as an inclusive pair.</summary>
    public static (DateOnly From, DateOnly To) PeriodFor(GoalPeriod period, DateOnly date)
        => period switch
        {
            GoalPeriod.Day => (date, date),
            // Monday-first, matching how the rest of the app counts a week.
            GoalPeriod.Week => Week(date),
            GoalPeriod.Month => (
                new DateOnly(date.Year, date.Month, 1),
                new DateOnly(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month))),
            _ => (new DateOnly(date.Year, 1, 1), new DateOnly(date.Year, 12, 31)),
        };

    /// <summary>The goal that governs <paramref name="date"/>, or null when none does.</summary>
    public static Goal? ResolveFor(IEnumerable<Goal> goals, GoalPeriod period, DateOnly date)
    {
        var (from, to) = PeriodFor(period, date);

        return GoalIn(goals, period, from, to);
    }

    /// <summary>The goal of a kind for one block of time: the one pinned to a date inside it, else the standing one.</summary>
    // Any date inside the block names it, so a client may send the first of
    // the month or the day the user happened to be looking at, and both mean
    // the same period. A block of seven days from a Wednesday holds exactly one
    // Monday, the date a weekly goal is pinned to.
    public static Goal? GoalIn(IEnumerable<Goal> goals, GoalPeriod period, DateOnly from, DateOnly to)
    {
        Goal? standing = null;

        foreach (Goal goal in goals)
        {
            if (goal.Period != period) continue;

            if (goal.Anchor is DateOnly anchor)
            {
                if (anchor >= from && anchor <= to) return goal;

                continue;
            }

            standing = goal;
        }

        return standing;
    }

    /// <summary>What goals of one kind ask for across a range, or null where the range is not whole blocks of that kind or a block has no goal.</summary>
    // The web and the phone hold this same rule in shared/goals/goal-target.ts,
    // and all three run shared/goals/goal-target.cases.json. A range is cut into
    // whole blocks (days, seven days from its first, calendar months, calendar
    // years); each block takes its own goal and the range asks for their sum.
    // Three months with December pinned higher are two standing months and
    // December's own, not December's three times over.
    public static GoalTarget? TargetOver(IEnumerable<Goal> goals, GoalPeriod period, DateOnly from, DateOnly to)
    {
        if (Blocks(period, from, to) is not { } blocks) return null;

        Goal[] list = goals as Goal[] ?? goals.ToArray();
        decimal target = 0m;
        Goal? only = null;
        bool mixed = false;

        foreach (var (start, end) in blocks)
        {
            if (GoalIn(list, period, start, end) is not Goal goal) return null;

            target += goal.Amount;
            mixed |= only is not null && !ReferenceEquals(only, goal);
            only ??= goal;
        }

        return new GoalTarget(period, target, mixed ? null : only);
    }

    /// <summary>The goal that governs a range and what it asks for over it: the largest kind the range divides into that has a target.</summary>
    public static GoalTarget? ActiveOver(IEnumerable<Goal> goals, DateOnly from, DateOnly to)
    {
        Goal[] list = goals as Goal[] ?? goals.ToArray();

        foreach (GoalPeriod period in Largest)
        {
            if (TargetOver(list, period, from, to) is GoalTarget found) return found;
        }

        return null;
    }

    /// <summary>The range as whole blocks of one kind, or null where it does not divide into them.</summary>
    private static List<(DateOnly From, DateOnly To)>? Blocks(GoalPeriod period, DateOnly from, DateOnly to)
    {
        if (from > to) return null;

        var blocks = new List<(DateOnly, DateOnly)>();

        switch (period)
        {
            case GoalPeriod.Day:
            case GoalPeriod.Week:
                int length = period == GoalPeriod.Day ? 1 : 7;

                if ((to.DayNumber - from.DayNumber + 1) % length != 0) return null;

                for (DateOnly day = from; day <= to; day = day.AddDays(length))
                    blocks.Add((day, day.AddDays(length - 1)));

                return blocks;

            case GoalPeriod.Month:
                if (from.Day != 1 || to.Day != DateTime.DaysInMonth(to.Year, to.Month)) return null;

                for (DateOnly month = from; month <= to; month = month.AddMonths(1))
                    blocks.Add(PeriodFor(GoalPeriod.Month, month));

                return blocks;

            default:
                if (from.Month != 1 || from.Day != 1 || to.Month != 12 || to.Day != 31) return null;

                for (DateOnly year = from; year <= to; year = year.AddYears(1))
                    blocks.Add(PeriodFor(GoalPeriod.Year, year));

                return blocks;
        }
    }

    private static (DateOnly, DateOnly) Week(DateOnly date)
    {
        int offset = ((int)date.DayOfWeek + 6) % 7;
        DateOnly start = date.AddDays(-offset);

        return (start, start.AddDays(6));
    }
}

/// <summary>What goals ask for over a range: the kind that governs it, the sum of its blocks, and the one goal covering every block where there is one.</summary>
public sealed record GoalTarget(GoalPeriod Period, decimal Target, Goal? Goal);
