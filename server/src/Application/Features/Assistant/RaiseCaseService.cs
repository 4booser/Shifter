using Shifter.Application.Common.Repositories;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Assistant;

/// <summary>The case for a raise at each place, assembled out of the person's own record.</summary>
public sealed class RaiseCaseService
{
    private readonly IShifterQuery _query;
    private readonly IDayHandler _days;
    private readonly ITeamRepository _teams;
    private readonly UserToday _today;

    public RaiseCaseService(IShifterQuery query, IDayHandler days, ITeamRepository teams, UserToday today)
    {
        _query = query;
        _days = days;
        _teams = teams;
        _today = today;
    }

    /// <summary>One case for every place worked at over the past year, the strongest first.</summary>
    public async Task<RaiseCaseDto[]> ForAsync(int userId, string? lang, CancellationToken ct)
    {
        // The person's own date, as /ask and /gaps have it: the year of record
        // ends on the day their screen says, not on the app's. Past midnight in
        // Kyiv it is still yesterday evening in New York, and the shift worked
        // there tonight belongs in the case.
        DateOnly today = await _today.OfAsync(userId, ct);

        // A year back: long enough for the record to mean something, short
        // enough that a rate from another era does not muddy the comparison.
        DaysDto year = await _days.ListAsync(userId, today.AddYears(-1), today, ct);
        Location[] places = await _query.GetLocationsAsync(userId, false, ct);

        // Shifts taken at short notice for somebody else. The favour nobody
        // writes down, which is exactly why it is worth writing down.
        int covers = await _teams.CountCoversTakenAsync(userId, ct);

        // The first day worked at each place, read from the days rather than
        // the projection: the day view does not carry a place per shift.
        Day[] raw = await _query.GetDaysInRangeAsync(userId, today.AddYears(-1), today, ct);

        Dictionary<int, DateOnly?> firstAt = raw
            .SelectMany(day => (day.Shifts ?? [])
                .Where(entry => entry.Worked)
                .Select(entry => (Place: entry.Shift?.LocationId ?? 0, day.Date)))
            .GroupBy(pair => pair.Place)
            .ToDictionary(group => group.Key, group => (DateOnly?)group.Min(pair => pair.Date));

        List<RaiseCaseDto> cases = [];

        foreach (Location place in places)
        {
            LocationTotalDto? here = year.by_location
                .FirstOrDefault(entry => entry.location_id == place.Id);

            if (here is null || here.hours <= 0) continue;

            // How long at *this* place, not how long using the app. Counting
            // every day would tell somebody they had been at a cafe they
            // started last month for a year, which is the kind of wrong that
            // makes the rest of the page untrustworthy.
            DateOnly? started = firstAt.GetValueOrDefault(place.Id);

            int monthsHere = started is not DateOnly began
                ? 0
                : ((today.Year - began.Year) * 12) + today.Month - began.Month;

            cases.Add(RaiseCase.Build(
                place, here, year.by_location, year.raises, monthsHere, covers, today, lang));
        }

        // The strongest case first: if somebody opens this once, it is the one
        // they should read.
        return cases
            .OrderByDescending(entry => entry.worth_asking)
            .ThenByDescending(entry => entry.points.Length)
            .ToArray();
    }
}
