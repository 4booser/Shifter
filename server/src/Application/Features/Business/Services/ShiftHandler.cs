using System.Text.RegularExpressions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Business.Services;

public partial class ShiftHandler : IShiftHandler
{
    private const int NameMaxLength = 40;

    private readonly IShifterCommand _shifterCommand;
    private readonly IShifterQuery _shifterQuery;
    private readonly AppClock _clock;
    private readonly UserToday? _today;

    public ShiftHandler(
        IShifterCommand shifterCommand,
        IShifterQuery shifterQuery,
        AppClock? clock = null,
        // Optional so the unit tests, which build this by hand around fakes,
        // need nothing that reads a database.
        UserToday? today = null)
    {
        _shifterCommand = shifterCommand;
        _shifterQuery = shifterQuery;
        _clock = clock ?? new AppClock();
        _today = today;
    }

    /// <summary>The date on the person's own clock; the app's when nothing here can ask where they are.</summary>
    private Task<DateOnly> TodayAsync(int userId, CancellationToken ct)
        => _today is null ? Task.FromResult(_clock.Today) : _today.OfAsync(userId, ct);

    public async Task<ShiftDto[]> ListAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
    {
        Shift[] shifts = await _shifterQuery.GetShiftsAsync(userId, includeArchived, ct);

        return shifts.Select(ToDto).ToArray();
    }

    public async Task<ShiftDto> CreateAsync(
        ShiftCreateDto request,
        int userId,
        CancellationToken ct)
    {
        Shift shift = new Shift()
        {
            UserId = userId,
            Name = string.Empty,
            StartTime = TimeOnly.MinValue,
            EndTime = TimeOnly.MinValue
        };

        Apply(request, shift);

        if (! await _shifterCommand.AddShiftAsync(shift, ct))
            throw new ForbiddenException("Can`t add shift.", ErrorCodes.SaveFailed);

        // Re-read so the location navigation is populated: the response carries
        // the place's name and colour, and a freshly built entity has neither.
        return ToDto(await _shifterQuery.GetShiftAsync(userId, shift.Id, ct) ?? shift);
    }

    public async Task<ShiftDto> UpdateAsync(
        ShiftCreateDto request,
        int userId,
        int id,
        CancellationToken ct)
    {
        Shift shift = await _shifterQuery.GetShiftAsync(userId, id, ct)
            ?? throw new NotFoundException("Shift does not exist.", ErrorCodes.ShiftMissing);

        Shift before = shift.HoursCopy();

        Apply(request, shift);

        // A placement keeps the terms it was made under, so a new rate only
        // reaches the shifts placed from here on. Hours are the one exception:
        // a shift that has not happened yet should run the hours the template
        // now says, or the plan on the calendar is simply wrong. Not happened
        // yet on the person's own clock: tonight in New York is still ahead
        // of them after midnight in Kyiv.
        await _shifterCommand.RetimePlannedAsync(before, shift, await TodayAsync(userId, ct), ct);

        await _shifterCommand.SaveAsync(ct);

        return ToDto(await _shifterQuery.GetShiftAsync(userId, shift.Id, ct) ?? shift);
    }

    public async Task<ShiftDto> SetArchivedAsync(
        int userId,
        int id,
        bool archived,
        CancellationToken ct)
    {
        Shift shift = await _shifterQuery.GetShiftAsync(userId, id, ct)
            ?? throw new NotFoundException("Shift does not exist.", ErrorCodes.ShiftMissing);

        if (archived) shift.ToArchive();
        else shift.Restore();

        await _shifterCommand.SaveAsync(ct);

        return ToDto(shift);
    }

    /// <summary>The longest name a template keeps.</summary>
    public const int NameLimit = NameMaxLength;

    /// <summary>
    /// Why a template's name, hours or rate cannot be kept, or null where they
    /// can. Asked by the template form and by the spreadsheet import, which
    /// makes templates of its own and must not make one the form would refuse.
    /// </summary>
    public static ShiftRefusal? Refusal(ShiftCreateDto request)
    {
        if (string.IsNullOrWhiteSpace(request.name))
            return new("Name is empty.", ErrorCodes.FieldRequired);

        if (request.name.Length > NameMaxLength)
            return new($"Name must be at most {NameMaxLength} characters.", ErrorCodes.FieldTooLong);

        if (!TimeOnly.TryParseExact(request.start_time, "HH:mm", out TimeOnly start))
            return new("start_time must look like HH:mm.", ErrorCodes.TimeFormat);

        if (!TimeOnly.TryParseExact(request.end_time, "HH:mm", out TimeOnly end))
            return new("end_time must look like HH:mm.", ErrorCodes.TimeFormat);

        // Equal times would mean a zero-length shift, which is never intended;
        // end < start is fine and simply means the shift runs past midnight.
        if (start == end)
            return new("Start and end time must differ.", ErrorCodes.TimeSame);

        return SalaryRefusal(request.salary_amount);
    }

    /// <summary>Why a rate or a day's pay cannot be kept, or null where it can.</summary>
    public static ShiftRefusal? SalaryRefusal(decimal? amount)
    {
        if (amount < 0)
            return new("Salary cannot be negative.", ErrorCodes.MoneyNegative);

        if (MoneyLimits.Exceeds(amount))
            return new(MoneyLimits.TooLarge, ErrorCodes.MoneyTooLarge);

        return null;
    }

    /// <summary>Validation and assignment, shared by create and update.</summary>
    private static void Apply(ShiftCreateDto request, Shift shift)
    {
        if (Refusal(request) is { } refusal)
            throw new ValidationException(refusal.Message, refusal.Code);

        TimeOnly start = ParseTime(request.start_time, "start_time");
        TimeOnly end = ParseTime(request.end_time, "end_time");

        if (request.symbol?.Length > 8)
            throw new ValidationException("Symbol is too long for a badge.", ErrorCodes.FieldTooLong);

        // The break has to leave something behind to pay for: a break as long
        // as the shift means nobody was on the clock at all.
        TimeSpan length = Span(start, end);

        if (request.break_minutes < 0)
            throw new ValidationException("Break cannot be negative.", ErrorCodes.BreakNegative);

        if (request.break_minutes >= length.TotalMinutes)
            throw new ValidationException("Break must be shorter than the shift.", ErrorCodes.BreakLong);

        // Against whatever the weekdays will hold after this save, so an older
        // client lengthening the break cannot leave a short Friday unpaid.
        List<WeekdayHours>? week = ParseWeekHours(request.week_hours);

        foreach (WeekdayHours entry in week ?? shift.WeekHours)
        {
            if (request.break_minutes >= Span(entry.StartTime, entry.EndTime).TotalMinutes)
                throw new ValidationException("Break must be shorter than the shift on every weekday.", ErrorCodes.BreakLong);
        }

        shift.Name = request.name.Trim();
        // Trimmed to a couple of graphemes: the badge is a badge, and an emoji
        // with skin tone or ZWJ still fits inside four UTF-16 units.
        shift.Symbol = string.IsNullOrWhiteSpace(request.symbol)
            ? null
            : request.symbol.Trim();
        shift.LocationId = request.location_id;
        shift.Colour = NormaliseColour(request.colour);
        shift.PaintsDay = request.paints_day;
        shift.StartTime = start;
        shift.EndTime = end;

        // Compat (README, «Версия приложения и ветки совместимости»): goes once ClientPolicy MinSupported on both phones is a
        // build that sends week_hours and auto_clock with every save.
        // Null is an older client, which knows nothing of either field and
        // must not wipe them by saving the fields it does know.
        if (week is not null) shift.WeekHours = week;
        if (request.auto_clock is bool autoClock) shift.AutoClock = autoClock;

        shift.SalaryPeriod = ParsePeriod(request.salary_period);
        shift.SalaryAmount = request.salary_amount;
        shift.RevenuePercent = Share(request.revenue_percent);
        shift.TipSource = ParseTipSource(request.tip_source);
        shift.TipPoolPercent = shift.TipSource == TipSource.Pool
            ? Share(request.tip_pool_percent)
            // A percentage kept against a personal-tips template is a trap for
            // whoever switches it back later, so it does not survive the save.
            : null;

        // One unpaid stretch per template rather than a named list: the entity
        // supports several, but a shift with two separately timed breaks is not
        // something anyone has asked to type in.
        shift.Breaks = request.break_minutes > 0
            ? [new Break { Duration = TimeSpan.FromMinutes(request.break_minutes) }]
            : [];
    }

    internal static ShiftDto ToDto(Shift shift) => new ShiftDto(
        shift.Id,
        shift.Name,
        shift.Symbol,
        shift.StartTime.ToString("HH:mm"),
        shift.EndTime.ToString("HH:mm"),
        PeriodName(shift.SalaryPeriod),
        shift.SalaryAmount,
        shift.RevenuePercent,
        shift.TipSource == TipSource.Pool ? "pool" : "personal",
        shift.TipPoolPercent,
        (int)Math.Round((shift.Duration - shift.PaidDuration).TotalMinutes),
        Math.Round(shift.PaidDuration.TotalHours, 2),
        shift.LocationId,
        shift.Location?.Name,
        shift.Location?.Colour,
        shift.Colour,
        // Worked out here rather than in the client, so the calendar, the rota
        // and the share card cannot each answer it differently.
        shift.Colour ?? shift.Location?.Colour,
        shift.PaintsDay,
        shift.Archived,
        shift.WeekHours
            .Select(entry => new WeekHoursDto(
                entry.Weekday,
                entry.StartTime.ToString("HH:mm"),
                entry.EndTime.ToString("HH:mm")))
            .ToArray(),
        shift.AutoClock
    );

    private static TimeSpan Span(TimeOnly start, TimeOnly end)
        => start <= end ? end - start : end - start + TimeSpan.FromDays(1);

    /// <summary>The weekdays a save named, in order, or null when it named none at all.</summary>
    private static List<WeekdayHours>? ParseWeekHours(WeekHoursDto[]? entries)
    {
        if (entries is null) return null;

        List<WeekdayHours> week = [];

        foreach (WeekHoursDto entry in entries)
        {
            if (entry.weekday is < 1 or > 7)
                throw new ValidationException("weekday must be from 1 to 7.", ErrorCodes.WeekdayRange);

            if (week.Any(known => known.Weekday == entry.weekday))
                throw new ValidationException("A weekday is listed more than once.", ErrorCodes.WeekdayRepeated);

            TimeOnly start = ParseTime(entry.start_time, "start_time");
            TimeOnly end = ParseTime(entry.end_time, "end_time");

            if (start == end)
                throw new ValidationException("Start and end time must differ.", ErrorCodes.TimeSame);

            week.Add(new WeekdayHours { Weekday = entry.weekday, StartTime = start, EndTime = end });
        }

        return week.OrderBy(entry => entry.Weekday).ToList();
    }

    private static TipSource ParseTipSource(string? value) =>
        value?.Trim().ToLowerInvariant() == "pool" ? TipSource.Pool : TipSource.Personal;

    /// <summary>A percentage worth storing: zero and nothing mean the same thing here, and anything outside nought to a…</summary>
    private static decimal? Share(decimal? value)
    {
        if (value is not decimal share || share <= 0m) return null;

        if (share > 100m)
            throw new ValidationException("A percentage cannot be over 100.", ErrorCodes.PercentRange);

        return Math.Round(share, 2);
    }

    /// <summary>Empty and null both mean "take the place's colour": the client clears the swatch by sending either, and…</summary>
    private static string? NormaliseColour(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return null;

        string trimmed = colour.Trim();

        if (!HexColour().IsMatch(trimmed))
            throw new ValidationException("Colour must be a hex value like #1F3A5F.", ErrorCodes.ColourFormat);

        return trimmed.ToUpperInvariant();
    }

    internal static string PeriodName(SalaryPeriod period) => period switch
    {
        SalaryPeriod.Hour => "hour",
        SalaryPeriod.Day => "day",
        SalaryPeriod.Week => "week",
        SalaryPeriod.Month => "month",
        _ => "hour"
    };

    private static SalaryPeriod ParsePeriod(string? value) => value?.ToLowerInvariant() switch
    {
        "hour" => SalaryPeriod.Hour,
        "day" => SalaryPeriod.Day,
        "week" => SalaryPeriod.Week,
        "month" => SalaryPeriod.Month,
        _ => throw new ValidationException(
            "salary_period must be one of: hour, day, week, month.", ErrorCodes.FieldChoice)
    };

    private static TimeOnly ParseTime(string value, string field)
    {
        if (!TimeOnly.TryParseExact(value, "HH:mm", out TimeOnly parsed))
            throw new ValidationException($"{field} must look like HH:mm.", ErrorCodes.TimeFormat);

        return parsed;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();
}

/// <summary>Why a shift template cannot be kept: the words, and the code a client says them by.</summary>
public sealed record ShiftRefusal(string Message, string Code);
