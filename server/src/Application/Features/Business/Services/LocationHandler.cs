using System.Text.RegularExpressions;
using Shifter.Application.Common.Time;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Business.Services;

public partial class LocationHandler : ILocationHandler
{
    private const int NameMaxLength = 60;

    /// <summary>The longest name a place keeps.</summary>
    public const int NameLimit = NameMaxLength;

    private readonly IShifterCommand _shifterCommand;
    private readonly IShifterQuery _shifterQuery;
    private readonly AppClock _clock;
    private readonly UserToday? _today;

    public LocationHandler(
        IShifterCommand shifterCommand,
        IShifterQuery shifterQuery,
        AppClock? clock = null,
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

    public async Task<LocationDto[]> ListAsync(
        int userId,
        bool includeArchived,
        CancellationToken ct)
    {
        Location[] locations = await _shifterQuery.GetLocationsAsync(userId, includeArchived, ct);

        DateOnly today = await TodayAsync(userId, ct);

        return locations.Select(place => ToDto(place, today)).ToArray();
    }

    public async Task<LocationDto> CreateAsync(
        LocationCreateDto request,
        int userId,
        CancellationToken ct)
    {
        Location location = new Location() { UserId = userId, Name = string.Empty };

        Apply(request, location);

        if (! await _shifterCommand.AddLocationAsync(location, ct))
            throw new ForbiddenException("Can`t add location.", ErrorCodes.SaveFailed);

        return ToDto(location, await TodayAsync(userId, ct));
    }

    public async Task<LocationDto> UpdateAsync(
        LocationCreateDto request,
        int userId,
        int id,
        CancellationToken ct)
    {
        Location location = await _shifterQuery.GetLocationAsync(userId, id, ct)
            ?? throw new NotFoundException("Location does not exist.", ErrorCodes.LocationMissing);

        // Safe to change: pay is snapshotted onto each placement, and a period
        // boundary only affects how future totals are grouped.
        Apply(request, location);

        await _shifterCommand.SaveAsync(ct);

        return ToDto(location, await TodayAsync(userId, ct));
    }

    public async Task<LocationDto> SetArchivedAsync(
        int userId,
        int id,
        bool archived,
        CancellationToken ct)
    {
        Location location = await _shifterQuery.GetLocationAsync(userId, id, ct)
            ?? throw new NotFoundException("Location does not exist.", ErrorCodes.LocationMissing);

        if (archived) location.ToArchive();
        else location.Restore();

        await _shifterCommand.SaveAsync(ct);

        return ToDto(location, await TodayAsync(userId, ct));
    }

    public async Task DeleteAsync(int userId, int id, bool detach, CancellationToken ct)
    {
        Location location = await _shifterQuery.GetLocationAsync(userId, id, ct)
            ?? throw new NotFoundException("Location does not exist.", ErrorCodes.LocationMissing);

        int shifts = await _shifterCommand.CountShiftsAtLocationAsync(id, ct);

        // Deleting takes the place off every shift that used it, and with it
        // that place's tip-out, meal and tax rules — so days already worked
        // stop being worth what they were. That is a real consequence and the
        // caller has to ask for it explicitly; refusing outright, as this used
        // to, left no way to remove a place that was simply a mistake.
        if (shifts > 0 && !detach)
        {
            throw new ConflictException(
                $"{shifts} shifts still use this place. Delete it anyway to "
                + "remove it from them, or archive it to keep the history.",
                "location.in_use",
                shifts);
        }

        if (shifts > 0) await _shifterCommand.DetachShiftsFromLocationAsync(id, ct);

        await _shifterCommand.DeleteLocationAsync(location, ct);
    }

    private static void Apply(LocationCreateDto request, Location location)
    {
        if (string.IsNullOrWhiteSpace(request.name))
            throw new ValidationException("Name is empty.", ErrorCodes.FieldRequired);

        if (request.name.Length > NameMaxLength)
            throw new ValidationException($"Name must be at most {NameMaxLength} characters.", ErrorCodes.FieldTooLong);

        if (!HexColour().IsMatch(request.colour ?? string.Empty))
            throw new ValidationException("Colour must be a hex value like #1F3A5F.", ErrorCodes.ColourFormat);

        // 29 to 31 do not exist in every month, so a payday there would skip
        // periods; the calculator clamps, and rejecting here says so plainly.
        if (request.pay_day is < 1 or > 28)
            throw new ValidationException("Pay day must be between 1 and 28.", ErrorCodes.MonthDay);

        location.Name = request.name.Trim();
        location.Address = string.IsNullOrWhiteSpace(request.address) ? null : request.address.Trim();
        // Null means the client never heard of cities and must not clear one
        // set on another screen; the empty string is the explicit «unsay it».
        if (request.city is not null)
            location.City = string.IsNullOrWhiteSpace(request.city)
                ? null
                : request.city.Trim()[..Math.Min(40, request.city.Trim().Length)];

        // Both or neither, and on the planet: a half-set coordinate would put
        // the nudge in the Gulf of Guinea.
        if (request.latitude.HasValue != request.longitude.HasValue)
            throw new ValidationException("Latitude and longitude come together.", ErrorCodes.LocationCoordinates);

        if (request.latitude is double latitude && request.longitude is double longitude)
        {
            if (latitude is < -90 or > 90 || longitude is < -180 or > 180)
                throw new ValidationException("Those coordinates are not on Earth.", ErrorCodes.LocationCoordinates);

            location.Latitude = latitude;
            location.Longitude = longitude;
        }
        else
        {
            location.Latitude = null;
            location.Longitude = null;
        }
        location.Colour = request.colour!.ToUpperInvariant();
        location.PayPeriod = ParsePeriod(request.pay_period);
        location.PayDay = request.pay_day;
        location.PayAnchor = request.pay_anchor ?? location.PayAnchor;

        // An empty cycle is not a missing answer, it is the answer: the
        // commission is paid with everything else, which is what almost every
        // place does.
        if (string.IsNullOrWhiteSpace(request.sales_pay_period))
        {
            location.SalesPayPeriod = null;
        }
        else
        {
            if (request.sales_pay_day is < 1 or > 28)
                throw new ValidationException("Commission pay day must be between 1 and 28.", ErrorCodes.MonthDay);

            location.SalesPayPeriod = ParsePeriod(request.sales_pay_period);
            location.SalesPayDay = request.sales_pay_day;
            location.SalesPayAnchor = request.sales_pay_anchor ?? location.SalesPayAnchor;
        }

        // A threshold of zero would make every hour overtime; a multiplier
        // below one would make overtime pay less than normal time.
        if (request.overtime_weekly_hours is < 1 or > 168)
            throw new ValidationException("Overtime threshold must be between 1 and 168 hours.", ErrorCodes.LocationOvertimeHours);

        if (request.overtime_multiplier < 1)
            throw new ValidationException("Overtime multiplier cannot be below 1.", ErrorCodes.LocationOvertimeRate);

        location.OvertimeWeeklyHours = request.overtime_weekly_hours;
        location.OvertimeMultiplier = request.overtime_multiplier;

        // A multiplier below one would quietly pay people less for nights,
        // which is the opposite of what this rule is for.
        if (request.night_multiplier is < 1m or > 3m)
            throw new ValidationException("The night multiplier lives between 1 and 3.", ErrorCodes.LocationMultiplier);

        if (request.public_holiday_multiplier is < 1m or > 3m)
            throw new ValidationException("The holiday multiplier lives between 1 and 3.", ErrorCodes.LocationMultiplier);

        if (!string.IsNullOrWhiteSpace(request.holiday_country)
            && !Holidays.Countries.Contains(request.holiday_country.ToUpperInvariant()))
            throw new ValidationException("Unknown holiday calendar.", ErrorCodes.FieldChoice);

        location.NightMultiplier = request.night_multiplier;
        location.PublicHolidayMultiplier = request.public_holiday_multiplier;

        if (request.premiums_stack is bool stack) location.PremiumsStack = stack;
        location.HolidayCountry = request.holiday_country?.ToUpperInvariant() ?? "";

        if (TimeOnly.TryParseExact(request.night_from, "HH:mm", out TimeOnly nightFrom))
            location.NightFrom = nightFrom;

        if (TimeOnly.TryParseExact(request.night_to, "HH:mm", out TimeOnly nightTo))
            location.NightTo = nightTo;

        if (request.tip_out_of_tips_percent is < 0 or > 100
            || request.tip_out_of_sales_percent is < 0 or > 100)
        {
            throw new ValidationException("Tip-out must be between 0 and 100 percent.", ErrorCodes.PercentRange);
        }

        location.TipOutOfTipsPercent = request.tip_out_of_tips_percent;
        location.TipOutOfSalesPercent = request.tip_out_of_sales_percent;

        if (request.meal_deduction < 0)
            throw new ValidationException("Meal deduction cannot be negative.", ErrorCodes.MoneyNegative);

        location.MealDeduction = request.meal_deduction;

        if (request.auto_break_after_hours is < 0m or > 24m)
            throw new ValidationException("The automatic break threshold must be within a day.", ErrorCodes.LocationBreakThreshold);

        if (request.auto_break_minutes is < 0 or > 480)
            throw new ValidationException("An automatic break must be under eight hours.", ErrorCodes.LocationBreakLong);

        if (request.minimum_hourly < 0m)
            throw new ValidationException("A floor cannot be negative.", ErrorCodes.MoneyNegative);

        // Half a rule is no rule: a threshold with no minutes, or minutes with
        // no threshold, would silently do nothing.
        location.AutoBreakAfterHours =
            request.auto_break_minutes > 0 ? request.auto_break_after_hours : 0m;
        location.AutoBreakMinutes =
            request.auto_break_after_hours > 0m ? request.auto_break_minutes : 0;
        location.MinimumHourly = request.minimum_hourly;

        // A journey longer than a working day is a typo, not a commute. The
        // cap is deliberately generous — some people really do travel two
        // hours each way — and only refuses what cannot be true.
        if (request.commute_minutes is < 0 or > 600)
            throw new ValidationException("A one-way journey must be under ten hours.", ErrorCodes.LocationJourneyLong);

        if (request.commute_cost < 0m)
            throw new ValidationException("A fare cannot be negative.", ErrorCodes.MoneyNegative);

        location.CommuteMinutes = request.commute_minutes;
        location.CommuteCost = request.commute_cost;

        if (request.tax_percent is < 0 or > 100)
            throw new ValidationException("Tax must be between 0 and 100 percent.", ErrorCodes.PercentRange);

        if (request.holiday_percent is < 0 or > 100)
            throw new ValidationException("Holiday pay must be between 0 and 100 percent.", ErrorCodes.PercentRange);

        location.TaxPercent = request.tax_percent;
        location.TaxTips = request.tax_tips;
        location.HolidayPercent = request.holiday_percent;

        // Three letters or nothing: an empty value means the place pays in
        // whatever the app is set to, which is the common case.
        string currency = (request.currency ?? string.Empty).Trim().ToUpperInvariant();

        if (currency.Length is not 0 and not 3)
            throw new ValidationException("Currency must be a three-letter code such as EUR.", "currency.format");

        // A real currency, or the totals cannot say what they are in. A code
        // saved before this was checked is let stand, so a place nobody is
        // renaming its currency on can still be edited.
        if (currency.Length == 3
            && !Money.IsoCurrencies.Contains(currency)
            && currency != location.Currency)
            throw new ValidationException("Currency must be an ISO 4217 code such as EUR.", "currency.unknown");

        location.Currency = currency;
    }

    internal static LocationDto ToDto(Location location, DateOnly today)
    {
        // The date is handed in rather than read from the machine: "today" is
        // a local question, and UTC answers it wrong for three hours a night.
        var (from, to) = PayPeriodCalculator.PeriodFor(location, today);

        return new LocationDto(
            location.Id,
            location.Name,
            location.Address,
            location.Colour,
            PeriodName(location.PayPeriod),
            location.PayDay,
            location.PayAnchor,
            from,
            to,
            location.OvertimeWeeklyHours,
            location.OvertimeMultiplier,
            location.NightMultiplier,
            location.NightFrom.ToString("HH:mm"),
            location.NightTo.ToString("HH:mm"),
            location.PublicHolidayMultiplier,
            location.HolidayCountry,
            location.TipOutOfTipsPercent,
            location.TipOutOfSalesPercent,
            location.MealDeduction,
            location.TaxPercent,
            location.TaxTips,
            location.HolidayPercent,
            location.Currency,
            location.Archived,
            location.SalesPayPeriod is PayPeriod sales ? PeriodName(sales) : string.Empty,
            location.SalesPayDay,
            location.SalesPayAnchor,
            location.Latitude,
            location.Longitude,
            location.AutoBreakAfterHours,
            location.AutoBreakMinutes,
            location.MinimumHourly,
            location.CommuteMinutes,
            location.CommuteCost,
            location.City ?? string.Empty,
            location.PremiumsStack
        );
    }

    internal static string PeriodName(PayPeriod period) => period switch
    {
        PayPeriod.Monthly => "monthly",
        PayPeriod.SemiMonthly => "semimonthly",
        PayPeriod.BiWeekly => "biweekly",
        PayPeriod.Weekly => "weekly",
        _ => "monthly"
    };

    private static PayPeriod ParsePeriod(string? value) => value?.ToLowerInvariant() switch
    {
        "monthly" => PayPeriod.Monthly,
        "semimonthly" => PayPeriod.SemiMonthly,
        "biweekly" => PayPeriod.BiWeekly,
        "weekly" => PayPeriod.Weekly,
        _ => throw new ValidationException(
            "pay_period must be one of: monthly, semimonthly, biweekly, weekly.", ErrorCodes.FieldChoice)
    };

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();
}
