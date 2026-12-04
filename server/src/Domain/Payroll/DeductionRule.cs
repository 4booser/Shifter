using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>What is withheld from a day: the fine, and each worked place's meal.</summary>
public static class DeductionRule
{
    /// <summary>The day's deductions: each place's share of the fine and its own meal, added up.</summary>
    public static decimal For(Day day, Dictionary<int, Location> locations)
        => DaySplit.Of(day, locations).DeductionsByPlace(locations).Values.Sum();
}
