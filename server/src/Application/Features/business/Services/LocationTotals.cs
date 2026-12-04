using Shifter.Application.Features.business.DTOs;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

namespace Shifter.Application.Features.business.Services;

/// <summary>The range's money per place as the API writes it: <see cref="PlaceTotals"/> with the journey beside it.</summary>
public static class LocationTotals
{
    /// <summary>Worked hours and pay per place of work, the place that earned most first.</summary>
    public static LocationTotalDto[] Of(
        Day[] days,
        Dictionary<int, Location> locations,
        Day[]? around = null,
        DateOnly? today = null)
        => ToDtos(PlaceTotals.Of(days, locations, around, today), locations);

    /// <summary>The places as the API writes them, in the order given.</summary>
    public static LocationTotalDto[] ToDtos(PlaceTotal[] places, Dictionary<int, Location> locations)
        => places.Select(total => ToDto(total, locations)).ToArray();

    private static LocationTotalDto ToDto(PlaceTotal place, Dictionary<int, Location> locations)
    {
        LocationTotalDto total = new(
            place.LocationId,
            place.Name,
            place.Colour,
            place.Hours,
            place.Earned,
            place.DaysWorked,
            place.Tips,
            place.Sales,
            place.TipOut,
            place.Deductions,
            place.PerHour,
            place.Tax,
            place.Net,
            place.Holiday,
            place.Currency);

        // The journey, where the place knows about one. Worked out from the
        // finished total so it can never drift from the hours and the
        // take-home it is a comparison against.
        return locations.TryGetValue(place.LocationId, out Location? where)
            ? total with { commute = CommuteMath.For(where, total) }
            : total;
    }
}
