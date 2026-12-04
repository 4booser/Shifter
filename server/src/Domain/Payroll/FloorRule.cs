using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>The lowest hourly rate a place is set to, and whether a day fell under it.</summary>
public static class FloorRule
{
    /// <summary>Whether any worked shift on this day came out under the floor its place is set to.</summary>
    public static bool BelowFloor(Day day, Dictionary<int, Location> locations)
    {
        foreach (var entry in day.Shifts ?? [])
        {
            if (!entry.Worked) continue;
            if (entry.Shift?.LocationId is not int placeId) continue;
            if (!locations.TryGetValue(placeId, out var place)) continue;
            if (place.MinimumHourly <= 0m) continue;

            var hours = (decimal)entry.PaidDuration.TotalHours;

            // No hours means no rate to judge: a period wage lands on the
            // range, not on the shift, and dividing by zero is not a verdict.
            if (hours <= 0m) continue;

            if (entry.Pay / hours < place.MinimumHourly) return true;
        }

        return false;
    }
}
