using Shifter.Application.Common.Time;
using System.Text.RegularExpressions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.business.Services;

public partial class DayHandler : IDayHandler
{
    private const int MaxBulkDates = 400;
    private const int MaxMonths = 120;

    private readonly IShifterCommand _shifterCommand;
    private readonly IShifterQuery _shifterQuery;
    private readonly DayAuditWriter? _audit;
    private readonly GoalCheckQueue? _goals;
    private readonly Money.RateService? _rates;
    private readonly Money.MonoRateClient? _market;
    private readonly AppClock _clock;
    private readonly UserToday? _today;

    // The audit hand is optional so the unit tests, which build this by
    // hand around fakes, stay ignorant of it.
    public DayHandler(
        IShifterCommand shifterCommand,
        IShifterQuery shifterQuery,
        DayAuditWriter? audit = null,
        GoalCheckQueue? goals = null,
        Money.RateService? rates = null,
        AppClock? clock = null,
        // Optional like the rest: the tests that hand around fakes have no
        // business reaching a bank over the internet, and a second opinion
        // that is absent simply is not shown.
        Money.MonoRateClient? market = null,
        UserToday? today = null)
    {
        _shifterCommand = shifterCommand;
        _shifterQuery = shifterQuery;
        _audit = audit;
        _goals = goals;
        _rates = rates;
        _market = market;
        _clock = clock ?? new AppClock();
        _today = today;
    }

    /// <summary>The date on the person's own clock; the app's when nothing here can ask where they are.</summary>
    private Task<DateOnly> TodayAsync(int userId, CancellationToken ct)
        => _today is null ? Task.FromResult(_clock.Today) : _today.OfAsync(userId, ct);

    /// <summary>The zone the person's clock is in; the app's when nothing here can ask where they are.</summary>
    private Task<TimeZoneInfo> ClockZoneAsync(int userId, CancellationToken ct)
        => _today is null ? Task.FromResult(_clock.Zone) : _today.ZoneAsync(userId, ct);

    public async Task<DaysDto> ListAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        string? baseCurrency = null)
    {
        if (from > to)
            throw new ValidationException("Range start must not be after its end.", ErrorCodes.RangeOrder);

        // Two reckonings need to see outside the range they report on.
        //
        // Overtime is a weekly threshold and the calendar is read a month at a
        // time, so a week straddling the first of the month reached it in
        // neither month and the money disappeared. A salary is earned over a
        // whole month, so a ten-day range has to know how much of that month
        // was worked before it can say what those ten days were worth.
        //
        // Nothing is counted from these days directly; they are context.
        Day[] around = await _shifterQuery.GetDaysInRangeAsync(
            userId, from.AddDays(-35), to.AddDays(35), ct);

        Payout[] payouts = await _shifterQuery.GetPayoutsAsync(userId, from, to, ct);
        Event[] events = await _shifterQuery.GetEventsInRangeAsync(userId, from, to, ct);

        // Locations first: the day view needs them for tip-out and meals, and
        // every total below is derived from the days once they are built.
        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);

        // One today for every share in the answer, so the parts and the
        // places agree on what a running month is divided between. The
        // person's own: past midnight in Kyiv it is still yesterday in New
        // York, and a shift planned for this evening there is not behind them.
        DateOnly today = await TodayAsync(userId, ct);

        // What the work cost. Read here rather than folded into any total: a
        // taxi home is money that left after the wage arrived, and subtracting
        // it would stop the app agreeing with anybody's payslip.
        WorkExpense[] expenses = await _shifterQuery.GetExpensesAsync(userId, from, to, ct);

        return await BuildAsync(from, to, around, places, payouts, events, expenses, today, baseCurrency, ct);
    }

    public async Task<BriefDaysDto> BriefDaysAsync(int userId, DateOnly day, CancellationToken ct)
    {
        DateOnly monthFrom = new(day.Year, day.Month, 1);
        DateOnly monthTo = monthFrom.AddMonths(1).AddDays(-1);
        DateOnly previousFrom = monthFrom.AddMonths(-1);
        DateOnly previousTo = monthFrom.AddDays(-1);

        // The 1st to this date of last month: past the end of a shorter month
        // it is all of that month.
        DateOnly stretchTo = previousFrom.AddDays(Math.Min(day.Day, previousTo.Day) - 1);

        // Sixty days ahead: far enough to find the next shift on a quiet
        // rota, near enough that "next" still means something.
        DateOnly aheadTo = day.AddDays(60);

        // One read for all of it, wide enough for each range's own weeks and
        // salary month either side: last month's from five weeks before it,
        // to five weeks past this one or the sixty days ahead, whichever is
        // further. Each range below is given exactly the context ListAsync
        // would have read for it, so its figures are the ones the calendar
        // shows for it.
        DateOnly monthReach = monthTo.AddDays(35);
        Day[] read = await _shifterQuery.GetDaysInRangeAsync(
            userId, previousFrom.AddDays(-35), aheadTo > monthReach ? aheadTo : monthReach, ct);

        Day[] Within(DateOnly from, DateOnly to) => read.Where(entry => entry.Date >= from && entry.Date <= to).ToArray();

        Payout[] payouts = await _shifterQuery.GetPayoutsAsync(userId, monthFrom, monthTo, ct);
        Event[] events = await _shifterQuery.GetEventsInRangeAsync(userId, monthFrom, monthTo, ct);
        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        DateOnly today = await TodayAsync(userId, ct);
        WorkExpense[] expenses = await _shifterQuery.GetExpensesAsync(userId, monthFrom, monthTo, ct);

        DaysDto month = await BuildAsync(
            monthFrom, monthTo, Within(monthFrom.AddDays(-35), monthTo.AddDays(35)),
            places, payouts, events, expenses, today, null, ct);

        // Only what last month's stretch earned is set beside this month, so
        // nothing that arrived, happened or was spent in it is read.
        DaysDto stretch = await BuildAsync(
            previousFrom, stretchTo, Within(previousFrom.AddDays(-35), stretchTo.AddDays(35)),
            places, [], [], [], today, null, ct);

        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        return new BriefDaysDto(
            month,
            stretch,
            Within(previousFrom, previousTo).Select(entry => ToDto(entry, byId)).ToArray(),
            Within(day.AddDays(1), aheadTo).Select(entry => ToDto(entry, byId)).ToArray(),
            places);
    }

    /// <summary>A range and its totals, from what has already been read for it.</summary>
    /// <param name="around">The days of the range and the five weeks either side of it.</param>
    private async Task<DaysDto> BuildAsync(
        DateOnly from,
        DateOnly to,
        Day[] around,
        Location[] places,
        Payout[] payouts,
        Event[] events,
        WorkExpense[] expenses,
        DateOnly today,
        string? baseCurrency,
        CancellationToken ct)
    {
        // The range itself is inside that context, so it is taken from there
        // rather than read a second time: for "all time" a second read was the
        // whole history again, days, shifts, places and sales.
        Day[] days = around.Where(day => day.Date >= from && day.Date <= to).ToArray();

        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        RangeEarnings earned = Earnings.For(days, around, byId, payouts, from, to, today);

        // Each day with its part of the overtime and the period wages beside
        // its own money, so any span of the days adds up to what the calendar
        // says that span came to.
        DayDto[] dtos = days
            .Select(day => ToDto(day, byId, earned.ByDay.GetValueOrDefault(day.Date) ?? new DayParts(0m, 0m)))
            .ToArray();

        LocationTotalDto[] byLocation = LocationTotals.ToDtos(earned.Places, byId);

        return new DaysDto(
            dtos,
            earned.Hours,
            earned.PlannedHours,
            earned.ShiftsEarned,
            earned.SalesEarned,
            earned.TipsEarned,
            earned.PeriodEarned,
            earned.TotalEarned,
            earned.PlannedEarned,
            earned.DaysWorked,
            earned.DaysPlanned,
            earned.Paid,
            earned.Difference,
            earned.TipOut,
            earned.Deductions,
            DeductionRule.ByReason(days)
                .Select(fine => new DeductionReasonDto(fine.Reason, fine.Amount, fine.Days))
                .ToArray(),
            RaiseHistory.Of(days, today),
            ExpenseRules.ByKind(expenses),
            ExpenseRules.Total(expenses),
            ExpenseRules.TravelShareOfTips(expenses, earned.TipsEarned),
            earned.Tax,
            earned.NetEarned,
            earned.HolidayAccrued,
            earned.Currencies,
            byLocation,
            earned.OvertimeHours,
            earned.OvertimeEarned,
            earned.NightHours,
            earned.PremiumEarned,
            earned.RevenueEarned,
            earned.RevenueCounted,
            earned.GuestsCounted,
            earned.AverageCheque,
            earned.ByZone
                .Select(zone => new ZoneTotalDto(
                    ZoneName(zone.Zone), zone.Hours, zone.Tips, zone.TipsPerHour, zone.Shifts))
                .ToArray(),
            events.Select(EventHandler.ToDto).ToArray(),
            await ConvertAsync(byLocation, baseCurrency, days, around, byId, from, to, today, payouts, ct)
        );
    }

    public async Task<MonthlyDto> MonthlyAsync(int userId, DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (from > to)
            throw new ValidationException("Range start must not be after its end.", ErrorCodes.RangeOrder);

        // A guard against a runaway range rather than a rule: statistics asks
        // for four years at most, and every month is reckoned on its own.
        if ((to.Year - from.Year) * 12 + to.Month - from.Month + 1 > MaxMonths)
            throw new ValidationException($"At most {MaxMonths} months at a time.", ErrorCodes.RangeTooLong);

        // The weeks around the range are read too, and a date a month from
        // either end of the calendar has none: a refusal, not a crash.
        if (from < DateOnly.MinValue.AddDays(35) || to > DateOnly.MaxValue.AddDays(-35))
            throw new ValidationException("The range is outside the calendar.", ErrorCodes.RangeOutside);

        // Read once, with the same 35 days either side the calendar reads, so
        // every month below finds its weeks and its salary month in here.
        Day[] around = await _shifterQuery.GetDaysInRangeAsync(
            userId, from.AddDays(-35), to.AddDays(35), ct);
        Day[] days = around.Where(day => day.Date >= from && day.Date <= to).ToArray();

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        DateOnly today = await TodayAsync(userId, ct);

        MonthTotalDto[] months = Earnings.MonthByMonth(around, byId, from, to, today)
            .Select(month => new MonthTotalDto(
                month.From.ToString("yyyy-MM"),
                month.From,
                month.To,
                month.Earned.Hours,
                month.Earned.PlannedHours,
                month.Earned.ShiftsEarned,
                month.Earned.SalesEarned,
                month.Earned.TipsEarned,
                month.Earned.PeriodEarned,
                month.Earned.OvertimeEarned,
                month.Earned.PremiumEarned,
                month.Earned.TotalEarned,
                month.Earned.PlannedEarned,
                month.Earned.DaysWorked))
            .ToArray();

        // The days with the parts the whole run gives them, as /days over the
        // same run would: what the shape of a year and the year's squares were
        // drawn from when they read the run as full days.
        Dictionary<DateOnly, DayParts> parts = Earnings.PartsByDay(days, around, byId, from, to, today);

        DayEarnedDto[] brief = days
            .Select(day =>
            {
                DayParts part = parts.GetValueOrDefault(day.Date) ?? new DayParts(0m, 0m);

                return new DayEarnedDto(day.Date, DayTotals.Of(day, byId).Earned, part.Overtime, part.Salary);
            })
            .ToArray();

        return new MonthlyDto(months, brief);
    }

    public async Task<BadgeFiguresDto> BadgesAsync(int userId, CancellationToken ct)
    {
        // All of time as the calendar's "all time" reads it, so the money a
        // badge counts is the figure that page shows.
        DateOnly from = new(2000, 1, 1);
        DateOnly to = new(2099, 12, 31);

        Day[] around = await _shifterQuery.GetDaysInRangeAsync(
            userId, from.AddDays(-35), to.AddDays(35), ct);
        Day[] days = around.Where(day => day.Date >= from && day.Date <= to).ToArray();

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        DateOnly today = await TodayAsync(userId, ct);

        return BadgeFigures.Of(days, byId, Earnings.PartsByDay(days, around, byId, from, to, today));
    }

    public async Task<DayDto> SaveAsync(
        DaySaveDto request,
        int userId,
        DateOnly date,
        CancellationToken ct)
    {
        if (DayRules.Refusal(request) is { } refusal)
            throw new ValidationException(refusal.Message, refusal.Code);

        request = DayRules.Rounded(request);

        // The hours a shift is paid for are real hours where its owner is, so
        // a save on the night the clocks change prices nine hours or seven.
        // Asked only where there are shifts to measure: a typed tip is spared.
        TimeZoneInfo? zone = request.shifts is { Length: > 0 }
            ? await _shifterQuery.GetZoneAsync(userId, ct)
            : null;

        List<DayShift> shifts = await ResolveShiftsAsync(request.shifts, userId, date, zone, ct);
        List<DaySale> sales = await ResolveSalesAsync(request.sales, userId, ct);

        // Where a shift on the day takes its tips from the pool, the person's
        // own share is derived rather than typed: the pool is the fact they
        // can see, their slice of it is arithmetic, and letting both be
        // entered by hand is how the two stop agreeing.
        decimal? tips = TipOutRule.PooledTips(shifts, request.tip_pool) ?? request.tips;
        decimal? tipsCash = tips is null ? null : Math.Min(request.tips_cash ?? 0m, tips.Value);

        Day incoming = new Day()
        {
            UserId = userId,
            Date = date,
            Shifts = shifts,
            Sales = sales,
            Tips = tips,
            TipsCash = tipsCash,
            TipPool = request.tip_pool,
            Deductions = request.deductions,
            // A reason without a fine is noise, so it is dropped with the fine.
            DeductionReason = request.deductions > 0m
                ? ParseDeductionReason(request.deduction_reason)
                : null,
            Note = string.IsNullOrWhiteSpace(request.note) ? null : request.note.Trim(),
            Colour = NormaliseColour(request.colour)
        };

        // Compat (README, «Версия приложения и ветки совместимости»): a save with no version can be refused once ClientPolicy
        // MinSupported on both phones is a build that echoes the version.
        // Two devices, one day: whoever saves over a version they never saw
        // gets stopped, not merged. The day is always sent whole, so a stale
        // echo means the whole other edit would be buried. Old clients send
        // no version and keep last-write-wins — they cannot be asked. The
        // version is compared where the day is written, so two saves that
        // read the same one cannot both get past it.
        Day saved = (await _shifterCommand.UpsertDayAsync(incoming, request.version, ct)
            ?? throw new ConflictException(
                "The day was changed on another device. Reload it, look at both versions, and decide.", ErrorCodes.DayChanged))
            .InZone(zone);

        // Earned money just moved, so a goal may have been crossed. Asked for
        // here and answered elsewhere: pricing three periods and pushing to
        // every phone is nothing a typed tip should have to wait for. Before
        // the audit, because the day is written now even if the caller leaves.
        _goals?.Enqueue(userId, date);

        if (_audit is not null) await _audit.WriteAsync(userId, saved, "app", ct);

        // Locations carry the tip-out rule, so without them the saved day would
        // come back with a different total than the calendar shows a moment
        // later when the range reloads. Only the shifts in this request are
        // left on the day and each came with its place, so there is nothing to
        // ask the database again.
        Dictionary<int, Location> places = shifts
            .Select(entry => entry.Shift?.Location)
            .OfType<Location>()
            .DistinctBy(place => place.Id)
            .ToDictionary(place => place.Id);

        return ToDto(saved, places);
    }

    public async Task<StruckDayDto[]> BulkAsync(
        BulkShiftDto request,
        int userId,
        CancellationToken ct)
    {
        if (request.dates is null or [])
            throw new ValidationException("No dates given.", ErrorCodes.DaysNone);

        // A guard against a runaway range rather than a business rule: a rota
        // generator with a bad end date could otherwise ask for decades.
        if (request.dates.Length > MaxBulkDates)
            throw new ValidationException($"At most {MaxBulkDates} dates at a time.", ErrorCodes.DaysTooMany);

        bool add = request.mode?.ToLowerInvariant() switch
        {
            "add" => true,
            "remove" => false,
            _ => throw new ValidationException("mode must be add or remove.", ErrorCodes.DaysMode)
        };

        Shift[] shifts = await _shifterQuery.GetShiftsByIdsAsync(userId, [request.shift_id], ct);

        if (shifts.Length == 0)
            throw new NotFoundException("Shift does not exist.", ErrorCodes.ShiftMissing);

        // Worked or planned is decided on the painter's own clock: half past
        // midnight in Kyiv is the evening before in New York, and a shift put
        // on tomorrow there is still a plan, with no money on it yet.
        StruckDay[] touched = await _shifterCommand.ApplyShiftAsync(
            userId, request.dates, shifts[0], add, _clock.UtcNow, await ClockZoneAsync(userId, ct), ct);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);
        TimeZoneInfo zone = await _shifterQuery.GetZoneAsync(userId, ct);

        return touched
            .Select(struck => new StruckDayDto(ToDto(struck.Day.InZone(zone), byId), struck.Changed))
            .ToArray();
    }

    /// <summary>The range in one currency, or null where there is nothing to convert.</summary>
    /// <remarks>
    /// Each month of the range is converted at its own rate — the rate of its last day, or today's for the month still
    /// running — place by place, the way the tax card converts a year. A shift is worth the same in June's report and in
    /// the year's, the months of a year add up to the year to the kopeck a place and a month, and a period that is over
    /// does not move with the rate any more.
    /// </remarks>
    private async Task<ConversionDto?> ConvertAsync(
        LocationTotalDto[] byLocation,
        string? baseCurrency,
        Day[] days,
        Day[] around,
        Dictionary<int, Location> locations,
        DateOnly from,
        DateOnly to,
        DateOnly today,
        /// <summary>What arrived, each carrying the rate of the day it arrived.</summary>
        Payout[] payouts,
        CancellationToken ct)
    {
        if (_rates is null || baseCurrency is null) return null;

        var wanted = Money.NbuRateClient.Normalise(baseCurrency);

        // Places with no currency set earn in whatever the app is set to,
        // which is the base by definition.
        string CodeOf(string currency) => currency.Length == 3 ? currency.ToUpperInvariant() : wanted;

        var codes = byLocation
            .Select(place => CodeOf(place.currency))
            .Distinct()
            .ToArray();

        // One currency and it is the base: there is nothing to say.
        if (codes.Length <= 1 && codes.All(code => code == wanted)) return null;

        // The second opinion, asked for only where the base is hryvnia: a
        // Ukrainian bank's buy rate says nothing useful about converting
        // zlotys into euros, and printing it there would be a number beside
        // the wrong question. Asked alongside the official rates rather than
        // after them, so that two slow banks cost the wait of one.
        var asking = wanted == "UAH" && _market is not null
            ? _market.QuotesAsync(ct)
            : null;

        // Each month's places, in their own currencies, as the calendar shows
        // that month.
        List<(DateOnly RateDay, PlaceTotal[] Places)> months = [];

        for (DateOnly first = new(from.Year, from.Month, 1); first <= to; first = first.AddMonths(1))
        {
            DateOnly start = first < from ? from : first;
            DateOnly last = first.AddMonths(1).AddDays(-1);
            DateOnly end = last > to ? to : last;

            Day[] month = days.Where(day => day.Date >= start && day.Date <= end).ToArray();

            if (month.Length == 0) continue;

            Day[] context = around
                .Where(day => day.Date >= start.AddDays(-35) && day.Date <= end.AddDays(35))
                .ToArray();

            months.Add((Money.RateService.DayFor(first, today), PlaceTotals.Of(month, locations, context, today)));
        }

        // A year is twelve days to look up. The bank is asked for as long as
        // one lookup may wait on it, and after that only the rates already
        // kept are read: a month with none is named as unconverted rather
        // than the page taking a minute to open.
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var ratesOn = await _rates.OnDaysAsync(
            [.. codes, wanted],
            months.Select(month => month.RateDay),
            ct,
            () => watch.Elapsed < Money.RateService.Budget);

        var market = asking is null ? null : await asking;

        Dictionary<int, (decimal Earned, decimal Net)> convertedByPlace = [];
        HashSet<int> unconvertedPlaces = [];
        List<string> unconverted = [];
        HashSet<(string Code, DateOnly On, decimal Rate)> used = [];

        foreach (var (rateDay, places) in months)
        {
            var rates = ratesOn[rateDay];

            foreach (var place in places)
            {
                var code = CodeOf(place.Currency);

                // Already in the base: nothing to convert, no rate went into it.
                if (code == wanted) continue;

                var converted = Money.RateService.Convert(place.Earned, code, wanted, rates);

                if (converted is null)
                {
                    unconvertedPlaces.Add(place.LocationId);

                    if (!unconverted.Contains(code)) unconverted.Add(code);

                    continue;
                }

                // Every rate a converted figure went through is shown, the
                // base currency's own included: it is half of a cross rate.
                foreach (var through in new[] { code, wanted })
                    if (rates.TryGetValue(through, out var rate))
                        used.Add((through, rate.On, rate.Rate));

                var (earnedSoFar, netSoFar) = convertedByPlace.GetValueOrDefault(place.LocationId);

                convertedByPlace[place.LocationId] = (
                    earnedSoFar + converted.Value,
                    netSoFar + (Money.RateService.Convert(place.Net, code, wanted, rates) ?? 0m));
            }
        }

        // Each place once, the way by_location shows it, and the total is
        // their sum: a place already in the base is its own figures, any
        // other the sum of its months, and a place with a month nobody had a
        // rate for is left out whole rather than counted in part.
        var placesConverted = byLocation
            .Select(place =>
            {
                string code = CodeOf(place.currency);

                (decimal Earned, decimal Net)? converted = code == wanted
                    ? (place.earned, place.net)
                    : unconvertedPlaces.Contains(place.location_id)
                        ? null
                        : (Kopecks.Round(convertedByPlace.GetValueOrDefault(place.location_id).Earned),
                            Kopecks.Round(convertedByPlace.GetValueOrDefault(place.location_id).Net));

                return (Place: place, Code: code, Converted: converted);
            })
            .ToArray();

        decimal total = placesConverted.Sum(entry => entry.Converted?.Earned ?? 0m);
        decimal net = placesConverted.Sum(entry => entry.Converted?.Net ?? 0m);

        // The market quote is today's, so it sits beside the newest official
        // rate of its currency rather than repeated against every month.
        var newest = used
            .GroupBy(rate => rate.Code)
            .ToDictionary(group => group.Key, group => group.Max(rate => rate.On));

        return new ConversionDto(
            wanted,
            Kopecks.Round(total),
            Kopecks.Round(net),
            [.. placesConverted.Select(entry => new ConvertedPlaceDto(
                entry.Place.location_id,
                entry.Place.name,
                entry.Code,
                entry.Place.earned,
                entry.Converted?.Earned))],
            used
                .OrderBy(rate => rate.Code, StringComparer.Ordinal)
                .ThenBy(rate => rate.On)
                .Select(rate =>
                {
                    bool latest = newest[rate.Code] == rate.On;

                    return new RateUsedDto(
                        rate.Code,
                        Money.NbuRateClient.Format(rate.Rate),
                        rate.On.ToString("yyyy-MM-dd"),
                        latest && market is not null && market.TryGetValue(rate.Code, out var quote)
                            ? Money.NbuRateClient.Format(quote.Buy)
                            : null,
                        latest && market is not null && market.TryGetValue(rate.Code, out var quoted)
                            ? quoted.On.ToString("yyyy-MM-dd")
                            : null);
                })
                .ToArray(),
            [.. unconverted],
            await PaidAtAsync(payouts, wanted, watch, ct));
    }

    /// <summary>What arrived, at the rate of the day each payment landed; null where nothing needed converting or
    /// something could not be.</summary>
    /// <remarks>The rate written on a payment is the one used for its currency. A payment saved without one — before
    /// rates were kept, or in a currency the job filling them in has not reached — is converted at the bank's rate for
    /// the day it arrived, the base currency's own rate from the same day, the way the tax card reads money received.
    /// </remarks>
    private async Task<decimal?> PaidAtAsync(
        Payout[] payouts, string wanted, System.Diagnostics.Stopwatch watch, CancellationToken ct)
    {
        // The payment's own currency, as it was recorded: one the bank does
        // not quote is not a hryvnia, and is only added through a rate.
        string CodeOf(Payout payout) => payout.Currency.Length == 3
            ? Money.NbuRateClient.Code(payout.Currency)
            : wanted;

        if (_rates is null || payouts.All(payout => CodeOf(payout) == wanted)) return null;

        decimal total = 0m;

        // Read only where a recorded rate does not already say it all: a
        // hryvnia base needs nothing but the rate on the payment. Every such
        // day is read at once.
        bool NeedsBank(Payout payout) => CodeOf(payout) != wanted
            && (wanted != "UAH" || payout.RateToBase is null);

        var ratesOn = await _rates.OnDaysAsync(
            payouts.Where(NeedsBank).Select(CodeOf).Append(wanted),
            payouts.Where(NeedsBank).Select(payout => payout.ReceivedOn),
            ct,
            () => watch.Elapsed < Money.RateService.Budget);

        foreach (var day in payouts.GroupBy(payout => payout.ReceivedOn).OrderBy(group => group.Key))
        {
            var rates = ratesOn.GetValueOrDefault(day.Key) ?? [];

            foreach (var payout in day)
            {
                var code = CodeOf(payout);

                if (code == wanted)
                {
                    total += payout.Amount;
                    continue;
                }

                Dictionary<string, (decimal Rate, DateOnly On)> on = new(rates);

                if (payout.RateToBase is decimal recorded)
                    on[code] = (recorded, payout.RateOn ?? payout.ReceivedOn);

                if (Money.RateService.Convert(payout.Amount, code, wanted, on) is not decimal converted) return null;

                total += converted;
            }
        }

        return Kopecks.Round(total);
    }

    /// <summary>Empty and null both mean "no colour": the client clears the swatch by sending either, and neither should…</summary>
    private static string? NormaliseColour(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return null;

        string trimmed = colour.Trim();

        if (!HexColour().IsMatch(trimmed))
            throw new ValidationException("Colour must be a hex value like #1F3A5F.", ErrorCodes.ColourFormat);

        return trimmed.ToUpperInvariant();
    }

    public async Task<DayDto[]> ColourAsync(
        BulkColourDto request,
        int userId,
        CancellationToken ct)
    {
        if (request.days is null or [])
            throw new ValidationException("No days given.", ErrorCodes.DaysNone);

        // Same guard as the bulk shift call: a runaway range would otherwise
        // paint decades, and nobody meant to.
        if (request.days.Length > MaxBulkDates)
            throw new ValidationException($"At most {MaxBulkDates} days at a time.", ErrorCodes.DaysTooMany);

        // Last value wins on a repeated date rather than the request being
        // rejected: a pattern laid over an overlapping selection is a normal
        // thing to send, and the caller's intent is plain.
        Dictionary<DateOnly, string?> colours = request.days
            .GroupBy(entry => entry.date)
            .ToDictionary(group => group.Key, group => NormaliseColour(group.Last().colour));

        Day[] touched = await _shifterCommand.ApplyColourAsync(userId, colours, ct);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);
        TimeZoneInfo zone = await _shifterQuery.GetZoneAsync(userId, ct);

        return touched.Select(day => ToDto(day.InZone(zone), byId)).ToArray();
    }

    private async Task<List<DayShift>> ResolveShiftsAsync(
        DayShiftSaveDto[]? requested,
        int userId,
        DateOnly date,
        TimeZoneInfo? zone,
        CancellationToken ct)
    {
        if (requested is null or []) return [];

        // Deduplicate first: repeated ids would shorten the query result and
        // trip the count check below even when every id is valid.
        Dictionary<int, DayShiftSaveDto> byShift = requested
            .GroupBy(entry => entry.shift_id)
            .ToDictionary(group => group.Key, group => group.Last());

        Dictionary<int, bool> workedById = byShift
            .ToDictionary(pair => pair.Key, pair => pair.Value.worked);

        int[] wanted = workedById.Keys.ToArray();

        Shift[] shifts = await _shifterQuery.GetShiftsByIdsAsync(userId, wanted, ct);

        // A short result means an id either does not exist or belongs to
        // someone else. Both get the same answer.
        if (shifts.Length != wanted.Length)
            throw new NotFoundException("Some shifts do not exist.", ErrorCodes.ShiftMissing);

        // Read only where the placement can change the answer. The plan that
        // fills in a worked entry's missing edge is the one it sits on, which a
        // rota can have moved off the template's, and a place's rule weighs the
        // hours it stands on. Anywhere else a typed tip is spared the query.
        Day? standing = byShift.Values.Any(entry => entry.worked && OneEdge(entry))
                || shifts.Any(shift => shift.Location is { AutoBreakAfterHours: > 0m, AutoBreakMinutes: > 0 })
            ? (await _shifterQuery.GetDaysInRangeAsync(userId, date, date, ct)).FirstOrDefault()
            : null;

        return shifts
            .Select(shift =>
            {
                DayShiftSaveDto entry = byShift[shift.Id];
                DayShift placed = DayShift.From(shift, workedById[shift.Id], date).On(date, zone);
                DayShift? held = standing?.Shifts?.FirstOrDefault(row => row.ShiftId == shift.Id);

                // A shift already worked has nothing left to hand over.
                placed.NeedsCover = !placed.Worked && entry.needs_cover;

                placed.ActualStart = ParseEdge(entry.actual_start);
                placed.ActualEnd = ParseEdge(entry.actual_end);

                // A planned shift keeps a lone edge as sent: Фактически can be
                // set in advance, a manual start writes its edge straight away
                // so the other devices know it, and pricing ignores it anyway
                // because Duration asks for both. Once worked the edge counts,
                // so it gets a partner rather than an interval nobody recorded.
                if (placed.Worked && OneEdge(entry))
                {
                    DayShift plan = held ?? placed;

                    placed.ActualStart ??= plan.StartTime;
                    placed.ActualEnd ??= plan.EndTime;
                }

                // Either the client has seen the close and answers it, or it
                // is telling the job to leave this shift alone.
                if (entry.auto_closed) placed.AutoClosedAtUtc = _clock.UtcNow;

                if (entry.break_minutes is int breakMinutes && breakMinutes >= 0)
                    placed.BreakMinutes = breakMinutes;

                // The house rule applies itself to a new placement. One already
                // on the day answers to it only where this save moves its hours,
                // and those are the placement's own: the template's would take
                // a break off a delivery or a short rota day the moment a tip
                // was typed, and reprice an old day along with whatever the
                // template or the place has become since.
                placed.BreakMinutes = held is null
                    ? placed.BreakUnder(shift.Location)
                    : DayShiftEdit.BreakAfterSave(held, placed, shift.Location);

                // Null stays null: "not counted yet" and "took nothing" are
                // different answers and only one of them is a zero.
                if (entry.revenue is decimal revenue && revenue >= 0m)
                    placed.Revenue = Kopecks.Round(revenue);

                // Same rule for the covers: "nobody counted" and "nobody came"
                // are different evenings and only one of them is a zero.
                if (entry.guests is int guests && guests >= 0)
                    placed.Guests = guests;

                if (entry.zone is not null) placed.Zone = ParseZone(entry.zone);

                return placed;
            })
            .ToList();
    }

    private static TimeOnly? ParseEdge(string? value)
        => TimeOnly.TryParse(value, out TimeOnly edge) ? edge : null;

    private static bool OneEdge(DayShiftSaveDto entry)
        => (ParseEdge(entry.actual_start) is null) != (ParseEdge(entry.actual_end) is null);

    private async Task<List<DaySale>> ResolveSalesAsync(
        DaySaleSaveDto[]? entries,
        int userId,
        CancellationToken ct)
    {
        if (entries is null or []) return [];

        // Zero means "nothing sold", which is the same as not listing it.
        DaySaleSaveDto[] wanted = entries.Where(entry => entry.quantity > 0).ToArray();

        if (wanted.Length == 0) return [];

        if (wanted.Select(entry => entry.sales_id).Distinct().Count() != wanted.Length)
            throw new ValidationException("A position is listed more than once.", ErrorCodes.SalesDuplicate);

        int[] ids = wanted.Select(entry => entry.sales_id).ToArray();

        Sales[] positions = await _shifterQuery.GetSalesByIdsAsync(userId, ids, ct);

        if (positions.Length != ids.Length)
            throw new NotFoundException("Some sales positions do not exist.", ErrorCodes.SalesMissing);

        Dictionary<int, Sales> byId = positions.ToDictionary(position => position.Id);

        // Price and percentage are copied, not referenced: repricing the
        // catalogue must not rewrite what was earned on days already worked.
        return wanted
            .Select(entry => new DaySale
            {
                SalesId = entry.sales_id,
                // Attaching the tracked position spares a re-read: without it
                // the saved day would come back with blank position names.
                Sales = byId[entry.sales_id],
                Quantity = entry.quantity,
                UnitPrice = byId[entry.sales_id].Price,
                Percentage = byId[entry.sales_id].Percentage ?? 0m
            })
            .ToList();
    }

    /// <summary>What the day owes support staff.</summary>
    private static string? ParseDeductionReason(string? value) => value?.ToLowerInvariant() switch
    {
        "breakage" => "breakage",
        "shortfall" => "shortfall",
        "late" => "late",
        "waste" => "waste",
        "uniform" => "uniform",
        "other" => "other",
        _ => null
    };

    /// <summary>The zone as the wire writes it. "unset" is an answer, not a gap.</summary>
    private static string ZoneName(ShiftZone zone) => zone switch
    {
        ShiftZone.Hall => "hall",
        ShiftZone.Bar => "bar",
        ShiftZone.Terrace => "terrace",
        ShiftZone.Banquet => "banquet",
        ShiftZone.Takeaway => "takeaway",
        _ => "unset",
    };

    /// <summary>Anything unrecognised reads as "not said" rather than throwing.</summary>
    private static ShiftZone ParseZone(string value) => value.Trim().ToLowerInvariant() switch
    {
        "hall" => ShiftZone.Hall,
        "bar" => ShiftZone.Bar,
        "terrace" => ShiftZone.Terrace,
        "banquet" => ShiftZone.Banquet,
        "takeaway" => ShiftZone.Takeaway,
        _ => ShiftZone.Unset,
    };

    /// <summary>Locations are needed for the tip-out, so the day-level view takes them too; an empty map simply means no rule…</summary>
    private static DayDto ToDto(Day day) => ToDto(day, []);

    /// <param name="parts">The day's part of the overtime and the period wages, known only where the days around it
    /// were read; null leaves them unsaid rather than zero.</param>
    private static DayDto ToDto(Day day, Dictionary<int, Location> locations, DayParts? parts = null)
    {
        // Every amount leaves here rounded to the kopeck, and the day's own
        // figures are the sums of those rounded lines.
        DayTotals totals = DayTotals.Of(day, locations);

        DaySaleDto[] sales = (day.Sales ?? [])
            .Select(entry => new DaySaleDto(
                entry.SalesId,
                entry.Sales?.Name ?? string.Empty,
                entry.Quantity,
                entry.UnitPrice,
                entry.Percentage,
                Kopecks.Round(entry.Earned)))
            .ToArray();

        DayShiftDto[] shifts = (day.Shifts ?? [])
            .Select(entry => new DayShiftDto(
                entry.ShiftId,
                entry.Shift?.Name ?? string.Empty,
                entry.Shift?.Symbol,
                // The template's own colour first: two shifts at one place
                // are the case this exists for, and they would otherwise be
                // the same colour as each other.
                entry.Shift?.Colour ?? entry.Shift?.Location?.Colour,
                entry.StartTime.ToString("HH:mm"),
                entry.EndTime.ToString("HH:mm"),
                Math.Round(entry.PaidDuration.TotalHours, 2),
                Kopecks.Round(entry.Pay),
                Kopecks.Round(entry.Revenue),
                entry.Guests,
                ZoneName(entry.Zone),
                entry.RevenuePercent,
                entry.Worked,
                entry.NeedsCover,
                entry.ActualStart?.ToString("HH:mm"),
                entry.ActualEnd?.ToString("HH:mm"),
                entry.BreakMinutes,
                entry.AutoClosedAtUtc is not null))
            .ToArray();

        return new DayDto(
            day.Date,
            shifts,
            sales,
            // Rounded on the way out as well as on the way in: rows written
            // before the rule, or by a path that skipped it, still have tails.
            Kopecks.Round(day.Tips),
            Kopecks.Round(day.TipsCash),
            Kopecks.Round(day.TipPool),
            totals.TipOut,
            totals.Deductions,
            day.DeductionReason,
            day.Note,
            // A day painted by hand wins; otherwise the first shift that says
            // it paints days lends its colour. Standing rule, single answer:
            // both clients would otherwise invent their own.
            day.Colour
                ?? (day.Shifts ?? [])
                    .Select(entry => entry.Shift)
                    .FirstOrDefault(shift => shift is { PaintsDay: true })
                    ?.Colour,
            totals.BelowFloor,
            totals.Hours,
            totals.Earned,
            totals.Planned,
            day.Version,
            Kopecks.Round(day.Deductions ?? 0m),
            totals.Premium,
            parts?.Overtime,
            parts?.Salary
        );
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();
}
