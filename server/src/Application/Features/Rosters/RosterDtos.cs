using Shifter.Application.Features.Business.DTOs;
using Shifter.Domain.Entities;

namespace Shifter.Application.Features.Rosters;

/// <summary>Where somebody's usual hours come from. A position is "none", "own" or "venue"; a person is "inherit" or "own". Times are "HH:mm" and set only for "own", whose week_hours are the weekdays that run other hours.</summary>
public record RosterHoursDto(string? mode, string? start_time, string? end_time, WeekHoursDto[]? week_hours);

/// <summary>The days somebody usually works: "none", "weekdays" (ISO, ascending), or "cycle", on days and off days in step with from, a "yyyy-MM-dd" the rhythm runs both ways from.</summary>
public record RosterPatternDto(string? kind, int[]? weekdays, int? on, int? off, string? from);

public record RosterPositionDto(int id, string name, RosterHoursDto hours);

// Compat (README, «Версия приложения и ветки совместимости»): position by name goes once ClientPolicy MinSupported on both
// phones is a build that reads position_id, as every build since the store release does.
/// <summary>A person as the owner's screens read them. Position_ids are all their positions in order, the main one first; position_id and position are that main one, its id and its name, which is all a client from before more positions reads.</summary>
public record RosterPersonDto(
    int id,
    string name,
    int? position_id,
    string? position,
    string colour,
    RosterHoursDto hours,
    RosterPatternDto pattern,
    int[] position_ids);

/// <summary>One roster in the owner's list. People travel as they do on the month, so a client reads one shape.</summary>
public record RosterDto(
    int id,
    string title,
    string? share_slug,
    WeekHoursDto[] venue_hours,
    RosterPositionDto[] positions,
    RosterPersonDto[] people);

public record RosterSaveDto(string? title);

// Compat (README, «Версия приложения и ветки совместимости»): a body without hours and pattern goes once ClientPolicy
// MinSupported on both phones is a build that sends them, as every build since the store release does.
// Compat (README, «Версия приложения и ветки совместимости»): position_id alone goes once ClientPolicy MinSupported on both
// phones is a build that sends position_ids.
/// <summary>A body with position_ids names every position the person holds, the main one first. Without them it is a client from before more positions, which names the main one alone and leaves the others as they are: by id when the body carries hours or pattern, in words when it carries neither.</summary>
public record RosterPersonSaveDto(
    string? name,
    string? position,
    string? colour,
    int? position_id = null,
    RosterHoursDto? hours = null,
    RosterPatternDto? pattern = null,
    int[]? position_ids = null);

/// <summary>The person as saved, and how many of their shifts to come moved with their usual hours.</summary>
public record RosterPersonSavedDto(
    int id,
    string name,
    int? position_id,
    string? position,
    string colour,
    RosterHoursDto hours,
    RosterPatternDto pattern,
    int[] position_ids,
    int restamped);

/// <summary>One filled cell. Times are "HH:mm", both or neither: neither is a day worked at no set time. A shift running past midnight is held on its start date. Position_id is the position the day is worked at, the person's main one unless it says another; null only for somebody with no position.</summary>
public record RosterShiftDto(int person_id, string date, string? start_time, string? end_time, int? position_id);

public record RosterMonthDto(
    int id,
    string title,
    string? share_slug,
    string month,
    WeekHoursDto[] venue_hours,
    RosterPositionDto[] positions,
    RosterPersonDto[] people,
    RosterShiftDto[] shifts);

/// <summary>The venue's open weekdays, the whole list at once. Empty is not set.</summary>
public record RosterVenueSaveDto(WeekHoursDto[]? venue_hours);

public record RosterVenueSavedDto(WeekHoursDto[] venue_hours, int restamped);

/// <summary>Null hours are none on a new position and left as they are on one already there.</summary>
public record RosterPositionSaveDto(string? name, RosterHoursDto? hours);

public record RosterPositionSavedDto(int id, string name, RosterHoursDto hours, int restamped);

/// <summary>Shifts to come that sat at somebody's old usual hours and were moved to the new ones.</summary>
public record RosterRestampedDto(int restamped);

/// <summary>Position_id is the position the day is worked at, one the person holds. Left out, as a client from before more positions leaves it, the day keeps the position it had, and a new one takes the main one.</summary>
public record RosterCellSetDto(int person_id, string? date, string? start_time, string? end_time, int? position_id = null);

public record RosterCellClearDto(int person_id, string? date);

/// <summary>A batch of edits, all of it or none. A cell named twice ends as the last entry says, and clear is read after set.</summary>
public record RosterCellsDto(RosterCellSetDto?[]? set, RosterCellClearDto?[]? clear);

public record RosterRepeatDto(string? month);

/// <summary>Cells filled, and cells that already held a shift and were left alone.</summary>
public record RosterRepeatedDto(int added, int kept);

/// <summary>The body of both fill and clear.</summary>
public record RosterFillDto(string? month);

/// <summary>Usual days put on, usual days already filled and left alone, and empty usual days skipped because the venue is closed, all from the date the fill started.</summary>
public record RosterFilledDto(int added, int kept, int skipped, string from);

public record RosterClearedDto(int cleared, string from);

public record RosterShareDto(string share_slug);

/// <summary>A cell as the batch settled it: empty, filled with hours, or filled with none. A null position is the one the cell already has.</summary>
public readonly record struct RosterCell(int PersonId, DateOnly Date, bool Filled, TimeOnly? Start, TimeOnly? End, int? PositionId);

/// <summary>Everything that decides people's usual hours, as it stood before a save or stands after it.</summary>
public sealed record RosterDefaults(
    IReadOnlyCollection<WeekdayHours> Venue,
    IReadOnlyCollection<RosterPosition> Positions,
    IReadOnlyList<RosterPerson> People);

/// <summary>On this person's days of this weekday under this position, as a shift's column holds it, a timed shift still at the old hours takes the new ones. Null new hours are no set time.</summary>
public readonly record struct RosterRestamp(
    int PersonId, int? Position, int Weekday, TimeOnly OldStart, TimeOnly OldEnd, TimeOnly? NewStart, TimeOnly? NewEnd);

/// <summary>This person's shifts whose position column holds From are to hold To.</summary>
public readonly record struct RosterRemap(int PersonId, int? From, int? To);

/// <summary>What a fill puts on, ordered by date and then person; the rows carry no roster, which the service sets.</summary>
public sealed record RosterFillPlan(RosterShift[] Add, int Kept, int Skipped);

/// <summary>People under one position, in display order. A null position is the people with none, always last.</summary>
public sealed record RosterGroup(RosterPosition? Position, RosterPerson[] People);

/// <summary>Everything a link may show. No id and no owner, so neither can reach the page. Today is the date on the owner's clock, which gives away nothing else about them.</summary>
public sealed record RosterPageRead(
    string Title, DateOnly Month, DateOnly Today, WeekdayHours[] Venue, RosterPageGroup[] Groups);

/// <summary>People under one position, in the order the owner's screen shows them. A null name is the people with no position, always last.</summary>
public sealed record RosterPageGroup(string? Position, RosterPagePerson[] People);

/// <summary>Also is the names of their positions besides the main one, which their group already says.</summary>
public sealed record RosterPagePerson(string Name, string Colour, string[] Also, RosterPageShift[] Shifts);

/// <summary>Null hours are a day worked at no set time. Position is named only for a day worked at another than the person's main one.</summary>
public readonly record struct RosterPageShift(DateOnly Date, TimeOnly? Start, TimeOnly? End, string? Position = null);
