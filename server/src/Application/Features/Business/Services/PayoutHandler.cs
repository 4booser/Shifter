using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Business.Services;

public class PayoutHandler : IPayoutHandler
{
    private const int NoteMaxLength = 200;

    private readonly IShifterCommand _shifterCommand;
    private readonly IShifterQuery _shifterQuery;

    /// <summary>Optional: without it a payment is still recorded, it simply carries no rate.</summary>
    private readonly Money.RateService? _rates;

    /// <summary>Optional like the rates: asked to fill in a rate that was not remembered when the payment was saved.</summary>
    private readonly Money.PayoutRateQueue? _later;

    public PayoutHandler(
        IShifterCommand shifterCommand,
        IShifterQuery shifterQuery,
        Money.RateService? rates = null,
        Money.PayoutRateQueue? later = null)
    {
        _shifterCommand = shifterCommand;
        _shifterQuery = shifterQuery;
        _rates = rates;
        _later = later;
    }

    /// <summary>The rate remembered for the day the money arrived, or none for now.</summary>
    // Only what is remembered. Writing a payment down never waits on the
    // bank, which can hang for minutes; a rate not remembered yet is filled
    // in afterwards, and until then the payment is simply not converted.
    private async Task<(decimal? Rate, DateOnly? On)> RateAsync(
        string currency, DateOnly receivedOn, CancellationToken ct)
    {
        if (_rates is null || currency.Length != 3
            || string.Equals(currency, "UAH", StringComparison.OrdinalIgnoreCase))
            return (null, null);

        // Money that has not arrived yet has no rate yet. Today's, written
        // onto it, would stay on it for good; left empty, it is filled in once
        // the day comes.
        if (receivedOn > DateOnly.FromDateTime(DateTime.UtcNow)) return (null, null);

        var found = await _rates.OnAsync([currency], receivedOn, ct, askBank: false);

        return found.TryGetValue(Money.NbuRateClient.Code(currency), out var pair)
            ? (pair.Rate, pair.On)
            : (null, null);
    }

    /// <summary>A payment saved in a foreign currency without its rate is put on the list to have it filled in.</summary>
    // After the save, so the sweep it wakes finds the payment written.
    private void FillLater(Payout payout)
    {
        if (payout.RateToBase is null && payout.Currency.Length == 3
            && !string.Equals(payout.Currency, "UAH", StringComparison.OrdinalIgnoreCase))
            _later?.Nudge();
    }

    public async Task<PayoutDto[]> ListAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        Payout[] payouts = await _shifterQuery.GetPayoutsAsync(userId, from, to, ct);

        return payouts.Select(ToDto).ToArray();
    }

    /// <summary>The three dates a payment cannot do without, and a floor under them.</summary>
    private static (DateOnly From, DateOnly To, DateOnly Received) Dates(PayoutCreateDto request)
    {
        // Nothing in this product happened before the millennium. The point is
        // not the exact year, it is that a date nobody could have meant is
        // refused rather than filed.
        var floor = new DateOnly(2000, 1, 1);

        var from = request.period_from
            ?? throw new ValidationException("A payment needs the period it covers.", ErrorCodes.PayoutPeriod);
        var to = request.period_to
            ?? throw new ValidationException("A payment needs the period it covers.", ErrorCodes.PayoutPeriod);
        var received = request.received_on
            ?? throw new ValidationException("A payment needs the day it arrived.", ErrorCodes.PayoutReceived);

        if (from < floor || to < floor || received < floor)
            throw new ValidationException("Those dates are not real ones.", ErrorCodes.DateFormat);

        return (from, to, received);
    }

    public async Task<PayoutDto> CreateAsync(
        PayoutCreateDto request,
        int userId,
        CancellationToken ct)
    {
        var (periodFrom, periodTo, receivedOn) = Dates(request);

        if (periodFrom > periodTo)
            throw new ValidationException("Period start must not be after its end.", ErrorCodes.RangeOrder);

        if (request.amount < 0)
            throw new ValidationException("Amount cannot be negative.", ErrorCodes.MoneyNegative);

        if (MoneyLimits.Exceeds(request.amount))
            throw new ValidationException(MoneyLimits.TooLarge, ErrorCodes.MoneyTooLarge);

        if (request.note?.Length > NoteMaxLength)
            throw new ValidationException($"Note must be at most {NoteMaxLength} characters.", ErrorCodes.FieldTooLong);

        // A place that is not the caller's must not end up on their payment:
        // the reconciliation would then compare against work they never did.
        if (request.location_id is int placeId)
        {
            _ = await _shifterQuery.GetLocationAsync(userId, placeId, ct)
                ?? throw new NotFoundException("Place of work does not exist.", ErrorCodes.LocationMissing);
        }

        // The place's currency at the time, and what it was worth on the day
        // the money arrived. Both stored, so that last August's wage stops
        // changing every morning with the exchange rate.
        var place = request.location_id is int id
            ? await _shifterQuery.GetLocationAsync(userId, id, ct)
            : null;

        var currency = place?.Currency ?? string.Empty;
        var (rate, rateOn) = await RateAsync(currency, receivedOn, ct);

        Payout payout = new Payout()
        {
            UserId = userId,
            LocationId = request.location_id,
            PeriodFrom = periodFrom,
            PeriodTo = periodTo,
            Amount = request.amount,
            ReceivedOn = receivedOn,
            Note = string.IsNullOrWhiteSpace(request.note) ? null : request.note.Trim(),
            Stream = ParseStream(request.stream),
            Kind = ParseKind(request.kind),
            Currency = currency,
            RateToBase = rate,
            RateOn = rateOn,
        };

        if (! await _shifterCommand.AddPayoutAsync(payout, ct))
            throw new ForbiddenException("Can`t add payout.", ErrorCodes.SaveFailed);

        FillLater(payout);

        // Re-read so the response carries the place's name; a freshly built
        // entity has only the id on it.
        return ToDto(await _shifterQuery.GetPayoutAsync(userId, payout.Id, ct) ?? payout);
    }

    /// <summary>Fixing a payment in place instead of delete-and-retype.</summary>
    public async Task<PayoutDto> UpdateAsync(
        PayoutCreateDto request,
        int userId,
        int id,
        CancellationToken ct)
    {
        var (periodFrom, periodTo, receivedOn) = Dates(request);

        if (periodFrom > periodTo)
            throw new ValidationException("Period start must not be after its end.", ErrorCodes.RangeOrder);

        if (request.amount < 0)
            throw new ValidationException("Amount cannot be negative.", ErrorCodes.MoneyNegative);

        if (MoneyLimits.Exceeds(request.amount))
            throw new ValidationException(MoneyLimits.TooLarge, ErrorCodes.MoneyTooLarge);

        if (request.note?.Length > NoteMaxLength)
            throw new ValidationException($"Note must be at most {NoteMaxLength} characters.", ErrorCodes.FieldTooLong);

        Payout payout = await _shifterQuery.GetPayoutAsync(userId, id, ct)
            ?? throw new NotFoundException("Payout does not exist.", ErrorCodes.PayoutMissing);

        var place = request.location_id is int placeId
            ? await _shifterQuery.GetLocationAsync(userId, placeId, ct)
                ?? throw new NotFoundException("Place of work does not exist.", ErrorCodes.LocationMissing)
            : null;

        var currency = place?.Currency ?? string.Empty;

        // The same money on the same day keeps the rate it was given: an edit
        // to the note is not a reason to look the rate up again, or to lose it
        // while the bank is down.
        var (rate, rateOn) = payout.RateToBase is not null
            && payout.ReceivedOn == receivedOn
            && Money.NbuRateClient.Code(payout.Currency) == Money.NbuRateClient.Code(currency)
                ? (payout.RateToBase, payout.RateOn)
                : await RateAsync(currency, receivedOn, ct);

        payout.LocationId = request.location_id;
        payout.PeriodFrom = periodFrom;
        payout.PeriodTo = periodTo;
        payout.Amount = request.amount;
        payout.ReceivedOn = receivedOn;
        payout.Note = string.IsNullOrWhiteSpace(request.note) ? null : request.note.Trim();
        payout.Stream = ParseStream(request.stream);
        payout.Kind = ParseKind(request.kind);
        payout.Currency = currency;
        payout.RateToBase = rate;
        payout.RateOn = rateOn;

        await _shifterCommand.SaveAsync(ct);

        FillLater(payout);

        return ToDto(await _shifterQuery.GetPayoutAsync(userId, id, ct) ?? payout);
    }

    public Task<int> WipeAsync(int userId, CancellationToken ct)
        => _shifterCommand.WipePayoutsAsync(userId, ct);

    public async Task DeleteAsync(int userId, int id, CancellationToken ct)
    {
        Payout payout = await _shifterQuery.GetPayoutAsync(userId, id, ct)
            ?? throw new NotFoundException("Payout does not exist.", ErrorCodes.PayoutMissing);

        // Deleted outright rather than archived: a payment recorded by mistake
        // has nothing worth keeping, unlike a template with history behind it.
        await _shifterCommand.DeletePayoutAsync(payout, ct);
    }

    private static PayoutDto ToDto(Payout payout) => new PayoutDto(
        payout.Id,
        payout.PeriodFrom,
        payout.PeriodTo,
        payout.Amount,
        payout.ReceivedOn,
        payout.Note,
        payout.LocationId,
        payout.Location?.Name,
        payout.Stream,
        payout.Kind,
        payout.Currency,
        payout.RateToBase,
        payout.RateOn
    );

    /// <summary>Anything unrecognised is read as covering everything, which is what a client that has never heard of the…</summary>
    private static string ParseStream(string? value) => value?.ToLowerInvariant() switch
    {
        "wage" => "wage",
        "commission" => "commission",
        _ => "all"
    };

    // Compat (README, «Версия приложения и ветки совместимости»): no kind can be refused once ClientPolicy MinSupported on both
    // phones is a build that names the kind.
    /// <summary>Same rule as the stream: an older client sends nothing and means the payment that closes the period, which is…</summary>
    private static string ParseKind(string? value) => value?.ToLowerInvariant() switch
    {
        "advance" => "advance",
        "bonus" => "bonus",
        "cash" => "cash",
        _ => "settlement"
    };
}
