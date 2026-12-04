using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>The fines of a range that share one cause.</summary>
public sealed record FineByReason(string Reason, decimal Amount, int Days);

/// <summary>What is withheld from a day: the fine, and each worked place's meal.</summary>
public static class DeductionRule
{
    /// <summary>The day's deductions: each place's share of the fine and its own meal, added up.</summary>
    public static decimal For(Day day, Dictionary<int, Location> locations)
        => DaySplit.Of(day, locations).DeductionsByPlace(locations).Values.Sum();

    /// <summary>Fines grouped by what caused them, largest first, over a range of days.</summary>
    public static FineByReason[] ByReason(IEnumerable<Day> days)
        => days
            .Where(day => (day.Deductions ?? 0m) > 0m)
            // Blank counts as unsaid. `?? "unsaid"` caught the null and let an
            // empty string through as a group of its own, so a year's page
            // drew two buckets that mean the same thing and could only name
            // one of them: «Причина не записана — 3 000 ₴» over a nameless bar
            // holding another 250.
            .GroupBy(day => string.IsNullOrWhiteSpace(day.DeductionReason) ? "unsaid" : day.DeductionReason!)
            .Select(group => new FineByReason(
                group.Key,
                Kopecks.Round(group.Sum(day => day.Deductions ?? 0m)),
                group.Count()))
            .OrderByDescending(entry => entry.Amount)
            .ThenBy(entry => entry.Reason)
            .ToArray();
}
