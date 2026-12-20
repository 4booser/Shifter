using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

using Npgsql;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Rosters;

/// <summary>Rosters, written by their owner and read at a link. Nothing here reaches a calendar, a day or a team: that separation is the feature.</summary>
public sealed class RosterService
{
    /// <summary>First half of an advisory lock's key: an owner's rosters are counted under one, a roster's people under another, and everything that changes or reads a roster's usual hours before it writes under the third, along with the two that fill a month in one go and the delete that takes the roster away under them. Taken people then defaults, never the other way, so two saves cannot wait on each other.</summary>
    private const int OwnersRosters = 1;
    private const int RostersPeople = 2;
    private const int RostersDefaults = 3;

    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly UserToday _today;

    public RosterService(ShifterDbContext db, AppClock clock, UserToday today)
    {
        _db = db;
        _clock = clock;
        _today = today;
    }

    // ==== Access ====

    /// <summary>Yours, or not there. Somebody else's answers exactly as a missing one does, so an id proves nothing to whoever guessed it.</summary>
    private async Task<Roster> OwnedAsync(int rosterId, int userId, CancellationToken ct)
        => await _db.Rosters.FirstOrDefaultAsync(row => row.Id == rosterId && row.UserId == userId, ct)
            ?? throw new NotFoundException("Roster does not exist.", ErrorCodes.RosterMissing);

    /// <summary>The same answer with no row kept, for the writes that take no lock: they change the roster's own row only through <see cref="TouchAsync"/>.</summary>
    private async Task OwnsAsync(int rosterId, int userId, CancellationToken ct)
    {
        if (!await _db.Rosters.AnyAsync(row => row.Id == rosterId && row.UserId == userId, ct))
            throw new NotFoundException("Roster does not exist.", ErrorCodes.RosterMissing);
    }

    /// <summary>Stamps the roster changed, with any column of its own the write names, in one statement. A tracked roster saved for its stamp writes an empty venue list back with it, so a write that takes no lock and lands beside a first venue save would quietly put the empty list back after the owner was told the hours were saved.</summary>
    private Task TouchAsync(int rosterId, CancellationToken ct, Action<UpdateSettersBuilder<Roster>>? also = null)
        => _db.Rosters
            .Where(row => row.Id == rosterId)
            .ExecuteUpdateAsync(set =>
            {
                set.SetProperty(row => row.UpdatedAtUtc, _clock.UtcNow);
                also?.Invoke(set);
            }, ct);

    private async Task<RosterPerson> PersonAsync(int rosterId, int personId, CancellationToken ct)
        => await _db.RosterPeople.FirstOrDefaultAsync(row => row.Id == personId && row.RosterId == rosterId, ct)
            ?? throw new NotFoundException("Person does not exist.", ErrorCodes.RosterPersonMissing);

    private async Task<RosterPosition> PositionAsync(int rosterId, int positionId, CancellationToken ct)
        => await _db.RosterPositions.FirstOrDefaultAsync(row => row.Id == positionId && row.RosterId == rosterId, ct)
            ?? throw new NotFoundException("Position does not exist.", ErrorCodes.RosterPositionMissing);

    /// <summary>The date on the owner's clock, the way the link page reads it. Fill, clear and restamp go by it, so the days already lived through stay as they were.</summary>
    private Task<DateOnly> OwnersTodayAsync(int userId, CancellationToken ct)
        => _today.OfAsync(userId, ct);

    /// <summary>One more go where two saves met on the unique key or one removed what the other was changing: the second read sees the first's work, and the later write wins. A statement meets the key with the database's own error rather than EF's.</summary>
    private async Task<T> RetriedAsync<T>(Func<Task<T>> write)
    {
        try
        {
            return await write();
        }
        catch (Exception error) when (error is DbUpdateException or PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            _db.ChangeTracker.Clear();

            return await write();
        }
    }

    /// <summary>A count and the insert it allows, as one step. Two requests counting at once would both see room, so each holds the lock until its insert is committed, and the next counts what that one left.</summary>
    private Task<T> WithinLimitAsync<T>(int lockFamily, int parentId, Func<Task<T>> write, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry starts over, and must not find the last attempt's row waiting.
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({lockFamily}, {parentId})", ct);

            T written = await write();

            await transaction.CommitAsync(ct);

            return written;
        });

    // ==== Rosters ====

    public async Task<RosterDto[]> ListAsync(int userId, CancellationToken ct)
    {
        // Split, because twenty rosters of sixty people and twenty positions
        // joined in one go is a cartesian nobody needs.
        var rosters = await _db.Rosters
            .AsNoTracking()
            .Include(row => row.People!).ThenInclude(person => person.MorePositions)
            .Include(row => row.Positions)
            .AsSplitQuery()
            .Where(row => row.UserId == userId)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        return rosters.Select(ToDto).ToArray();
    }

    public async Task<RosterDto> CreateAsync(int userId, RosterSaveDto? request, CancellationToken ct)
    {
        string title = RosterRules.CleanTitle(request?.title);

        return await WithinLimitAsync(OwnersRosters, userId, async () =>
        {
            if (await _db.Rosters.CountAsync(row => row.UserId == userId, ct) >= Roster.MaxPerOwner)
                throw new ValidationException($"A person can keep at most {Roster.MaxPerOwner} rosters.", ErrorCodes.RosterTooMany);

            var roster = new Roster
            {
                UserId = userId,
                Title = title,
                CreatedAtUtc = _clock.UtcNow,
                UpdatedAtUtc = _clock.UtcNow,
            };

            _db.Rosters.Add(roster);

            await _db.SaveChangesAsync(ct);

            return ToDto(roster);
        }, ct);
    }

    public async Task<RosterDto> RenameAsync(int rosterId, int userId, RosterSaveDto? request, CancellationToken ct)
    {
        await OwnsAsync(rosterId, userId, ct);

        string title = RosterRules.CleanTitle(request?.title);

        await TouchAsync(rosterId, ct, set => set.SetProperty(row => row.Title, title));

        var roster = await _db.Rosters
            .AsNoTracking()
            .Include(row => row.People!).ThenInclude(person => person.MorePositions)
            .Include(row => row.Positions)
            .AsSplitQuery()
            .FirstOrDefaultAsync(row => row.Id == rosterId, ct)
            ?? throw new NotFoundException("Roster does not exist.", ErrorCodes.RosterMissing);

        return ToDto(roster);
    }

    /// <summary>Under the defaults lock, so a fill or a repeat under way writes its month before the roster goes, rather than meeting the roster gone from under its foreign keys.</summary>
    public Task DeleteAsync(int rosterId, int userId, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            _db.Rosters.Remove(roster);

            return await _db.SaveChangesAsync(ct);
        }, ct);

    // Compat (README, «Версия приложения и ветки совместимости»): the bare flag goes with the one in RosterMonthController.
    /// <summary>A month as the owner's screens read it. A day with no set time goes out only to a caller that asks for bare days: a build from before them reads a null time and falls over.</summary>
    public async Task<RosterMonthDto> MonthAsync(int rosterId, int userId, string? month, bool bare, CancellationToken ct)
    {
        Roster roster = await OwnedAsync(rosterId, userId, ct);

        DateOnly from = RosterRules.RequireMonth(month);
        DateOnly to = RosterRules.LastDay(from);

        var people = await _db.RosterPeople
            .AsNoTracking()
            .Include(row => row.MorePositions)
            .Where(row => row.RosterId == rosterId)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        var positions = await _db.RosterPositions
            .AsNoTracking()
            .Where(row => row.RosterId == rosterId)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        var byId = people.ToDictionary(person => person.Id);

        var shifts = await _db.RosterShifts
            .AsNoTracking()
            .Where(row => row.RosterId == rosterId && row.Date >= from && row.Date <= to)
            .Where(row => bare || row.StartTime != null)
            .OrderBy(row => row.Date)
            .ThenBy(row => row.RosterPersonId)
            .ToArrayAsync(ct);

        return new RosterMonthDto(
            roster.Id,
            roster.Title,
            roster.ShareSlug,
            from.ToString("yyyy-MM"),
            RosterRules.WeekDto(roster.VenueHours),
            positions.Select(RosterRules.PositionDto).ToArray(),
            people.Select(person => RosterRules.PersonDto(person, positions)).ToArray(),
            shifts.Select(shift => RosterRules.ShiftDto(shift, byId.GetValueOrDefault(shift.RosterPersonId))).ToArray());
    }

    // ==== Usual hours ====

    /// <summary>Replaces the venue's week, and moves the shifts to come that sat at the hours it used to give.</summary>
    public Task<RosterVenueSavedDto> SaveVenueHoursAsync(
        int rosterId, int userId, RosterVenueSaveDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            if (request?.venue_hours is null) throw new ValidationException("venue_hours is required.", ErrorCodes.FieldRequired);

            List<WeekdayHours> week = RosterRules.ReadWeek(request.venue_hours);

            RosterDefaults before = await DefaultsAsync(roster, ct);

            roster.VenueHours = week;
            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            int restamped = await RestampedAsync(roster, before, before with { Venue = week }, ct);

            return new RosterVenueSavedDto(RosterRules.WeekDto(week), restamped);
        }, ct);

    /// <summary>A new position takes no set time unless told otherwise. Nobody is on it yet, so nothing moves.</summary>
    public Task<RosterPositionDto> AddPositionAsync(
        int rosterId, int userId, RosterPositionSaveDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            var position = new RosterPosition
            {
                RosterId = rosterId,
                Name = RosterRules.ReadPositionName(request?.name),
            };

            if (request?.hours is not null) RosterRules.ApplyPositionHours(position, request.hours);

            var names = await PositionNamesAsync(rosterId, ct);

            if (names.Any(known => RosterRules.PositionKey(known.Name) == RosterRules.PositionKey(position.Name)))
                throw new ValidationException("A position with that name is already on this roster.", ErrorCodes.RosterPositionTaken);

            if (names.Length >= Roster.MaxPositions)
                throw new ValidationException($"A roster holds at most {Roster.MaxPositions} positions.", ErrorCodes.RosterPositionsMany);

            _db.RosterPositions.Add(position);
            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            return RosterRules.PositionDto(position);
        }, ct);

    /// <summary>Renames a position or changes its hours. Hours left out stay as they are. Its people's shifts to come move with the hours.</summary>
    public Task<RosterPositionSavedDto> UpdatePositionAsync(
        int rosterId, int userId, int positionId, RosterPositionSaveDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);
            RosterPosition position = await PositionAsync(rosterId, positionId, ct);

            string name = RosterRules.ReadPositionName(request?.name);

            // Read before anything changes, untracked, so the position above
            // can change under the copy this keeps.
            RosterDefaults before = await DefaultsAsync(roster, ct);

            if (request?.hours is not null) RosterRules.ApplyPositionHours(position, request.hours);

            // "бар" to "Бар" is the same position saying its name better.
            var names = await PositionNamesAsync(rosterId, ct);

            if (names.Any(known => known.Id != positionId && RosterRules.PositionKey(known.Name) == RosterRules.PositionKey(name)))
                throw new ValidationException("A position with that name is already on this roster.", ErrorCodes.RosterPositionTaken);

            if (name != position.Name)
            {
                // One statement rather than tracked rows: somebody removed at
                // this moment is simply not in it, where a tracked update would
                // find them gone and throw.
                await _db.RosterPeople
                    .Where(row => row.RosterId == rosterId && row.RosterPositionId == positionId)
                    .ExecuteUpdateAsync(set => set.SetProperty(row => row.Position, name), ct);
            }

            position.Name = name;
            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            var after = before with
            {
                Positions = before.Positions.Select(known => known.Id == positionId ? position : known).ToArray(),
            };

            int restamped = await RestampedAsync(roster, before, after, ct);

            return new RosterPositionSavedDto(position.Id, position.Name, RosterRules.HoursDto(position), restamped);
        }, ct);

    /// <summary>The position goes and its people stay: whoever had it as their main one moves up the next of theirs, or is left with none. What is left gives them their time from now on, so their shifts to come move to it, and a day worked at it is worked at their main one.</summary>
    public Task<RosterRestampedDto> DeletePositionAsync(
        int rosterId, int userId, int positionId, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            // Under the lock, so a person save that has just found this position
            // cannot have it vanish from under its foreign key.
            Roster roster = await OwnedAsync(rosterId, userId, ct);
            RosterPosition position = await PositionAsync(rosterId, positionId, ct);

            RosterDefaults before = await DefaultsAsync(roster, ct);
            RosterPosition[] left = before.Positions.Where(known => known.Id != positionId).ToArray();

            RosterPerson[] holding = before.People
                .Where(person => RosterRules.PositionIds(person).Contains(positionId))
                .Select(person =>
                {
                    RosterPerson after = Copy(person);

                    RosterRules.ApplyPositions(after, Chosen(RosterRules.PositionIds(person).Where(id => id != positionId), left));

                    return after;
                })
                .ToArray();

            // Before the delete: its foreign key clears the column of every
            // shift worked at it, and the restamp finds those shifts by that column.
            int restamped = await RestampedAsync(roster, before, new RosterDefaults(before.Venue, left, holding), ct);

            // One statement a person rather than tracked rows: somebody removed
            // at this moment is simply not in it, where a tracked update would
            // find them gone and throw. Their other rows go with the position.
            foreach (RosterPerson person in holding.Where(person => before.People.Any(was => was.Id == person.Id && RosterRules.MainPosition(was) == positionId)))
            {
                int? main = person.RosterPositionId;
                string? name = person.Position;

                await _db.RosterPeople
                    .Where(row => row.Id == person.Id && row.RosterId == rosterId)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(row => row.RosterPositionId, main)
                        .SetProperty(row => row.Position, name), ct);

                if (main is int promoted)
                {
                    await _db.RosterPersonPositions
                        .Where(row => row.RosterPersonId == person.Id && row.RosterPositionId == promoted)
                        .ExecuteDeleteAsync(ct);
                }
            }

            await _db.RosterPositions.Where(row => row.Id == position.Id).ExecuteDeleteAsync(ct);

            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            return new RosterRestampedDto(restamped);
        }, ct);

    /// <summary>The positions these ids name, in their order, each once; an id the roster does not have is left out.</summary>
    private static RosterPosition[] Chosen(IEnumerable<int> ids, IReadOnlyCollection<RosterPosition> positions)
        => ids.Distinct()
            .Select(id => positions.FirstOrDefault(position => position.Id == id))
            .OfType<RosterPosition>()
            .ToArray();

    /// <summary>Everything that decides people's usual hours, read untracked, so a save can change the rows and still hold what they were.</summary>
    private async Task<RosterDefaults> DefaultsAsync(Roster roster, CancellationToken ct)
    {
        var positions = await _db.RosterPositions
            .AsNoTracking()
            .Where(row => row.RosterId == roster.Id)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        var people = await _db.RosterPeople
            .AsNoTracking()
            .Include(row => row.MorePositions)
            .Where(row => row.RosterId == roster.Id)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

        return new RosterDefaults([.. roster.VenueHours ?? []], positions, people);
    }

    private async Task<(int Id, string Name)[]> PositionNamesAsync(int rosterId, CancellationToken ct)
        => (await _db.RosterPositions
                .Where(row => row.RosterId == rosterId)
                .Select(row => new { row.Id, row.Name })
                .ToArrayAsync(ct))
            .Select(row => (row.Id, row.Name))
            .ToArray();

    /// <summary>Moves what the change of usual hours asks to move, from the owner's today on, and says how many; and where somebody's positions changed, leaves each of their days at the position it is now worked at.</summary>
    private async Task<int> RestampedAsync(Roster roster, RosterDefaults before, RosterDefaults after, CancellationToken ct)
    {
        RosterRestamp[] restamps = RosterRules.Restamps(before, after);
        RosterRemap[] remaps = RosterRules.Remaps(before, after);

        if (restamps.Length == 0 && remaps.Length == 0) return 0;

        // Both go by the column, so it first has to say what the day is worked
        // at. A position somebody no longer holds reads as their main one, and
        // is written so here; the release before this one can leave such a value.
        await SettleAsync(roster.Id, before.People, ct);

        int restamped = restamps.Length == 0
            ? 0
            : await RestampAsync(roster.Id, await OwnersTodayAsync(roster.UserId, ct), restamps, ct);

        await RemapAsync(roster.Id, remaps, ct);

        return restamped;
    }

    /// <summary>A shift's column cleared wherever it names a position its person does not hold besides their main one, for these people. Nothing reads differently after: such a day was worked at the main one already.</summary>
    private Task<int> SettleAsync(int rosterId, IReadOnlyCollection<RosterPerson> people, CancellationToken ct)
    {
        int[] everyone = people.Select(person => person.Id).ToArray();
        var held = RosterRules.Held(people);
        int[] heldPeople = held.Select(pair => pair.PersonId).ToArray();
        int[] heldPositions = held.Select(pair => pair.PositionId).ToArray();

        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE "RosterShifts" s
            SET "RosterPositionId" = NULL
            WHERE s."RosterId" = {rosterId} AND s."RosterPositionId" IS NOT NULL
              AND s."RosterPersonId" = ANY({everyone})
              AND NOT EXISTS (
                  SELECT 1 FROM unnest({heldPeople}::int[], {heldPositions}::int[]) AS h(p, q)
                  WHERE h.p = s."RosterPersonId" AND h.q = s."RosterPositionId")
            """,
            ct);
    }

    /// <summary>One statement, compare-and-set: a shift moves only while it still holds the old hours, so a cell the owner changed a moment ago is left alone, and so is a day with no time.</summary>
    private Task<int> RestampAsync(int rosterId, DateOnly today, RosterRestamp[] restamps, CancellationToken ct)
    {
        if (restamps.Length == 0) return Task.FromResult(0);

        int[] people = restamps.Select(restamp => restamp.PersonId).ToArray();
        int?[] positions = restamps.Select(restamp => restamp.Position).ToArray();
        int[] weekdays = restamps.Select(restamp => restamp.Weekday).ToArray();
        TimeOnly[] oldStarts = restamps.Select(restamp => restamp.OldStart).ToArray();
        TimeOnly[] oldEnds = restamps.Select(restamp => restamp.OldEnd).ToArray();
        TimeOnly?[] newStarts = restamps.Select(restamp => restamp.NewStart).ToArray();
        TimeOnly?[] newEnds = restamps.Select(restamp => restamp.NewEnd).ToArray();

        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE "RosterShifts" s
            SET "StartTime" = v.ns, "EndTime" = v.ne
            FROM unnest({people}::int[], {positions}::int[], {weekdays}::int[], {oldStarts}::time[], {oldEnds}::time[], {newStarts}::time[], {newEnds}::time[])
                 AS v(p, q, d, os, oe, ns, ne)
            WHERE s."RosterId" = {rosterId} AND s."Date" >= {today}
              AND s."RosterPersonId" = v.p AND s."RosterPositionId" IS NOT DISTINCT FROM v.q
              AND EXTRACT(ISODOW FROM s."Date") = v.d
              AND s."StartTime" = v.os AND s."EndTime" = v.oe
            """,
            ct);
    }

    /// <summary>One statement, so a swap of main and other position moves both sets of days at once rather than one onto the other.</summary>
    private Task<int> RemapAsync(int rosterId, RosterRemap[] remaps, CancellationToken ct)
    {
        if (remaps.Length == 0) return Task.FromResult(0);

        int[] people = remaps.Select(remap => remap.PersonId).ToArray();
        int?[] from = remaps.Select(remap => remap.From).ToArray();
        int?[] to = remaps.Select(remap => remap.To).ToArray();

        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            UPDATE "RosterShifts" s
            SET "RosterPositionId" = v.t
            FROM unnest({people}::int[], {from}::int[], {to}::int[]) AS v(p, f, t)
            WHERE s."RosterId" = {rosterId}
              AND s."RosterPersonId" = v.p AND s."RosterPositionId" IS NOT DISTINCT FROM v.f
            """,
            ct);
    }

    // ==== People ====

    public Task<RosterPersonDto> AddPersonAsync(
        int rosterId, int userId, RosterPersonSaveDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersPeople, rosterId, async () =>
        {
            // Compat (README, «Версия приложения и ветки совместимости»): goes with the position by name in RosterPersonSaveDto.
            // People then defaults: an older client typing a new word makes a
            // position, and has to count positions the way POST positions does.
            await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({RostersDefaults}, {rosterId})", ct);

            Roster roster = await OwnedAsync(rosterId, userId, ct);

            var person = new RosterPerson
            {
                RosterId = rosterId,
                Name = RosterRules.CleanName(request?.name),
                Colour = RosterRules.RequireColour(request?.colour),
                MorePositions = [],
            };

            RosterPosition[] positions = await PositionsAsync(rosterId, ct);
            RosterPosition[] chosen = await ChosenAsync(rosterId, person, request, positions, ct);

            RosterRules.ApplyPersonHours(person, request?.hours ?? new RosterHoursDto("inherit", null, null, null));
            RosterRules.ApplyPattern(person, request?.pattern ?? new RosterPatternDto("none", null, null, null, null));

            if (await _db.RosterPeople.CountAsync(row => row.RosterId == rosterId, ct) >= Roster.MaxPeople)
                throw new ValidationException($"A roster holds at most {Roster.MaxPeople} people.", ErrorCodes.RosterPeopleMany);

            // Saved first for the id the rows of their other positions carry.
            RosterRules.ApplyPositions(person, chosen.Take(1).ToArray());
            _db.RosterPeople.Add(person);
            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            RosterRules.ApplyPositions(person, chosen);

            await _db.SaveChangesAsync(ct);

            return RosterRules.PersonDto(person, Known(positions, chosen));
        }, ct);

    // Compat (README, «Версия приложения и ветки совместимости»): hours and pattern left out go with the body without them in RosterPersonSaveDto.
    /// <summary>Saves a person. Hours and usual days left out are an older client's and stay as they are; when their positions or own hours change, their shifts to come at the old usual time move to the new one.</summary>
    public Task<RosterPersonSavedDto> UpdatePersonAsync(
        int rosterId, int userId, int personId, RosterPersonSaveDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, () => RetriedAsync(async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            RosterPerson person = await _db.RosterPeople
                .Include(row => row.MorePositions)
                .FirstOrDefaultAsync(row => row.Id == personId && row.RosterId == rosterId, ct)
                ?? throw new NotFoundException("Person does not exist.", ErrorCodes.RosterPersonMissing);

            RosterPosition[] positions = await PositionsAsync(rosterId, ct);

            var before = new RosterDefaults([.. roster.VenueHours ?? []], positions, [Copy(person)]);

            person.Name = RosterRules.CleanName(request?.name);
            person.Colour = RosterRules.RequireColour(request?.colour);

            RosterPosition[] chosen = await ChosenAsync(rosterId, person, request, positions, ct);

            RosterRules.ApplyPositions(person, chosen);

            if (request?.hours is not null) RosterRules.ApplyPersonHours(person, request.hours);
            if (request?.pattern is not null) RosterRules.ApplyPattern(person, request.pattern);

            roster.UpdatedAtUtc = _clock.UtcNow;

            await _db.SaveChangesAsync(ct);

            // Compat (README, «Версия приложения и ветки совместимости»): goes with the position by name in RosterPersonSaveDto.
            // A position an older client's word just made has no set time, and
            // has to be there for the rule to say so.
            RosterPosition[] known = Known(positions, chosen);
            var after = new RosterDefaults(before.Venue, known, [person]);

            int restamped = await RestampedAsync(roster, before, after, ct);

            RosterPersonDto saved = RosterRules.PersonDto(person, known);

            return new RosterPersonSavedDto(
                saved.id, saved.name, saved.position_id, saved.position, saved.colour, saved.hours, saved.pattern, saved.position_ids, restamped);
        }), ct);

    private Task<RosterPosition[]> PositionsAsync(int rosterId, CancellationToken ct)
        => _db.RosterPositions
            .AsNoTracking()
            .Where(row => row.RosterId == rosterId)
            .OrderBy(row => row.Id)
            .ToArrayAsync(ct);

    /// <summary>The roster's positions with any a save just made.</summary>
    private static RosterPosition[] Known(RosterPosition[] positions, RosterPosition[] chosen)
        => [.. positions, .. chosen.Where(position => positions.All(known => known.Id != position.Id))];

    /// <summary>The positions a save leaves the person with, the main one first. A body with position_ids names all of them, by id. One without is a client from before more positions naming the main one alone: one the person already holds moves to the front with nothing lost, since that client may only be showing an older main; a new one takes the old main's place; none lets the next one up.</summary>
    private async Task<RosterPosition[]> ChosenAsync(
        int rosterId, RosterPerson person, RosterPersonSaveDto? request, RosterPosition[] positions, CancellationToken ct)
    {
        if (request?.position_ids is int[] ids)
        {
            // Every one a position of this roster, or the save says which is not.
            foreach (int id in ids)
            {
                if (positions.All(position => position.Id != id))
                    throw new NotFoundException("Position does not exist.", ErrorCodes.RosterPositionMissing);
            }

            return Chosen(ids, positions);
        }

        RosterPosition? main = await MainAsync(rosterId, request, positions, ct);
        int[] held = RosterRules.PositionIds(person);

        // Their others are what an older client never saw, and keeps. A main
        // one it names that they hold already may be the one it last read
        // before somebody else changed it, so nothing goes; only a new one
        // replaces what that client knew as main.
        IEnumerable<int> others = main is not null && held.Contains(main.Id)
            ? held.Where(id => id != main.Id)
            : held.Skip(1);
        RosterPosition[] known = main is null ? positions : Known(positions, [main]);

        return Chosen((main is null ? others : others.Prepend(main.Id)), known);
    }

    // Compat (README, «Версия приложения и ветки совместимости»): the position by name goes with the one in RosterPersonSaveDto.
    /// <summary>The main position an older client names. By id where the body carries hours or pattern; otherwise by a word, which finds the position ignoring case or makes one with no set time.</summary>
    private async Task<RosterPosition?> MainAsync(
        int rosterId, RosterPersonSaveDto? request, RosterPosition[] positions, CancellationToken ct)
    {
        if (request?.hours is not null || request?.pattern is not null)
        {
            // A spread of the person as the client last read it can carry a
            // stale name, which must not move anybody.
            return request.position_id is int id ? await PositionAsync(rosterId, id, ct) : null;
        }

        if (RosterRules.CleanPosition(request?.position) is not string word) return null;

        RosterPosition? position = positions.FirstOrDefault(row => RosterRules.PositionKey(row.Name) == RosterRules.PositionKey(word));

        if (position is not null) return position;

        if (positions.Length >= Roster.MaxPositions)
            throw new ValidationException($"A roster holds at most {Roster.MaxPositions} positions.", ErrorCodes.RosterPositionsMany);

        position = new RosterPosition { RosterId = rosterId, Name = word };

        // Saved now for its id. The transaction round the whole save
        // still takes it back if the rest of the person is refused.
        _db.RosterPositions.Add(position);

        await _db.SaveChangesAsync(ct);

        return position;
    }

    /// <summary>The hours and positions that decide a person's usual time, apart from the tracked row, so what they were survives the save.</summary>
    private static RosterPerson Copy(RosterPerson person) => new()
    {
        Id = person.Id,
        RosterId = person.RosterId,
        Name = person.Name,
        Colour = person.Colour,
        RosterPositionId = person.RosterPositionId,
        Position = person.Position,
        MorePositions = (person.MorePositions ?? [])
            .Select(row => new RosterPersonPosition
            {
                RosterPersonId = row.RosterPersonId,
                RosterPositionId = row.RosterPositionId,
                Rank = row.Rank,
            })
            .ToList(),
        StartTime = person.StartTime,
        EndTime = person.EndTime,
        WeekHours = [.. person.WeekHours ?? []],
    };

    /// <summary>The person goes with their shifts, by the foreign key. A fill or a repeat writing their days at that moment waits for them to go and leaves them out, or finishes first and loses those days with them.</summary>
    public async Task DeletePersonAsync(int rosterId, int userId, int personId, CancellationToken ct)
    {
        await OwnsAsync(rosterId, userId, ct);

        int removed = await _db.RosterPeople
            .Where(row => row.Id == personId && row.RosterId == rosterId)
            .ExecuteDeleteAsync(ct);

        if (removed == 0) throw new NotFoundException("Person does not exist.", ErrorCodes.RosterPersonMissing);

        await TouchAsync(rosterId, ct);
    }

    // ==== Cells ====

    /// <summary>One save, so the batch lands whole or not at all.</summary>
    public Task SaveCellsAsync(int rosterId, int userId, RosterCellsDto? request, CancellationToken ct)
        => RetriedAsync(async () =>
        {
            await OwnsAsync(rosterId, userId, ct);

            RosterCell[] cells = RosterRules.ReadBatch(request);

            // With their positions, which a cell may name. A position the person
            // does not hold, gone since the screen last read them, puts the day at
            // their main one rather than refusing the whole batch.
            var people = await _db.RosterPeople
                .AsNoTracking()
                .Include(row => row.MorePositions)
                .Where(row => row.RosterId == rosterId)
                .ToDictionaryAsync(row => row.Id, ct);

            if (cells.Any(cell => !people.ContainsKey(cell.PersonId)))
                throw new NotFoundException("Person does not exist.", ErrorCodes.RosterPersonMissing);

            var dates = cells.Select(cell => cell.Date).Distinct().ToArray();

            var existing = await _db.RosterShifts
                .Where(row => row.RosterId == rosterId && dates.Contains(row.Date))
                .ToDictionaryAsync(row => (row.RosterPersonId, row.Date), ct);

            // In key order, the order fill and repeat write in, so a batch and
            // one of those taking the same cells never wait on each other in a ring.
            foreach (RosterCell cell in cells.OrderBy(cell => cell.PersonId).ThenBy(cell => cell.Date))
            {
                existing.TryGetValue((cell.PersonId, cell.Date), out RosterShift? shift);

                if (!cell.Filled)
                {
                    if (shift is not null) _db.RosterShifts.Remove(shift);

                    continue;
                }

                // Compat (README, «Версия приложения и ветки совместимости»): a cell without a position goes with
                // position_id alone in RosterPersonSaveDto. Said, the position is the
                // one the day is worked at; left out, the day keeps the one it has.
                int? position = cell.PositionId is int named
                    ? RosterRules.StoredPosition(people[cell.PersonId], named)
                    : shift?.RosterPositionId;

                if (shift is null)
                {
                    _db.RosterShifts.Add(new RosterShift
                    {
                        RosterId = rosterId,
                        RosterPersonId = cell.PersonId,
                        Date = cell.Date,
                        StartTime = cell.Start,
                        EndTime = cell.End,
                        RosterPositionId = position,
                    });

                    continue;
                }

                shift.StartTime = cell.Start;
                shift.EndTime = cell.End;
                shift.RosterPositionId = position;
            }

            int saved = await _db.SaveChangesAsync(ct);

            await TouchAsync(rosterId, ct);

            return saved;
        });

    /// <summary>Fills a month from the one before it, a day with no set time as one too. Only an empty cell takes a shift; added and kept together are what the month ends up holding. Under the defaults lock with fill, so the two never write one month at once.</summary>
    public Task<RosterRepeatedDto> RepeatAsync(
        int rosterId, int userId, RosterRepeatDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            DateOnly first = RosterRules.RequireMonth(request?.month);
            DateOnly last = RosterRules.LastDay(first);
            DateOnly sourceFirst = first.AddMonths(-1);

            var rows = await _db.RosterShifts
                .AsNoTracking()
                .Where(row => row.RosterId == rosterId && row.Date >= sourceFirst && row.Date <= last)
                .ToArrayAsync(ct);

            var filled = rows
                .Where(row => row.Date >= first)
                .Select(row => (row.RosterPersonId, row.Date))
                .ToHashSet();

            var source = rows.Where(row => row.Date < first).ToLookup(row => row.Date);

            var add = new List<RosterShift>();

            for (DateOnly date = first; date <= last; date = date.AddDays(1))
            {
                foreach (RosterShift shift in source[RosterRules.SourceOf(date)])
                {
                    if (filled.Contains((shift.RosterPersonId, date))) continue;

                    // At the position it was worked at, as the column holds it:
                    // the person's positions are the same a month on.
                    add.Add(new RosterShift
                    {
                        RosterId = rosterId,
                        RosterPersonId = shift.RosterPersonId,
                        Date = date,
                        StartTime = shift.StartTime,
                        EndTime = shift.EndTime,
                        RosterPositionId = shift.RosterPositionId,
                    });
                }
            }

            int added = await FilledAsync(rosterId, [.. add], ct);

            if (added > 0)
            {
                roster.UpdatedAtUtc = _clock.UtcNow;

                await _db.SaveChangesAsync(ct);
            }

            // As in fill: a cell saved since the read above already holds its
            // day, which is a day kept.
            return new RosterRepeatedDto(added, filled.Count + add.Count - added);
        }, ct);

    /// <summary>Puts everybody on their usual days at their usual time, from the owner's today in the month being lived through. Only empty cells on open days take a shift, so a second press adds nothing.</summary>
    public Task<RosterFilledDto> FillAsync(int rosterId, int userId, RosterFillDto? request, CancellationToken ct)
        => WithinLimitAsync(RostersDefaults, rosterId, async () =>
        {
            Roster roster = await OwnedAsync(rosterId, userId, ct);

            DateOnly first = RosterRules.RequireMonth(request?.month);
            DateOnly last = RosterRules.LastDay(first);
            DateOnly today = await OwnersTodayAsync(userId, ct);
            DateOnly from = RosterRules.FillsFrom(first, today);

            if (from > last) throw new ValidationException("That month is over.", ErrorCodes.RosterMonthOver);

            RosterDefaults defaults = await DefaultsAsync(roster, ct);

            var filled = (await _db.RosterShifts
                    .AsNoTracking()
                    .Where(row => row.RosterId == rosterId && row.Date >= from && row.Date <= last)
                    .Select(row => new { row.RosterPersonId, row.Date })
                    .ToArrayAsync(ct))
                .Select(row => (row.RosterPersonId, row.Date))
                .ToHashSet();

            RosterFillPlan plan = RosterRules.PlanFill(
                defaults.People, defaults.Positions, defaults.Venue, first, today, filled);

            int added = await FilledAsync(rosterId, plan.Add, ct);

            if (added > 0)
            {
                roster.UpdatedAtUtc = _clock.UtcNow;

                await _db.SaveChangesAsync(ct);
            }

            // A cell saved since the read above already holds its day, which
            // is a day kept, the same as one that was filled before.
            return new RosterFilledDto(
                added, plan.Kept + plan.Add.Length - added, plan.Skipped, from.ToString("yyyy-MM-dd"));
        }, ct);

    /// <summary>A fill's or a repeat's rows in one statement, each only where its cell is still empty and its person still on the roster. Cell saves take no lock, so any number of them can land between the read and the write; a retry would only meet the next one, so a clash is skipped rather than failed, and the rows go in the key's order, as a cell save's do, so the two never wait on each other in a ring. Nor does removing a person: the join holds each person it finds, so a removal under way is waited for and its person left out, where the foreign key would have refused the whole statement.</summary>
    private Task<int> FilledAsync(int rosterId, RosterShift[] add, CancellationToken ct)
    {
        if (add.Length == 0) return Task.FromResult(0);

        int[] people = add.Select(shift => shift.RosterPersonId).ToArray();
        DateOnly[] dates = add.Select(shift => shift.Date).ToArray();
        TimeOnly?[] starts = add.Select(shift => shift.StartTime).ToArray();
        TimeOnly?[] ends = add.Select(shift => shift.EndTime).ToArray();
        int?[] positions = add.Select(shift => shift.RosterPositionId).ToArray();

        return _db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "RosterShifts" ("RosterId", "RosterPersonId", "Date", "StartTime", "EndTime", "RosterPositionId")
            SELECT {rosterId}, v.p, v.d, v.s, v.e, v.q
            FROM unnest({people}::int[], {dates}::date[], {starts}::time[], {ends}::time[], {positions}::int[]) AS v(p, d, s, e, q)
            JOIN "RosterPeople" p ON p."Id" = v.p AND p."RosterId" = {rosterId}
            ORDER BY v.p, v.d
            FOR KEY SHARE OF p
            ON CONFLICT ("RosterPersonId", "Date") DO NOTHING
            """,
            ct);
    }

    /// <summary>Takes everything off a month from the owner's today on, timed or not. The days before stay: they are what happened. No lock: a cell saved at the same moment lands before this and goes, or after and stays.</summary>
    public async Task<RosterClearedDto> ClearAsync(int rosterId, int userId, RosterFillDto? request, CancellationToken ct)
    {
        await OwnsAsync(rosterId, userId, ct);

        DateOnly first = RosterRules.RequireMonth(request?.month);
        DateOnly last = RosterRules.LastDay(first);
        DateOnly from = RosterRules.FillsFrom(first, await OwnersTodayAsync(userId, ct));

        if (from > last) throw new ValidationException("That month is over.", ErrorCodes.RosterMonthOver);

        int cleared = await _db.RosterShifts
            .Where(row => row.RosterId == rosterId && row.Date >= from && row.Date <= last)
            .ExecuteDeleteAsync(ct);

        if (cleared > 0) await TouchAsync(rosterId, ct);

        return new RosterClearedDto(cleared, from.ToString("yyyy-MM-dd"));
    }

    // ==== The link ====

    /// <summary>Turns the link on. A slug already out there is replaced, which is what kills it.</summary>
    public Task<RosterShareDto> ShareAsync(int rosterId, int userId, CancellationToken ct)
        => RetriedAsync(async () =>
        {
            await OwnsAsync(rosterId, userId, ct);

            string slug = GigListing.NewSlug();

            await TouchAsync(rosterId, ct, set => set.SetProperty(row => row.ShareSlug, slug));

            return new RosterShareDto(slug);
        });

    public async Task UnshareAsync(int rosterId, int userId, CancellationToken ct)
    {
        await OwnsAsync(rosterId, userId, ct);

        await TouchAsync(rosterId, ct, set => set.SetProperty(row => row.ShareSlug, (string?)null));
    }

    /// <summary>What a link shows for a month, the current one where none was named, or null where the slug opens nothing. Six reads, however many people are on it.</summary>
    public async Task<RosterPageRead?> PageAsync(string slug, string? shown, CancellationToken ct)
    {
        var roster = await _db.Rosters
            .AsNoTracking()
            .Where(row => row.ShareSlug == slug)
            .Select(row => new { row.Id, row.UserId, row.Title, row.VenueHours })
            .FirstOrDefaultAsync(ct);

        if (roster is null) return null;

        // The page has no script to ask the reader's clock, and the crew works
        // where the owner does, so today is the owner's date and not the server's.
        DateOnly today = await OwnersTodayAsync(roster.UserId, ct);

        DateOnly month = RosterRules.TryMonth(shown) ?? new DateOnly(today.Year, today.Month, 1);
        DateOnly last = RosterRules.LastDay(month);

        // The positions' names come along through the links, so the positions
        // cost no read of their own; the foreign keys leave no stale one behind.
        var rows = await _db.RosterPeople
            .AsNoTracking()
            .Where(row => row.RosterId == roster.Id)
            .OrderBy(row => row.Id)
            .Select(row => new
            {
                row.Id,
                row.Name,
                row.Colour,
                row.RosterPositionId,
                Position = row.RosterPosition != null ? row.RosterPosition.Name : null,
                More = row.MorePositions!
                    .Select(more => new { more.RosterPositionId, more.Rank, more.Position!.Name })
                    .ToArray(),
            })
            .ToArrayAsync(ct);

        var names = rows
            .SelectMany(row => row.More
                .Select(more => (Id: more.RosterPositionId, more.Name))
                .Prepend((Id: row.RosterPositionId ?? 0, Name: row.Position ?? "")))
            .Where(position => position.Id != 0)
            .DistinctBy(position => position.Id)
            .ToDictionary(position => position.Id, position => position.Name);

        var people = rows
            .Select(row => new RosterPerson
            {
                Id = row.Id,
                Name = row.Name,
                Colour = row.Colour,
                RosterPositionId = row.RosterPositionId,
                MorePositions = row.More
                    .Select(more => new RosterPersonPosition { RosterPositionId = more.RosterPositionId, Rank = more.Rank })
                    .ToList(),
            })
            .ToArray();

        var positions = names
            .Select(position => new RosterPosition { Id = position.Key, Name = position.Value })
            .ToArray();

        var shifts = await _db.RosterShifts
            .AsNoTracking()
            .Where(row => row.RosterId == roster.Id && row.Date >= month && row.Date <= last)
            .Select(row => new { row.RosterPersonId, row.Date, row.StartTime, row.EndTime, row.RosterPositionId })
            .ToArrayAsync(ct);

        var byPerson = shifts.ToLookup(row => row.RosterPersonId);

        // A position named only where it is not the one the person's group
        // already says.
        string? Other(RosterPerson person, int? stored)
            => RosterRules.PositionOf(person, stored) is int id && id != RosterRules.MainPosition(person)
                ? names.GetValueOrDefault(id)
                : null;

        var groups = RosterRules.Grouped(people, positions);

        return new RosterPageRead(
            roster.Title,
            month,
            today,
            [.. roster.VenueHours ?? []],
            groups
                .Select(group => new RosterPageGroup(
                    group.Position?.Name,
                    group.People
                        .Select(person => new RosterPagePerson(
                            person.Name,
                            person.Colour,
                            RosterRules.PositionIds(person).Skip(1).Select(id => names.GetValueOrDefault(id)).OfType<string>().ToArray(),
                            byPerson[person.Id]
                                .Select(row => new RosterPageShift(row.Date, row.StartTime, row.EndTime, Other(person, row.RosterPositionId)))
                                .ToArray()))
                        .ToArray()))
                .ToArray());
    }

    private static RosterDto ToDto(Roster roster)
    {
        RosterPosition[] positions = (roster.Positions ?? []).OrderBy(position => position.Id).ToArray();

        return new RosterDto(
            roster.Id,
            roster.Title,
            roster.ShareSlug,
            RosterRules.WeekDto(roster.VenueHours),
            positions.Select(RosterRules.PositionDto).ToArray(),
            (roster.People ?? []).OrderBy(person => person.Id).Select(person => RosterRules.PersonDto(person, positions)).ToArray());
    }
}
