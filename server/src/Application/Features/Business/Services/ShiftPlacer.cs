using Shifter.Application.Common.Repositories;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Business.Services;

/// <summary>Puts one shift on somebody's day from outside their calendar, the bot's clock-out or an accepted assignment, and leaves the history line saying where it came from.</summary>
/// <remarks>The merge itself is the money core's, behind its repository: the day keeps its other shifts and its sales, and its price is the template's. Callers that otherwise work on the context hand it the placement here instead of taking the repository as well.</remarks>
public sealed class ShiftPlacer
{
    private readonly IShifterCommand _days;
    private readonly DayAuditWriter _audit;

    public ShiftPlacer(IShifterCommand days, DayAuditWriter audit)
    {
        _days = days;
        _audit = audit;
    }

    /// <summary>The day as it stands once the shift is on it.</summary>
    public async Task<Day> PlaceAsync(
        int userId, DateOnly date, DayShift placement, MergeTerms terms, string source, CancellationToken ct)
    {
        Day day = await _days.MergeDayShiftAsync(userId, date, placement, terms, ct);

        await _audit.WriteAsync(userId, day, source, ct);

        return day;
    }
}
