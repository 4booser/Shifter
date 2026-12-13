using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Business.Services;

/// <summary>Answers two questions the totals cannot: when is money due and from whom, and has anywhere been paying short.</summary>
public class ReconciliationHandler : IReconciliationHandler
{
    /// <summary>Below this, a difference is a rounding artefact of hours and rates rather than a shortfall worth raising with…</summary>
    private const decimal Tolerance = 1m;

    /// <summary>A period is only chased once its work is actually finished.</summary>
    private const int GraceDays = 0;

    /// <summary>How much of the past one request may ask for.</summary>
    private const int MaxDays = 366 * 2;

    private readonly IShifterQuery _shifterQuery;
    private readonly AppClock _clock;
    private readonly UserToday? _today;

    // The person's date is optional so the unit tests, which build this by
    // hand around fakes, need nothing that reads a database.
    public ReconciliationHandler(IShifterQuery shifterQuery, AppClock? clock = null, UserToday? today = null)
    {
        _shifterQuery = shifterQuery;
        _clock = clock ?? new AppClock();
        _today = today;
    }

    /// <summary>The date on the person's own clock; the app's when nothing here can ask where they are.</summary>
    private Task<DateOnly> TodayAsync(int userId, CancellationToken ct)
        => _today is null ? Task.FromResult(_clock.Today) : _today.OfAsync(userId, ct);

    public async Task<ReconciliationDto> BuildAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        if (from > to)
            throw new ValidationException("Range start must not be after its end.", ErrorCodes.RangeOrder);

        // Every pay period in the range is walked one at a time, and each step
        // re-aggregates the whole day history — so an open-ended range was
        // minutes of processor time on a single GET, chosen entirely by the
        // caller. Two years is longer than anybody reads at once, and every
        // other range in the app is already bounded.
        if (to.DayNumber - from.DayNumber > MaxDays)
            throw new ValidationException($"A range must be at most {MaxDays} days.", ErrorCodes.RangeTooLong);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        // Periods overhang the range at both ends, and each one is reckoned
        // against the whole months and weeks it touches, so the days are
        // fetched as wide as the outermost of those. A fixed margin does not
        // do it: a place paying on the 28th opens its first period a month
        // before the range, in a calendar month that began a month before
        // that, and what a row said then depended on the range that asked.
        var (reachFrom, reachTo, firstPeriod, lastPeriod) = Reach(places, from, to);

        Day[] days = await _shifterQuery.GetDaysInRangeAsync(userId, reachFrom, reachTo, ct);

        // Every payment up to the range, not only those near it: whether a
        // place has ever been recorded paying is what tells "they pay short"
        // from "nobody writes the payments down". A payment counts towards a
        // row when the span it was recorded for overlaps the row's period, so
        // what is read is every payment overlapping the outermost periods.
        // Reading by the end of the span with a margin either side left out a
        // payment recorded for a quarter, and a row's paid and status then
        // depended on how wide the range that asked for it was.
        Payout[] history = (await _shifterQuery.GetPayoutsAsync(
                userId, DateOnly.MinValue, DateOnly.MaxValue, ct))
            .Where(payout => payout.PeriodFrom <= lastPeriod)
            .ToArray();

        Payout[] payouts = history
            .Where(payout => Overlaps(payout, firstPeriod, lastPeriod))
            .ToArray();

        PeriodSettlement[] closed = await _shifterQuery.GetSettlementsAsync(userId, ct);
        Dictionary<(int, DateOnly, string), PeriodSettlement> lines = closed.ToDictionary(
            entry => (entry.LocationId, entry.PeriodFrom, entry.Stream));

        // Whether a period is still running, due or late, and how much of a
        // running month's wage is earned so far, all turn on the person's own
        // date: the evening in New York is not over because Kyiv's is.
        DateOnly today = await TodayAsync(userId, ct);
        List<PayPeriodDto> rows = [];

        foreach (Location place in places)
        {
            // A place that settles the commission on its own cycle owes two
            // payments covering different spans of the same work, so each
            // schedule is walked separately and the money is split between
            // them. Where there is only one schedule this runs once and the
            // whole take-home stays on a single row, as it always did.
            bool split = PayPeriodCalculator.SplitsSales(place);

            foreach (var (periodFrom, periodTo) in PeriodsIn(place, from, to))
            {
                LocationTotalDto? total = TotalFor(place, days, byId, periodFrom, periodTo, today);

                if (total is null) continue;

                // Commission is taxed at the same rate as the rest, so taking
                // its share out is exact rather than apportioned: the two
                // halves still add up to the take-home for the period.
                decimal commissionNet = split ? NetCommission(place, total) : 0m;

                rows.Add(Row(
                    place, total, payouts, today, periodFrom, periodTo,
                    total.net - commissionNet,
                    split ? "wage" : "all"));
            }

            if (!split) continue;

            foreach (var (periodFrom, periodTo) in SalesPeriodsIn(place, from, to))
            {
                LocationTotalDto? total = TotalFor(place, days, byId, periodFrom, periodTo, today);

                if (total is null) continue;

                decimal commissionNet = NetCommission(place, total);

                // No sales in the period is not an unpaid commission.
                if (commissionNet == 0m) continue;

                rows.Add(Row(
                    place, total, payouts, today, periodFrom, periodTo,
                    commissionNet,
                    "commission"));
            }
        }

        PayPeriodDto[] periods = rows
            .OrderByDescending(row => row.period_from)
            .ThenBy(row => row.location_name)
            // A shortfall somebody has drawn a line under is still a short
            // period — the arithmetic did not change — but it stops being
            // owed, so it carries the line rather than being hidden.
            .Select(row => lines.TryGetValue((row.location_id, row.period_from, row.stream), out var line)
                ? row with { settled = line.Kind, settled_note = line.Note }
                : row)
            .ToArray();

        var (shortfalls, unrecorded) = Shortfalls(periods, history);

        return new ReconciliationDto(
            periods,
            shortfalls,
            // Only settled work counts as awaited; a period still being worked
            // has not been earned in full yet.
            periods.Where(row => row.settled is null && row.status is "due" or "overdue" or "partial")
                .Sum(row => row.expected - row.paid),
            periods.Where(row => row.settled is null
                    && (row.status == "overdue"
                        // A half-paid period whose settlement date has passed is
                        // late for the rest of it, not merely unfinished.
                        || (row.status == "partial" && today > row.due_on)))
                .Sum(row => row.expected - row.paid),
            unrecorded);
    }

    /// <summary>What this place earned between two dates, or null when nothing was worked there — an empty period is not an…</summary>
    private static LocationTotalDto? TotalFor(
        Location place,
        Day[] days,
        Dictionary<int, Location> byId,
        DateOnly from,
        DateOnly to,
        DateOnly today)
    {
        Day[] inPeriod = days
            .Where(day => day.Date >= from && day.Date <= to)
            .ToArray();

        // Only the period's own days are counted, but what they are worth is
        // settled outside it. A monthly wage is shared between every day
        // worked in the calendar month, so a period running from the 10th to
        // the 9th holds part of two months' wages and not the whole of both;
        // and a week that straddles the boundary reaches its overtime
        // threshold on the hours of both sides. The calendar reckons the same
        // days the same way, which is what keeps the two screens level.
        var (contextFrom, contextTo) = PeriodSalary.ContextOf(from, to);

        Day[] around = days
            .Where(day => day.Date >= contextFrom && day.Date <= contextTo)
            .ToArray();

        LocationTotalDto? total = LocationTotals
            .Of(inPeriod, byId, around, today)
            .FirstOrDefault(entry => entry.location_id == place.Id);

        return total is null || total.hours == 0 ? null : total;
    }

    /// <summary>The span of days needed to reckon every period the range touches, at every place and on both cycles, and the…</summary>
    private static (DateOnly From, DateOnly To, DateOnly FirstPeriod, DateOnly LastPeriod) Reach(
        Location[] places, DateOnly from, DateOnly to)
    {
        DateOnly first = from;
        DateOnly last = to;
        DateOnly firstPeriod = from;
        DateOnly lastPeriod = to;

        foreach (Location place in places)
        {
            IEnumerable<(DateOnly From, DateOnly To)> periods = PeriodsIn(place, from, to);

            if (PayPeriodCalculator.SplitsSales(place))
                periods = periods.Concat(SalesPeriodsIn(place, from, to));

            foreach (var (periodFrom, periodTo) in periods)
            {
                var (contextFrom, contextTo) = PeriodSalary.ContextOf(periodFrom, periodTo);

                if (contextFrom < first) first = contextFrom;
                if (contextTo > last) last = contextTo;
                if (periodFrom < firstPeriod) firstPeriod = periodFrom;
                if (periodTo > lastPeriod) lastPeriod = periodTo;
            }
        }

        return (first, last, firstPeriod, lastPeriod);
    }

    /// <summary>What this place withholds from the commission alone.</summary>
    internal static decimal CommissionTax(Location place, decimal sales)
        => Kopecks.Round(sales * place.TaxPercent / 100m);

    /// <summary>The commission after this place's own withholding.</summary>
    private static decimal NetCommission(Location place, LocationTotalDto total)
        => total.sales - CommissionTax(place, total.sales);

    private static PayPeriodDto Row(
        Location place,
        LocationTotalDto total,
        Payout[] payouts,
        DateOnly today,
        DateOnly periodFrom,
        DateOnly periodTo,
        decimal expected,
        string stream)
    {
        Payout[] against = payouts
            .Where(payout => payout.LocationId == place.Id
                && Settles(payout, stream)
                && Overlaps(payout, periodFrom, periodTo))
            .ToArray();

        decimal paid = against.Sum(payout => payout.Amount);

        // An advance is money in hand, so it counts towards what arrived — but
        // it is also a promise that more is coming, which is the difference
        // between "they paid short" and "they have not finished paying".
        decimal advance = against
            .Where(payout => payout.Kind == "advance")
            .Sum(payout => payout.Amount);

        bool closed = against.Any(payout => payout.Kind != "advance");

        decimal difference = paid - expected;

        // The commission is chased on its own cycle, not the wage's.
        PayPeriod cycle = stream == "commission" && place.SalesPayPeriod is PayPeriod sales
            ? sales
            : place.PayPeriod;

        DateOnly due = DueDate(cycle, periodTo);
        int late = paid == 0m && today > due ? today.DayNumber - due.DayNumber : 0;

        return new PayPeriodDto(
            place.Id,
            place.Name,
            place.Colour,
            periodFrom,
            periodTo,
            due,
            expected,
            paid,
            difference,
            total.hours,
            Status(periodTo, due, today, paid, difference, advance, closed),
            late,
            stream,
            paid_advance: advance,
            currency: Shifter.Domain.Payroll.Currencies.Code(place.Currency));
    }

    /// <summary>Every pay period of this place that touches the range.</summary>
    private static IEnumerable<(DateOnly From, DateOnly To)> PeriodsIn(
        Location place,
        DateOnly from,
        DateOnly to)
    {
        var (periodFrom, periodTo) = PayPeriodCalculator.PeriodFor(place, from);

        // Walking period by period rather than day by day: the calculator is
        // the single source of truth for where the boundaries fall, and a
        // weekly cycle over a year is 52 steps instead of 365.
        while (periodFrom <= to)
        {
            yield return (periodFrom, periodTo);

            (periodFrom, periodTo) = PayPeriodCalculator.PeriodFor(place, periodTo.AddDays(1));
        }
    }

    /// <summary>The same walk, over the commission's own cycle.</summary>
    private static IEnumerable<(DateOnly From, DateOnly To)> SalesPeriodsIn(
        Location place,
        DateOnly from,
        DateOnly to)
    {
        var (periodFrom, periodTo) = PayPeriodCalculator.SalesPeriodFor(place, from);

        while (periodFrom <= to)
        {
            yield return (periodFrom, periodTo);

            (periodFrom, periodTo) = PayPeriodCalculator.SalesPeriodFor(place, periodTo.AddDays(1));
        }
    }

    /// <summary>When the money for a finished period is expected.</summary>
    private static DateOnly DueDate(PayPeriod cycle, DateOnly periodTo) => cycle switch
    {
        PayPeriod.Monthly => periodTo.AddDays(1),
        PayPeriod.SemiMonthly => periodTo.AddDays(5),
        PayPeriod.BiWeekly => periodTo.AddDays(3),
        PayPeriod.Weekly => periodTo.AddDays(3),
        _ => periodTo.AddDays(1),
    };

    private static bool Overlaps(Payout payout, DateOnly from, DateOnly to)
        => payout.PeriodFrom <= to && payout.PeriodTo >= from;

    /// <summary>Whether a recorded payment answers this row.</summary>
    private static bool Settles(Payout payout, string stream)
        => payout.Stream == stream || (stream == "wage" && payout.Stream == "all");

    private static string Status(
        DateOnly periodTo,
        DateOnly due,
        DateOnly today,
        decimal paid,
        decimal difference,
        decimal advance,
        bool closed)
    {
        // Still being worked: there is nothing to chase yet.
        if (periodTo >= today) return "open";

        if (paid == 0m) return today > due.AddDays(GraceDays) ? "overdue" : "due";

        // The advance arrived and the settlement has not. That is the normal
        // shape of a month at half the places in this trade, and calling it a
        // shortfall would train people to ignore the word.
        if (difference < -Tolerance && advance > 0m && !closed) return "partial";

        if (difference < -Tolerance) return "short";
        if (difference > Tolerance) return "over";

        return "paid";
    }

    /// <summary>A run of short periods at one place, newest first, and the places that only look short because nothing is…</summary>
    private static (ShortfallDto[] Shortfalls, UnrecordedDto[] Unrecorded) Shortfalls(
        PayPeriodDto[] periods,
        Payout[] history)
    {
        List<ShortfallDto> found = [];
        List<UnrecordedDto> unrecorded = [];

        // By payment, not just by place: where a place settles the wage and the
        // commission separately they are two different things going wrong, and
        // a run that alternated between them would not be the pattern the
        // claim is making.
        foreach (var group in periods.GroupBy(row => (row.location_id, row.stream)))
        {
            PayPeriodDto[] settled = group
                // A period still being worked, or still half-paid, is not
                // evidence either way — it is skipped rather than allowed to
                // break a run, or the current month would hide the pattern
                // behind it every time.
                .Where(row => row.status is not ("open" or "partial"))
                .OrderByDescending(row => row.period_from)
                .ToArray();

            List<PayPeriodDto> run = [];

            foreach (PayPeriodDto row in settled)
            {
                // A closed period breaks the run like a settled one: the
                // claim being made is "this keeps happening to me", and a
                // month somebody has finished arguing about does not.
                if (row.settled is null && row.status is "short" or "overdue") run.Add(row);
                else break;
            }

            // One short period is an argument about rounding; two is a habit.
            if (run.Count < 2) continue;

            bool nothingArrived = run.All(row => row.status == "overdue");
            DateOnly since = run.Min(row => row.period_from);

            // Periods with nothing recorded, from a place nothing was recorded
            // from before them, are not a place paying short: they are
            // somebody who does not write the payments down. Accusing the
            // employer there is wrong, so it is an invitation instead. Only
            // what came before the run counts as a place having paid: an
            // advance recorded for a later month says the place is paying,
            // not that it stopped.
            if (nothingArrived && !history.Any(payout =>
                    payout.LocationId == group.Key.location_id
                    && Settles(payout, group.Key.stream)
                    && payout.PeriodTo < since))
            {
                unrecorded.Add(new UnrecordedDto(
                    group.Key.location_id,
                    group.First().location_name,
                    run.Count,
                    since,
                    group.Key.stream));

                continue;
            }

            found.Add(new ShortfallDto(
                group.Key.location_id,
                group.First().location_name,
                run.Count,
                run.Sum(row => row.expected - row.paid),
                since,
                group.Key.stream,
                // A place that has paid before and has now stopped is not
                // paying less; it is not paying.
                nothingArrived ? "unpaid" : "short"));
        }

        return (
            found.OrderByDescending(entry => entry.total_short).ToArray(),
            unrecorded.OrderBy(entry => entry.since).ToArray());
    }

    /// <summary>One pay period at one place, taken apart into the lines a payslip has.</summary>
    public async Task<PayslipCheckDto> CheckAsync(
        int userId,
        int locationId,
        DateOnly on,
        CancellationToken ct,
        string? stream = null)
    {
        stream = string.IsNullOrWhiteSpace(stream) ? "all" : stream.Trim().ToLowerInvariant();

        if (stream is not ("all" or "wage" or "commission"))
            throw new ValidationException("Stream must be all, wage or commission.", ErrorCodes.FieldChoice);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        Location place = byId.GetValueOrDefault(locationId)
            ?? throw new NotFoundException("Place of work does not exist.", ErrorCodes.LocationMissing);

        // A place with a single schedule has a single row, and its payslip is
        // the whole of the period whatever the caller asked for.
        if (!PayPeriodCalculator.SplitsSales(place)) stream = "all";

        // The check is opened from a row of the schedule and has to come to
        // that row's sum: the wage row leaves the commission out, and the
        // commission row is the commission alone, over its own cycle.
        var (from, to) = stream == "commission"
            ? PayPeriodCalculator.SalesPeriodFor(place, on)
            : PayPeriodCalculator.PeriodFor(place, on);

        // Reckoned exactly as the schedule reckons the same period, or the
        // payslip check and the row it was opened from would name two
        // different sums for one payment.
        var (contextFrom, contextTo) = PeriodSalary.ContextOf(from, to);

        Day[] around = await _shifterQuery.GetDaysInRangeAsync(userId, contextFrom, contextTo, ct);

        Day[] days = around
            .Where(day => day.Date >= from && day.Date <= to)
            .ToArray();

        LocationTotalDto total = LocationTotals
            .Of(days, byId, around, await TodayAsync(userId, ct))
            .FirstOrDefault(entry => entry.location_id == place.Id)
            ?? new LocationTotalDto(
                place.Id, place.Name, place.Colour, 0, 0m, 0,
                0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, place.Currency);

        return PayslipCheck.For(place, days, from, to, total, byId, stream);
    }
}
