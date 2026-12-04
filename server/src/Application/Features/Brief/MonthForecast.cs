using Shifter.Application.Features.business.DTOs;

namespace Shifter.Application.Features.Brief;

/// <summary>One day as the forecast reads it: what it earned and what is still booked on it.</summary>
public readonly record struct ForecastDay(DateOnly Date, decimal Earned, decimal Planned);

/// <summary>A range projected to its end.</summary>
public sealed record ForecastResult(
    int Elapsed,
    int Remaining,
    /// <summary>The days up to today plus the money no day carries.</summary>
    decimal EarnedSoFar,
    /// <summary>Booked from today on, the wage still to come included.</summary>
    decimal PlannedAhead,
    decimal PerDay,
    decimal Projected)
{
    /// <summary>What is shown: an estimate, so whole money, halves away from zero as the clients round them.</summary>
    public decimal Rounded => Math.Round(Projected, 0, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The one rule for «by the end of the month»: earned so far, plus what is
/// booked from today on, plus the pace so far on the days still empty.
/// </summary>
/// <remarks>
/// The web carries the same rule (web/src/lib/calendar/forecast.ts) and both
/// are held to shared/forecast/forecast.cases.json: a change here is a change
/// in both. The day's summary used to stretch the month's total along a
/// straight line while the tile beside it counted the booked shifts, and one
/// screen showed two sums half as large again as each other.
/// </remarks>
public static class MonthForecast
{
    public static ForecastResult Project(
        IEnumerable<ForecastDay> days,
        DateOnly from,
        DateOnly to,
        DateOnly today,
        IReadOnlySet<DateOnly> away,
        decimal outsideEarned,
        decimal outsidePlanned)
    {
        var byDate = days.GroupBy(day => day.Date).ToDictionary(group => group.Key, group => group.First());

        // Leave and sickness are days nobody was there to earn, not days they
        // earned nothing; one that was paid anyway stays in.
        var all = new List<DateOnly>();

        for (var cursor = from; cursor <= to; cursor = cursor.AddDays(1))
        {
            if (away.Contains(cursor) && !(byDate.TryGetValue(cursor, out var held) && held.Earned > 0)) continue;

            all.Add(cursor);
        }

        var past = all.Where(date => date <= today).ToArray();
        var future = all.Where(date => date > today).ToArray();

        decimal Earned(DateOnly date) => byDate.TryGetValue(date, out var day) ? day.Earned : 0m;
        decimal Planned(DateOnly date) => byDate.TryGetValue(date, out var day) ? day.Planned : 0m;

        var earnedOnDays = past.Sum(Earned);

        // Today counts as still ahead for anything booked on it.
        var plannedAhead = all.Where(date => date >= today).Sum(Planned) + outsidePlanned;

        // The pace is the days' own: a wage arrives with the shifts it is
        // shared between, and is already in what they have booked.
        var perDay = past.Length == 0 ? 0m : earnedOnDays / past.Length;
        var emptyAhead = future.Count(date => Planned(date) == 0m && Earned(date) == 0m);

        var earnedSoFar = earnedOnDays + outsideEarned;

        return new ForecastResult(
            past.Length,
            future.Length,
            earnedSoFar,
            plannedAhead,
            perDay,
            earnedSoFar + plannedAhead + perDay * emptyAhead);
    }

    /// <summary>A range projected from its whole response: its days, the money they do not carry, and its leave.</summary>
    public static ForecastResult Of(DaysDto range, DateOnly from, DateOnly to, DateOnly today)
    {
        var earnedOnDays = range.days.Sum(day => day.earned);
        var plannedOnDays = range.days.Sum(day => day.planned);

        var away = new HashSet<DateOnly>();

        foreach (var item in range.events)
        {
            if (item.kind is not ("vacation" or "sick")) continue;

            for (var cursor = item.start_date; cursor <= item.end_date; cursor = cursor.AddDays(1)) away.Add(cursor);
        }

        return Project(
            range.days.Select(day => new ForecastDay(day.date, day.earned, day.planned)),
            from,
            to,
            today,
            away,
            // Whatever the headline holds beyond its days' own money: the
            // period wage and overtime already earned, and the wage still to come
            // with the shifts booked, which cannot be less than nothing.
            range.total_earned - earnedOnDays,
            Math.Max(0m, range.planned_earned - plannedOnDays));
    }
}
