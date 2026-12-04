using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>What a day's tips owe support staff, and what a pooled day hands the person.</summary>
public static class TipOutRule
{
    /// <summary>The day's tip-out: each place's own line, rounded on its own, added up.</summary>
    public static decimal For(Day day, Dictionary<int, Location> locations)
        => DaySplit.Of(day, locations).TipOutByPlace(locations).Values.Sum();

    /// <summary>The person's cut of the day's pool, or null when nothing on the day is pooled.</summary>
    public static decimal? PooledTips(IEnumerable<DayShift> shifts, decimal? pool)
    {
        if (pool is not decimal amount || amount <= 0m) return null;

        decimal[] shares = shifts
            .Where(shift => shift.TipSource == TipSource.Pool && shift.TipPoolPercent > 0m)
            .Select(shift => shift.TipPoolPercent!.Value)
            .ToArray();

        if (shares.Length == 0) return null;

        return Kopecks.Round(amount * shares.Sum() / 100m);
    }
}
