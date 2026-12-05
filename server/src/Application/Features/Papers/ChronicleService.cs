using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.Papers;

/// <summary>The private chronicle: each place as a chapter, derived from the record.</summary>
public sealed class ChronicleService
{
    private readonly ShifterDbContext _db;
    private readonly IShifterQuery _query;
    private readonly UserToday _today;

    public ChronicleService(ShifterDbContext db, IShifterQuery query, UserToday today)
    {
        _db = db;
        _query = query;
        _today = today;
    }

    public sealed record Chapter(
        int LocationId,
        string Name,
        string? FirstDay,
        string? LastDay,
        int DaysWorked,
        double Hours,
        decimal Earned,
        /// <summary>The hourly rate on the first and last worked placements that had one.</summary>
        decimal? RateFirst,
        decimal? RateLast,
        bool Current,
        string? PrivateNote,
        /// <summary>The place's own money. Empty is the app's own currency.</summary>
        string Currency);

    public async Task<Chapter[]> ReadAsync(int userId, CancellationToken ct)
    {
        var places = await _query.GetLocationsAsync(userId, true, ct);
        var rules = places.ToDictionary(place => place.Id);

        // Every day, read the way the calendar reads them: a chapter's
        // «earned» is its place as the calendar adds it up over the whole
        // record — shifts with their premiums, overtime, its share of the
        // tips and sales and of weekly and monthly wages, less tip-out and
        // deductions. Not the shifts alone: a salaried place summed per shift
        // comes to zero, and a place with tips came to a sixth less than the
        // calendar said it brought.
        var days = await _query.GetDaysInRangeAsync(userId, DateOnly.MinValue, DateOnly.MaxValue, ct);

        // The person's own day, as the calendar reads it: not the date in UTC,
        // and not Kyiv's for somebody whose evening is somewhere else.
        var today = await _today.OfAsync(userId, ct);

        var earned = PlaceTotals.Of(days, rules, days, today)
            .ToDictionary(total => total.LocationId, total => total.Earned);

        var worked = days
            .SelectMany(day => (day.Shifts ?? [])
                .Where(entry => entry.Worked && entry.Shift?.LocationId != null)
                .Select(entry => new
                {
                    day.Date,
                    LocationId = entry.Shift!.LocationId!.Value,
                    Hours = entry.PaidDuration,
                    entry.SalaryPeriod,
                    entry.SalaryAmount,
                }))
            .OrderBy(entry => entry.Date)
            .ToArray();

        return places
            .Select(place =>
            {
                var theirs = worked
                    .Where(entry => entry.LocationId == place.Id)
                    .OrderBy(entry => entry.Date)
                    .ToArray();

                var hourly = theirs
                    .Where(entry => entry.SalaryPeriod == SalaryPeriod.Hour
                        && entry.SalaryAmount > 0)
                    .ToArray();

                return new Chapter(
                    place.Id,
                    place.Name,
                    theirs.FirstOrDefault()?.Date.ToString("yyyy-MM-dd"),
                    theirs.LastOrDefault()?.Date.ToString("yyyy-MM-dd"),
                    theirs.Select(entry => entry.Date).Distinct().Count(),
                    Math.Round(theirs.Sum(entry => entry.Hours.TotalHours), 1),
                    earned.GetValueOrDefault(place.Id),
                    hourly.FirstOrDefault()?.SalaryAmount,
                    hourly.LastOrDefault()?.SalaryAmount,
                    // Current means worked within the last five weeks — a gap
                    // longer than any rota writes is the record's own way of
                    // saying it ended, whatever nobody bothered to close.
                    theirs.Length > 0 && theirs[^1].Date >= today.AddDays(-35),
                    place.PrivateNote,
                    place.Currency);
            })
            .Where(chapter => chapter.DaysWorked > 0)
            .OrderByDescending(chapter => chapter.LastDay)
            .ToArray();
    }

    public async Task NoteAsync(int userId, int locationId, string? note, CancellationToken ct)
    {
        var place = await _db.Locations
            .FirstOrDefaultAsync(row => row.Id == locationId && row.UserId == userId, ct)
            ?? throw new Application.Common.Exceptions.NotFoundException("No such place.");

        place.PrivateNote = string.IsNullOrWhiteSpace(note)
            ? null
            : note.Trim()[..Math.Min(500, note.Trim().Length)];

        await _db.SaveChangesAsync(ct);
    }
}
