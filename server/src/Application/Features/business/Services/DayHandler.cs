using System.Globalization;
using Shifter.Application.Common.Time;
using System.Text.RegularExpressions;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Application.Features.business.Services;

public partial class DayHandler : IDayHandler
{
    private const int NoteMaxLength = 500;
    private const int MaxBulkDates = 400;

    /// <summary>More than any evening's tips, takings or fine; past it a typed figure is a slip of the finger, and far past it the arithmetic overflows.</summary>
    private const decimal MaxAmount = 100_000_000m;

    // Used for shifts with no place of work attached.
    private const double DefaultOvertimeHours = 40;
    private const decimal DefaultOvertimeMultiplier = 1.5m;

    private readonly IShifterCommand _shifterCommand;
    private readonly IShifterQuery _shifterQuery;
    private readonly DayAuditWriter? _audit;
    private readonly GoalCheckQueue? _goals;
    private readonly Money.RateService? _rates;
    private readonly Money.MonoRateClient? _market;
    private readonly AppClock _clock;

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
        Money.MonoRateClient? market = null)
    {
        _shifterCommand = shifterCommand;
        _shifterQuery = shifterQuery;
        _audit = audit;
        _goals = goals;
        _rates = rates;
        _market = market;
        _clock = clock ?? new AppClock();
    }

    public async Task<DaysDto> ListAsync(
        int userId,
        DateOnly from,
        DateOnly to,
        CancellationToken ct,
        string? baseCurrency = null)
    {
        if (from > to)
            throw new ValidationException("Range start must not be after its end.");

        Day[] days = await _shifterQuery.GetDaysInRangeAsync(userId, from, to, ct);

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
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        DayDto[] dtos = days.Select(day => ToDto(day, byId)).ToArray();

        DayShift[] entries = days.SelectMany(day => day.Shifts ?? []).ToArray();
        DayShift[] worked = entries.Where(entry => entry.Worked).ToArray();
        DayShift[] planned = entries.Where(entry => !entry.Worked).ToArray();

        // Shifts as the days show them, and the period wage, overtime and
        // premiums as each place holds them, so the parts of the headline
        // add up to the places below to the kopeck. Revenue is a note beside
        // them, already inside the shifts, and is rounded once.
        decimal shiftsEarned = worked.Sum(entry => Kopecks.Round(entry.Pay));
        // One today for every share in the answer, so the parts and the
        // places below agree on what a running month is divided between.
        DateOnly today = _clock.Today;
        decimal periodEarned = PeriodSalaryByPlace(days, workedOnly: true, around, today).Values.Sum(Kopecks.Round);
        decimal revenueEarned = Kopecks.Round(worked.Sum(entry => entry.RevenuePay));
        decimal revenueCounted = Kopecks.Round(worked.Sum(entry => entry.Revenue ?? 0m));

        // Only the shifts that recorded both. An average cheque computed from
        // the takings of one evening and the covers of another describes
        // neither, and it is the kind of figure a manager quotes back.
        var counted = worked.Where(entry => entry.Guests is > 0 && entry.Revenue is not null).ToArray();
        int guestsCounted = counted.Sum(entry => entry.Guests!.Value);
        decimal? averageCheque = guestsCounted <= 0
            ? null
            : Kopecks.Round(counted.Sum(entry => entry.Revenue!.Value) / guestsCounted);

        // Tips follow the hours inside a day: a night split between the bar
        // and the terrace splits its tips the same way, because that is the
        // only division the data supports and inventing another would be
        // deciding on somebody's behalf which half of the evening earned it.
        //
        // Walked from the days rather than from the flattened placements: a
        // placement does not reliably carry a way back to its day, and a
        // silent zero here would read as "the terrace tips nothing".
        Dictionary<ShiftZone, (double Hours, decimal Tips, int Shifts)> zones = [];

        foreach (Day day in days)
        {
            DayShift[] on = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();
            double dayHours = on.Sum(entry => entry.PaidDuration.TotalHours);

            foreach (DayShift entry in on)
            {
                double hours = entry.PaidDuration.TotalHours;
                decimal share = dayHours <= 0
                    ? 0m
                    : (day.Tips ?? 0m) * (decimal)(hours / dayHours);

                var (had, tips, count) = zones.GetValueOrDefault(entry.Zone);

                zones[entry.Zone] = (had + hours, tips + share, count + 1);
            }
        }

        ZoneTotalDto[] byZone = zones
            .Select(pair => new ZoneTotalDto(
                ZoneName(pair.Key),
                Math.Round(pair.Value.Hours, 2),
                Kopecks.Round(pair.Value.Tips),
                pair.Value.Hours <= 0
                    ? 0m
                    : Kopecks.Round(pair.Value.Tips / (decimal)pair.Value.Hours),
                pair.Value.Shifts))
            .OrderByDescending(row => row.tips_per_hour)
            .ToArray();

        // Both are kept per place and summed here for the headline, so the
        // figure on the dashboard and the figure inside each place's tax are
        // the same arithmetic rather than two that happen to agree.
        var overtime = OvertimeByPlace(around, byId, from, to);
        var premiums = PremiumsByPlace(days, byId);

        double overtimeHours = Math.Round(overtime.Values.Sum(pair => pair.Hours), 2);
        decimal overtimeExtra = overtime.Values.Sum(pair => Kopecks.Round(pair.Extra));
        double nightHours = Math.Round(premiums.Values.Sum(pair => pair.Night), 2);
        decimal premiumExtra = premiums.Values.Sum(pair => Kopecks.Round(pair.Extra));

        // What the work cost. Read here rather than folded into any total: a
        // taxi home is money that left after the wage arrived, and subtracting
        // it would stop the app agreeing with anybody's payslip.
        WorkExpense[] expenses = await _shifterQuery.GetExpensesAsync(userId, from, to, ct);

        decimal plannedEarned = planned.Sum(entry => Kopecks.Round(entry.Pay))
            + PeriodSalaryByPlace(days, workedOnly: false, around, today).Values.Sum(Kopecks.Round)
            - periodEarned;

        decimal paid = Kopecks.Round(payouts.Sum(payout => payout.Amount));

        LocationTotalDto[] byLocation = ByLocation(days, byId, around, today);

        // Summed from the per-place figures rather than recomputed: each place
        // taxes differently, and one blended rate would be a fiction. The
        // places are rounded line by line, so the headline is the sum of
        // what the places show — shifts, sales, tips, the period wage,
        // overtime and premiums, less tip-out and deductions — to the kopeck.
        decimal totalEarned = byLocation.Sum(total => total.earned);
        decimal tipsEarned = byLocation.Sum(total => total.tips);
        decimal salesEarned = byLocation.Sum(total => total.sales);
        decimal tipOut = byLocation.Sum(total => total.tip_out);
        decimal deductions = byLocation.Sum(total => total.deductions);
        decimal tax = byLocation.Sum(total => total.tax);
        decimal holiday = byLocation.Sum(total => total.holiday);

        // The period wage is not attached to any one place, so it is taxed at
        // the rate of the place its shifts belong to; where that is unknown it
        // stays untaxed rather than guessed at.
        string[] currencies = byLocation
            .Select(total => total.currency)
            .Where(code => code.Length > 0)
            .Distinct()
            .Order()
            .ToArray();

        return new DaysDto(
            dtos,
            Math.Round(worked.Sum(entry => entry.PaidDuration.TotalHours), 2),
            Math.Round(planned.Sum(entry => entry.PaidDuration.TotalHours), 2),
            shiftsEarned,
            salesEarned,
            tipsEarned,
            periodEarned,
            totalEarned,
            plannedEarned,
            days.Count(day => (day.Shifts ?? []).Any(entry => entry.Worked)),
            days.Count(day => (day.Shifts ?? []).Any(entry => !entry.Worked)),
            paid,
            // Negative means the payment fell short of what was calculated.
            // A recorded payout is the money that reached the hand, so it is
            // set against the take-home, as the payout schedule does; against
            // the gross every taxed period would look short by its tax.
            paid == 0m ? 0m : paid - (totalEarned - tax),
            tipOut,
            deductions,
            ByReason(days),
            RaiseHistory.Of(days, _clock.Today),
            ExpenseRules.ByKind(expenses),
            Kopecks.Round(expenses.Sum(expense => expense.Amount)),
            ExpenseRules.TravelShareOfTips(expenses, tipsEarned),
            tax,
            totalEarned - tax,
            holiday,
            currencies,
            byLocation,
            overtimeHours,
            overtimeExtra,
            nightHours,
            premiumExtra,
            revenueEarned,
            revenueCounted,
            guestsCounted,
            averageCheque,
            byZone,
            events.Select(EventHandler.ToDto).ToArray(),
            await ConvertAsync(byLocation, currencies, baseCurrency, to, payouts, ct)
        );
    }

    public async Task<DayDto> SaveAsync(
        DaySaveDto request,
        int userId,
        DateOnly date,
        CancellationToken ct)
    {
        if (request.note?.Length > NoteMaxLength)
            throw new ValidationException($"Note must be at most {NoteMaxLength} characters.");

        if (new[] { request.tips, request.tips_cash, request.tip_pool, request.deductions }
                .Concat((request.shifts ?? []).Select(entry => entry.revenue))
                .Any(amount => amount > MaxAmount))
            throw new ValidationException($"An amount must be at most {MaxAmount:0}.");

        // Money is kept to the kopeck, by the same rule it is reported by. A
        // figure typed by hand never has more; a longer one is a client's
        // floating-point tail, and stored as it came it would add fractions
        // of a kopeck to every total the day is part of.
        request = request with
        {
            tips = Kopecks.Round(request.tips),
            tips_cash = Kopecks.Round(request.tips_cash),
            tip_pool = Kopecks.Round(request.tip_pool),
            deductions = Kopecks.Round(request.deductions),
        };

        if (request.tips < 0 || request.tips_cash < 0)
            throw new ValidationException("Tips cannot be negative.");

        if (request.tips_cash > (request.tips ?? 0m))
            throw new ValidationException("Cash tips cannot exceed the total.");

        if (request.deductions < 0)
            throw new ValidationException("Deductions cannot be negative.");

        // Two devices, one day: whoever saves over a version they never saw
        // gets stopped, not merged. The day is always sent whole, so a stale
        // echo means the whole other edit would be buried. Old clients send
        // no version and keep last-write-wins — they cannot be asked.
        if (request.version is int seen)
        {
            // No row yet reads as version zero — the same zero a client sees
            // on an empty day — so creating a day both devices thought empty
            // conflicts only for the second one, which is the truth.
            var current = await _shifterQuery.GetDayVersionAsync(userId, date, ct) ?? 0;

            if (current != seen)
                throw new ConflictException(
                    "The day was changed on another device. Reload it, look at both versions, and decide.");
        }

        List<DayShift> shifts = await ResolveShiftsAsync(request.shifts, userId, date, ct);
        List<DaySale> sales = await ResolveSalesAsync(request.sales, userId, ct);

        // Where a shift on the day takes its tips from the pool, the person's
        // own share is derived rather than typed: the pool is the fact they
        // can see, their slice of it is arithmetic, and letting both be
        // entered by hand is how the two stop agreeing.
        decimal? tips = PooledTips(shifts, request.tip_pool) ?? request.tips;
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

        Day saved = await _shifterCommand.UpsertDayAsync(incoming, ct);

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
            throw new ValidationException("No dates given.");

        // A guard against a runaway range rather than a business rule: a rota
        // generator with a bad end date could otherwise ask for decades.
        if (request.dates.Length > MaxBulkDates)
            throw new ValidationException($"At most {MaxBulkDates} dates at a time.");

        bool add = request.mode?.ToLowerInvariant() switch
        {
            "add" => true,
            "remove" => false,
            _ => throw new ValidationException("mode must be add or remove.")
        };

        Shift[] shifts = await _shifterQuery.GetShiftsByIdsAsync(userId, [request.shift_id], ct);

        if (shifts.Length == 0)
            throw new NotFoundException("Shift does not exist.");

        StruckDay[] touched = await _shifterCommand.ApplyShiftAsync(
            userId, request.dates, shifts[0], add, _clock.Now, ct);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        return touched.Select(struck => new StruckDayDto(ToDto(struck.Day, byId), struck.Changed)).ToArray();
    }

    /// <summary>The range in one currency, or null where there is nothing to convert.</summary>
    private async Task<ConversionDto?> ConvertAsync(
        LocationTotalDto[] byLocation,
        string[] currencies,
        string? baseCurrency,
        DateOnly on,
        /// <summary>What arrived, each carrying the rate of the day it arrived.</summary>
        Payout[] payouts,
        CancellationToken ct)
    {
        if (_rates is null || baseCurrency is null) return null;

        var wanted = Money.NbuRateClient.Normalise(baseCurrency);

        // Places with no currency set earn in whatever the app is set to,
        // which is the base by definition.
        var codes = byLocation
            .Select(place => place.currency.Length == 3 ? place.currency.ToUpperInvariant() : wanted)
            .Distinct()
            .ToArray();

        // One currency and it is the base: there is nothing to say.
        if (codes.Length <= 1 && codes.All(code => code == wanted)) return null;

        // The second opinion, asked for only where the base is hryvnia: a
        // Ukrainian bank's buy rate says nothing useful about converting
        // zlotys into euros, and printing it there would be a number beside
        // the wrong question. Asked alongside the official rate rather than
        // after it, so that two slow banks cost the wait of one.
        var asking = wanted == "UAH" && _market is not null
            ? _market.QuotesAsync(ct)
            : null;

        var rates = await _rates.OnAsync([.. codes, wanted], on, ct);

        var market = asking is null ? null : await asking;

        List<ConvertedPlaceDto> places = [];
        List<string> unconverted = [];
        decimal total = 0m;
        decimal net = 0m;

        foreach (var place in byLocation)
        {
            var code = place.currency.Length == 3 ? place.currency.ToUpperInvariant() : wanted;
            var converted = Money.RateService.Convert(place.earned, code, wanted, rates);

            places.Add(new ConvertedPlaceDto(
                place.location_id, place.name, code, place.earned, converted));

            if (converted is null)
            {
                if (!unconverted.Contains(code)) unconverted.Add(code);

                continue;
            }

            total += converted.Value;
            net += Money.RateService.Convert(place.net, code, wanted, rates) ?? 0m;
        }

        return new ConversionDto(
            wanted,
            Kopecks.Round(total),
            Kopecks.Round(net),
            [.. places],
            rates
                .Where(rate => codes.Contains(rate.Key))
                .OrderBy(rate => rate.Key)
                .Select(rate => new RateUsedDto(
                    rate.Key,
                    Money.NbuRateClient.Format(rate.Value.Rate),
                    rate.Value.On.ToString("yyyy-MM-dd"),
                    market is not null && market.TryGetValue(rate.Key, out var quote)
                        ? Money.NbuRateClient.Format(quote.Buy)
                        : null,
                    market is not null && market.TryGetValue(rate.Key, out var quoted)
                        ? quoted.On.ToString("yyyy-MM-dd")
                        : null))
                .ToArray(),
            [.. unconverted],
            PaidAt(payouts, wanted));
    }

    /// <summary>What arrived, at the rate of the day each payment landed.</summary>
    private static decimal? PaidAt(Payout[] payouts, string wanted)
    {
        var any = false;
        decimal total = 0m;

        foreach (var payout in payouts)
        {
            // The payment's own currency, as it was recorded: one the bank does
            // not quote is not a hryvnia, and is only added through a rate.
            var code = payout.Currency.Length == 3
                ? Money.NbuRateClient.Code(payout.Currency)
                : wanted;

            if (code == wanted)
            {
                total += payout.Amount;
                continue;
            }

            // Only via the hryvnia, which is the only thing the stored rate
            // is against. Anything else would need a rate nobody wrote down.
            if (payout.RateToBase is not decimal rate || wanted != "UAH") return null;

            total += Kopecks.Round(payout.Amount * rate);
            any = true;
        }

        return any ? Kopecks.Round(total) : null;
    }

    /// <summary>Empty and null both mean "no colour": the client clears the swatch by sending either, and neither should…</summary>
    private static string? NormaliseColour(string? colour)
    {
        if (string.IsNullOrWhiteSpace(colour)) return null;

        string trimmed = colour.Trim();

        if (!HexColour().IsMatch(trimmed))
            throw new ValidationException("Colour must be a hex value like #1F3A5F.");

        return trimmed.ToUpperInvariant();
    }

    public async Task<DayDto[]> ColourAsync(
        BulkColourDto request,
        int userId,
        CancellationToken ct)
    {
        if (request.days is null or [])
            throw new ValidationException("No days given.");

        // Same guard as the bulk shift call: a runaway range would otherwise
        // paint decades, and nobody meant to.
        if (request.days.Length > MaxBulkDates)
            throw new ValidationException($"At most {MaxBulkDates} days at a time.");

        // Last value wins on a repeated date rather than the request being
        // rejected: a pattern laid over an overlapping selection is a normal
        // thing to send, and the caller's intent is plain.
        Dictionary<DateOnly, string?> colours = request.days
            .GroupBy(entry => entry.date)
            .ToDictionary(group => group.Key, group => NormaliseColour(group.Last().colour));

        Day[] touched = await _shifterCommand.ApplyColourAsync(userId, colours, ct);

        Location[] places = await _shifterQuery.GetLocationsAsync(userId, true, ct);
        Dictionary<int, Location> byId = places.ToDictionary(place => place.Id);

        return touched.Select(day => ToDto(day, byId)).ToArray();
    }

    /// <summary>The person's cut of the day's pool, or null when nothing on the day is pooled.</summary>
    private static decimal? PooledTips(List<DayShift> shifts, decimal? pool)
    {
        if (pool is not decimal amount || amount <= 0m) return null;

        decimal[] shares = shifts
            .Where(shift => shift.TipSource == TipSource.Pool && shift.TipPoolPercent > 0m)
            .Select(shift => shift.TipPoolPercent!.Value)
            .ToArray();

        if (shares.Length == 0) return null;

        return Kopecks.Round(amount * shares.Sum() / 100m);
    }

    private async Task<List<DayShift>> ResolveShiftsAsync(
        DayShiftSaveDto[]? requested,
        int userId,
        DateOnly date,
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
            throw new NotFoundException("Some shifts do not exist.");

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
                DayShift placed = DayShift.From(shift, workedById[shift.Id], date);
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
            throw new ValidationException("A position is listed more than once.");

        int[] ids = wanted.Select(entry => entry.sales_id).ToArray();

        Sales[] positions = await _shifterQuery.GetSalesByIdsAsync(userId, ids, ct);

        if (positions.Length != ids.Length)
            throw new NotFoundException("Some sales positions do not exist.");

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

    /// <summary>Extra owed for hours past the weekly threshold.</summary>
    public static Dictionary<int, (double Hours, decimal Extra)> OvertimeByPlace(
        Day[] days,
        Dictionary<int, Location> locations,
        DateOnly? from = null,
        DateOnly? to = null)
    {
        var byWeek = days
            .SelectMany(day => (day.Shifts ?? []).Select(entry => (day.Date, entry)))
            .Where(pair => pair.entry.Worked)
            .GroupBy(pair => (
                Location: pair.entry.Shift?.LocationId ?? 0,
                Year: ISOWeek.GetYear(pair.Date.ToDateTime(TimeOnly.MinValue)),
                Week: ISOWeek.GetWeekOfYear(pair.Date.ToDateTime(TimeOnly.MinValue))));

        Dictionary<int, (double Hours, decimal Extra)> byPlace = [];

        foreach (var week in byWeek)
        {
            locations.TryGetValue(week.Key.Location, out Location? place);

            // The ?? only catches a place that is absent, not one holding a
            // zero — and places that predate the rule hold exactly that. A
            // threshold of zero makes the first hour of the week overtime and
            // every hour after it, which with the old zero multiplier
            // cancelled the month's pay outright.
            double threshold = place?.OvertimeWeeklyHours is double stated and > 0
                ? stated
                : DefaultOvertimeHours;
            decimal multiplier = place?.OvertimeMultiplier ?? DefaultOvertimeMultiplier;

            double running = 0;

            foreach (var (on, entry) in week.OrderBy(pair => pair.Date))
            {
                double hours = entry.PaidDuration.TotalHours;
                double before = running;

                running += hours;

                if (running <= threshold) continue;

                // Only the part of this shift that sits past the line.
                double over = running - Math.Max(before, threshold);

                // The whole week is walked so the threshold is reached where
                // it really is; only the days the caller asked about are
                // reported, or a month would count its neighbours' overtime.
                if (from is DateOnly start && on < start) continue;
                if (to is DateOnly end && on > end) continue;

                // Never below zero. A multiplier under 1 makes the factor
                // negative, and then an overtime hour subtracts an hour's pay
                // and the app reports the loss as what the overtime brought.
                // The form has always refused such a value; rows that predate
                // the rule held one anyway, so the arithmetic refuses it too.
                decimal premium = Math.Max(0m, multiplier - 1m);

                decimal paid = entry.SalaryPeriod == SalaryPeriod.Hour
                    ? (decimal)over * (entry.SalaryAmount ?? 0m) * premium
                    : 0m;

                var (hoursSoFar, extraSoFar) = byPlace.GetValueOrDefault(week.Key.Location);

                byPlace[week.Key.Location] = (hoursSoFar + over, extraSoFar + paid);
            }
        }

        return byPlace;
    }

    /// <summary>What the night and public-holiday rules add across a range.</summary>
    private static Dictionary<int, (double Night, decimal Extra)> PremiumsByPlace(
        Day[] days,
        Dictionary<int, Location> locations)
    {
        Dictionary<int, (double Night, decimal Extra)> byPlace = [];

        foreach (Day day in days)
        {
            foreach (DayShift entry in (day.Shifts ?? []).Where(shift => shift.Worked))
            {
                locations.TryGetValue(entry.Shift?.LocationId ?? 0, out Location? place);

                if (place is null) continue;

                (TimeOnly from, TimeOnly to) =
                    entry.ActualStart is TimeOnly begin && entry.ActualEnd is TimeOnly finish
                        ? (begin, finish)
                        : (entry.StartTime, entry.EndTime);

                double night = PremiumCalculator.NightHours(from, to, place.NightFrom, place.NightTo);

                // The premium is paid on hours somebody is paid for. Counting
                // it on the raw clock paid the night rate through an unpaid
                // break — the two figures were measured from different bases.
                double clock = (entry.ActualStart is TimeOnly && entry.ActualEnd is TimeOnly
                    ? PremiumCalculator.Span(from, to)
                    : entry.Duration.TotalHours);

                double paidShare = clock <= 0 ? 0 : entry.PaidDuration.TotalHours / clock;

                double paid = entry.PaidDuration.TotalHours;

                night = Math.Min(night * paidShare, paid);

                // The holiday is judged on the same hours as the night window —
                // the recorded ones where both edges exist — and only the hours
                // that fall on the holiday day earn its rate. A shift ending at
                // midnight before a holiday has no minute on it.
                bool startDay = Holidays.IsPublicHoliday(place.HolidayCountry, day.Date);
                bool nextDay = Holidays.IsPublicHoliday(place.HolidayCountry, day.Date.AddDays(1));

                double holidayClock = startDay || nextDay
                    ? PremiumCalculator.HolidayHours(from, to, startDay, nextDay)
                    : 0;

                // A shift wholly on the holiday is paid it on every paid hour,
                // exactly; a part of one shares the unpaid break like the night.
                double holiday = holidayClock <= 0 ? 0
                    : holidayClock >= Math.Round(clock, 4) ? paid
                    : Math.Min(holidayClock * paidShare, paid);

                double nightOnHoliday = holiday > 0
                    ? Math.Min(
                        PremiumCalculator.NightHoursOnHoliday(
                            from, to, place.NightFrom, place.NightTo, startDay, nextDay) * paidShare,
                        night)
                    : 0;

                decimal earned = entry.SalaryPeriod == SalaryPeriod.Hour && paid > 0
                    ? PremiumCalculator.Extra(
                        night,
                        holiday,
                        nightOnHoliday,
                        entry.SalaryAmount ?? 0m,
                        place.NightMultiplier,
                        place.PublicHolidayMultiplier)
                    : 0m;

                int key = entry.Shift?.LocationId ?? 0;
                var (nightSoFar, extraSoFar) = byPlace.GetValueOrDefault(key);

                byPlace[key] = (
                    nightSoFar + (place.NightMultiplier > 1m ? night : 0),
                    extraSoFar + earned);
            }
        }

        return byPlace;
    }

    /// <summary>Worked hours and pay per place of work.</summary>
    internal static LocationTotalDto[] ByLocation(
        Day[] days,
        Dictionary<int, Location> locations,
        Day[]? around = null,
        DateOnly? today = null)
    {
        // Tips and sales sit on the day, not on a shift, so a day split between
        // two places shares them out by the hours each place got. Anything else
        // would hand one location money the other earned.
        Dictionary<int, LocationAccumulator> totals = [];

        // The three figures that used to exist only in the headline. Without
        // them a place with a monthly salary reported no tax, no holiday
        // accrual and — the expensive one — an "expected" of zero, so a whole
        // unpaid wage never showed up as owed.
        Dictionary<int, decimal> periodPay = PeriodSalaryByPlace(days, workedOnly: true, around, today);

        // Overtime is reckoned over whole weeks and reported only for the days
        // asked about, so a week straddling a month boundary reaches its
        // threshold instead of falling short in both months.
        var overtime = days.Length == 0
            ? []
            : OvertimeByPlace(
                around ?? days,
                locations,
                days.Min(day => day.Date),
                days.Max(day => day.Date));

        var premiums = PremiumsByPlace(days, locations);

        foreach (Day day in days)
        {
            DaySplit split = SplitOf(day, locations);
            DayShift[] worked = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();

            // The day's tips and sales as the day shows them, shared out to
            // the kopeck, so the places add up to the day and not to a kopeck
            // either side of it. Tip-out and deductions are each place's own
            // lines, the same ones the day adds up, so a range adds up to its
            // days.
            decimal tipsOfDay = Kopecks.Round(split.Tips);
            Dictionary<int, decimal> tipsHere = Kopecks.Apportion(
                tipsOfDay,
                split.Weight.Keys.ToDictionary(key => key, key => tipsOfDay * split.TipsShare(key)));
            decimal salesOfDay = (day.Sales ?? []).Sum(entry => Kopecks.Round(entry.Earned));
            Dictionary<int, decimal> salesHere = Kopecks.Apportion(
                salesOfDay,
                split.Weight.Keys.ToDictionary(key => key, key => salesOfDay * split.Share(key)));
            Dictionary<int, decimal> tipOutHere = split.TipOutByPlace(locations);
            Dictionary<int, decimal> deductionsHere = split.DeductionsByPlace(locations);

            foreach (int key in split.Weight.Keys)
            {
                DayShift[] here = worked
                    .Where(entry => (entry.Shift?.LocationId ?? 0) == key)
                    .ToArray();

                if (!totals.TryGetValue(key, out LocationAccumulator? bucket))
                {
                    Location? place = (day.Shifts ?? [])
                        .Where(entry => (entry.Shift?.LocationId ?? 0) == key)
                        .Select(entry => entry.Shift?.Location)
                        .FirstOrDefault(location => location is not null);

                    // The rules come from the map, not from the navigation
                    // property: a no-tracking read gives a fresh Location
                    // instance per day and only the map is authoritative.
                    locations.TryGetValue(key, out Location? rules);

                    bucket = new LocationAccumulator
                    {
                        Name = place?.Name ?? "No location",
                        Colour = place?.Colour ?? "#8D97A5",
                        Currency = rules?.Currency ?? string.Empty,
                        TaxPercent = rules?.TaxPercent ?? 0m,
                        TaxTips = rules?.TaxTips ?? false,
                        HolidayPercent = rules?.HolidayPercent ?? 0m,
                    };

                    totals[key] = bucket;
                }

                bucket.Hours += here.Sum(entry => entry.PaidDuration.TotalHours);
                // Each shift as the day shows it; the period wage, overtime and
                // premiums below are rounded per place the same way, so the
                // headline parts are sums of what the places hold.
                bucket.ShiftPay += here.Sum(entry => Kopecks.Round(entry.Pay));
                bucket.Tips += tipsHere[key];
                bucket.Sales += salesHere[key];
                bucket.TipOut += tipOutHere[key];
                bucket.Deductions += deductionsHere[key];
                if (here.Length > 0) bucket.Days += 1;
            }
        }

        // Added once at the end rather than per day: a weekly wage belongs to
        // its week, not to each day of it, and the overtime and premium figures
        // are already whole.
        foreach (var (key, amount) in periodPay)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(amount);

        foreach (var (key, pair) in overtime)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(pair.Extra);

        foreach (var (key, pair) in premiums)
            Bucket(totals, key, locations).ShiftPay += Kopecks.Round(pair.Extra);

        return totals
            .Select(pair =>
            {
                LocationTotalDto total = Total(pair.Key, pair.Value);

                // The journey, where the place knows about one. Worked out from
                // the finished total so it can never drift from the hours and
                // the take-home it is a comparison against.
                return locations.TryGetValue(pair.Key, out Location? where)
                    ? total with { commute = CommuteMath.For(where, total) }
                    : total;
            })
            .OrderByDescending(total => total.earned)
            .ToArray();
    }

    /// <summary>One place's figures, each rounded to the kopeck, with every total made of the rounded lines it is shown beside.</summary>
    // The place's earned is the sum of the lines the payslip check lists for
    // it, and the range's headline is the sum of the places, so nothing a
    // client adds up can come out a kopeck away from the total it is shown.
    private static LocationTotalDto Total(int key, LocationAccumulator bucket)
    {
        decimal pay = Kopecks.Round(bucket.ShiftPay);
        decimal tips = Kopecks.Round(bucket.Tips);
        decimal sales = Kopecks.Round(bucket.Sales);
        decimal tipOut = Kopecks.Round(bucket.TipOut);
        decimal deductions = Kopecks.Round(bucket.Deductions);

        decimal earned = pay + tips + sales - tipOut - deductions;

        // Tax is charged on what the place declares. Tips are in or out
        // depending on the house rule, and tip-out is never taxed — that
        // money was handed on before it was ever income.
        decimal taxable = pay + sales + (bucket.TaxTips ? tips - tipOut : 0m);
        decimal tax = Kopecks.Round(Math.Max(0m, taxable) * bucket.TaxPercent / 100m);

        // Holiday accrues on the wage only, and is owed later: it is
        // reported beside the totals, never added to them.
        decimal holiday = Kopecks.Round(pay * bucket.HolidayPercent / 100m);

        return new LocationTotalDto(
            key,
            bucket.Name,
            bucket.Colour,
            Math.Round(bucket.Hours, 2),
            earned,
            bucket.Days,
            tips,
            sales,
            tipOut,
            deductions,
            bucket.Hours == 0 ? 0m : Kopecks.Round(earned / (decimal)bucket.Hours),
            tax,
            earned - tax,
            holiday,
            bucket.Currency);
    }

    /// <summary>The bucket for a place, made if it is not there yet.</summary>
    private static LocationAccumulator Bucket(
        Dictionary<int, LocationAccumulator> totals,
        int key,
        Dictionary<int, Location> locations)
    {
        if (totals.TryGetValue(key, out LocationAccumulator? found)) return found;

        locations.TryGetValue(key, out Location? rules);

        LocationAccumulator made = new LocationAccumulator
        {
            Name = rules?.Name ?? "No location",
            Colour = rules?.Colour ?? "#8D97A5",
            Currency = rules?.Currency ?? string.Empty,
            TaxPercent = rules?.TaxPercent ?? 0m,
            TaxTips = rules?.TaxTips ?? false,
            HolidayPercent = rules?.HolidayPercent ?? 0m,
        };

        totals[key] = made;

        return made;
    }

    private sealed class LocationAccumulator
    {
        public string Name = string.Empty;
        public string Colour = string.Empty;
        public string Currency = string.Empty;
        public decimal TaxPercent;
        public bool TaxTips;
        public decimal HolidayPercent;
        public double Hours;
        public decimal ShiftPay;
        public decimal Tips;
        public decimal Sales;
        public decimal TipOut;
        public decimal Deductions;
        public int Days;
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

    /// <summary>Fines grouped by what caused them, largest first, over a range of days.</summary>
    public static DeductionReasonDto[] ByReason(IEnumerable<Day> days)
        => days
            .Where(day => (day.Deductions ?? 0m) > 0m)
            // Blank counts as unsaid. `?? "unsaid"` caught the null and let an
            // empty string through as a group of its own, so a year's page
            // drew two buckets that mean the same thing and could only name
            // one of them: «Причина не записана — 3 000 ₴» over a nameless bar
            // holding another 250.
            .GroupBy(day => string.IsNullOrWhiteSpace(day.DeductionReason) ? "unsaid" : day.DeductionReason!)
            .Select(group => new DeductionReasonDto(
                group.Key,
                Kopecks.Round(group.Sum(day => day.Deductions ?? 0m)),
                group.Count()))
            .OrderByDescending(entry => entry.amount)
            .ThenBy(entry => entry.reason)
            .ToArray();

    private static decimal DeductionsFor(Day day, Dictionary<int, Location> locations)
        => SplitOf(day, locations).DeductionsByPlace(locations).Values.Sum();

    /// <summary>How one day divides between the places worked on it.</summary>
    private sealed record DaySplit(
        Dictionary<int, double> Weight,
        double Hours,
        decimal Tips,
        decimal Sales,
        decimal GrossSales,
        decimal Fine,
        /// <summary>The places actually worked today, which is not the same as the places on today.</summary>
        HashSet<int> Worked,
        /// <summary>The one place that takes all of the day's tips, where the places of the day are paid in different
        /// currencies; null where they share them by the hours.</summary>
        int? TipsTo)
    {
        public double Total => Weight.Values.Sum();

        public decimal Share(int place)
            => Total <= 0 ? 0m : (decimal)(Weight.GetValueOrDefault(place) / Total);

        /// <summary>The place's share of the day's tips: by the hours, or all or nothing where one place takes them.</summary>
        public decimal TipsShare(int place)
            => TipsTo is int owner ? (place == owner ? 1m : 0m) : Share(place);

        /// <summary>Each place's own rule, on its own share of the day.</summary>
        public decimal TipOut(int place, Dictionary<int, Location> locations)
        {
            if (!locations.TryGetValue(place, out Location? rules)) return 0m;

            decimal share = Share(place);

            return Tips * TipsShare(place) * rules.TipOutOfTipsPercent / 100m
                + GrossSales * share * rules.TipOutOfSalesPercent / 100m;
        }

        /// <summary>Each place's tip-out for the day, rounded to the kopeck on its own.</summary>
        // Every place hands on under its own rule, so each is its own line,
        // and the day and any range are sums of those lines. Rounding the
        // day's sum once and sharing it out instead would hand the odd kopeck
        // of a tie to the same place every day.
        public Dictionary<int, decimal> TipOutByPlace(Dictionary<int, Location> locations)
            => Weight.Keys.ToDictionary(place => place, place => Kopecks.Round(TipOut(place, locations)));

        /// <summary>Each place's deductions for the day: its share of the fine, shared out to the kopeck, and its own meal.</summary>
        // The fine follows the hours, because a fine belongs to the day; the
        // meal belongs to the place and is whole on its own.
        public Dictionary<int, decimal> DeductionsByPlace(Dictionary<int, Location> locations)
        {
            decimal fine = Kopecks.Round(Fine);
            Dictionary<int, decimal> fines = Kopecks.Apportion(
                fine,
                Weight.Keys.ToDictionary(place => place, place => fine * Share(place)));

            return Weight.Keys.ToDictionary(
                place => place,
                place => fines[place]
                    + (Worked.Contains(place) && locations.TryGetValue(place, out Location? rules)
                        ? Kopecks.Round(rules.MealDeduction)
                        : 0m));
        }
    }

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

    private static DaySplit SplitOf(Day day, Dictionary<int, Location> locations)
    {
        DayShift[] worked = (day.Shifts ?? []).Where(entry => entry.Worked).ToArray();

        double hours = worked.Sum(entry => entry.PaidDuration.TotalHours);

        // Hours where there are hours. A day whose worked shifts price by the
        // day, or whose only money is tips on a shift still marked planned,
        // still has to land somewhere — otherwise it stays in the total and
        // disappears from every per-place figure, and the parts stop summing
        // to the whole.
        Dictionary<int, double> weight;
        DayShift[] weighed;

        if (hours > 0)
        {
            weighed = worked;
            weight = worked
                .GroupBy(entry => entry.Shift?.LocationId ?? 0)
                .ToDictionary(group => group.Key, group => group.Sum(e => e.PaidDuration.TotalHours));
        }
        else
        {
            weighed = worked.Length > 0 ? worked : (day.Shifts ?? []).ToArray();

            weight = weighed.Length > 0
                ? weighed
                    .GroupBy(entry => entry.Shift?.LocationId ?? 0)
                    .ToDictionary(group => group.Key, group => (double)group.Count())
                : new Dictionary<int, double> { [0] = 1 };
        }

        return new DaySplit(
            weight,
            hours,
            day.Tips ?? 0m,
            (day.Sales ?? []).Sum(entry => entry.Earned),
            (day.Sales ?? []).Sum(entry => entry.Quantity * entry.UnitPrice),
            day.Deductions ?? 0m,
            worked.Select(entry => entry.Shift?.LocationId ?? 0).ToHashSet(),
            TipsTo(weighed, weight, locations));
    }

    /// <summary>The place that takes all of the day's tips where its places are paid in different currencies, or null…</summary>
    // The day's tips are one figure with no currency on it. Shared out by the
    // hours between a place paid in euros and one paid in hryvnia, part of
    // the euros would be counted as hryvnia, one to one. So on such a day
    // they go whole to the place of the shift that ended last: tips are
    // written down when the day is closed, and the late shift is the one
    // that takes them. A day whose places share a currency shares its tips
    // by the hours, as it always has.
    private static int? TipsTo(
        DayShift[] weighed, Dictionary<int, double> weight, Dictionary<int, Location> locations)
    {
        if (weight.Count < 2) return null;

        // No currency is the app's own, the hryvnia.
        string CurrencyOf(int place)
        {
            string code = locations.TryGetValue(place, out Location? rules)
                ? Money.NbuRateClient.Code(rules.Currency)
                : string.Empty;

            return code.Length == 0 ? "UAH" : code;
        }

        if (weight.Keys.Select(CurrencyOf).Distinct().Count() < 2) return null;

        // Ended last; on a tie, started last; on that too, the one entered
        // last, by its row rather than by where it came back in a list read
        // without an order. A shift past midnight ends the next day.
        return weighed
            .Select((entry, index) =>
            {
                TimeOnly start = entry.ActualStart is TimeOnly begin && entry.ActualEnd is TimeOnly
                    ? begin
                    : entry.StartTime;

                return (
                    Place: entry.Shift?.LocationId ?? 0,
                    End: start.ToTimeSpan() + entry.Duration,
                    Start: start,
                    Id: entry.Id,
                    Index: index);
            })
            .OrderBy(shift => shift.End)
            .ThenBy(shift => shift.Start)
            .ThenBy(shift => shift.Id)
            .ThenBy(shift => shift.Index)
            .Last()
            .Place;
    }

    private static decimal TipOutFor(Day day, Dictionary<int, Location> locations)
        => SplitOf(day, locations).TipOutByPlace(locations).Values.Sum();

    /// <summary>A weekly or monthly wage is earned once per period, however many shifts fall inside it.</summary>
    private static (int ShiftId, int Year, int Slot) SlotOf(DayShift entry, DateOnly date)
    {
        DateTime moment = date.ToDateTime(TimeOnly.MinValue);

        return entry.SalaryPeriod == SalaryPeriod.Week
            ? (entry.ShiftId, ISOWeek.GetYear(moment), ISOWeek.GetWeekOfYear(moment))
            : (entry.ShiftId, date.Year, date.Month);
    }

    /// <summary>Public because it is the only correct way to count a weekly or monthly wage, and there is now more than one…</summary>
    public static decimal PeriodSalary(Day[] days, bool workedOnly, Day[]? around = null, DateOnly? today = null)
        => PeriodSalaryByPlace(days, workedOnly, around, today).Values.Sum();

    /// <summary>The days a range's wages and overtime depend on: every calendar month and every ISO week it touches.</summary>
    // Public for the same reason PeriodSalary is. Whoever asks what a range
    // of days came to has to hand over the days around it as well, and the
    // callers that measured that margin for themselves each measured it
    // differently: a week either side is enough for a range that opens on the
    // first of a month and closes on the last, and for no other.
    public static (DateOnly From, DateOnly To) ContextOf(DateOnly from, DateOnly to)
    {
        DateOnly monthStart = new(from.Year, from.Month, 1);
        DateOnly monthEnd = new DateOnly(to.Year, to.Month, 1).AddMonths(1).AddDays(-1);

        // A week reaches at most six days past either end of a month.
        return (monthStart.AddDays(-7), monthEnd.AddDays(7));
    }

    /// <summary>Weekly and monthly wages, counted once per period they cover and attributed to the place that owes them.</summary>
    // Public for the same reason PeriodSalary is: the chronicle needs each
    // place's share of the period wages, and reimplementing the split there
    // would fork the one formula this guard-tested file owns.
    /// <remarks>What was earned in a period still running is shared between the shifts worked in it and the shifts still
    /// planned on its remaining days, from today on. Shared between the worked ones alone, the first shift of a month was
    /// worth the whole month's wage and "earned so far" read the full salary on the 2nd. A shift planned on a day already
    /// past and never worked is not part of that count. A finished period has no remaining days, so it is shared between
    /// the shifts worked in it, as it always was. The planned reading, over every shift, is unchanged: the whole wage
    /// less what is earned is what is still ahead.</remarks>
    public static Dictionary<int, decimal> PeriodSalaryByPlace(
        Day[] days,
        bool workedOnly,
        Day[]? around = null,
        DateOnly? today = null)
    {
        Dictionary<int, decimal> byPlace = [];

        if (days.Length == 0) return byPlace;

        // Which shifts the earned share is divided between: the worked ones,
        // and where a today is known, the ones still ahead of it as well.
        bool Divides(DayShift entry, DateOnly date)
            => !workedOnly || entry.Worked || (today is DateOnly now && date >= now);

        // How many days of each period were worked, counted over a window
        // wider than the range. A salary is earned across the whole month, so
        // ten days of it are worth ten days' share — asking for the first
        // third of August and being told the whole month's wage is the one
        // place in the app where the answer depended on where you drew the
        // line, and two adjacent ranges added up to twice the truth.
        Dictionary<(int, int, int), int> inPeriod = [];

        foreach (Day day in around ?? days)
        {
            foreach (DayShift entry in day.Shifts ?? [])
            {
                if (!entry.IsPeriodSalary) continue;
                if (!Divides(entry, day.Date)) continue;

                var key = SlotOf(entry, day.Date);

                inPeriod[key] = inPeriod.GetValueOrDefault(key) + 1;
            }
        }

        foreach (Day day in days)
        {
            foreach (DayShift entry in day.Shifts ?? [])
            {
                if (!entry.IsPeriodSalary) continue;
                if (workedOnly && !entry.Worked) continue;

                var slot = SlotOf(entry, day.Date);

                // The day's share of its period's wage. Days worked in the
                // period, not calendar days: a month with five shifts in it
                // pays the salary over those five, so any range containing
                // them adds up to the salary and no range containing none of
                // them claims a penny of it. A month still running counts the
                // shifts still ahead in it too, so its shares grow evenly.
                int worked = inPeriod.GetValueOrDefault(slot);

                if (worked <= 0) continue;

                int place = entry.Shift?.LocationId ?? 0;

                byPlace[place] = byPlace.GetValueOrDefault(place)
                    + (entry.SalaryAmount ?? 0m) / worked;
            }
        }

        return byPlace;
    }

    /// <summary>Locations are needed for the tip-out, so the day-level view takes them too; an empty map simply means no rule…</summary>
    private static DayDto ToDto(Day day) => ToDto(day, []);

    private static DayDto ToDto(Day day, Dictionary<int, Location> locations)
    {
        // Every amount leaves here rounded to the kopeck, and the day's own
        // figures are the sums of those rounded lines, so a day reads the same
        // added up by hand as it does from the server.
        decimal tipOut = TipOutFor(day, locations);
        decimal deductions = DeductionsFor(day, locations);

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

        decimal salesPay = sales.Sum(entry => entry.earned);
        decimal workedPay = shifts.Where(s => s.worked).Sum(s => s.earned);
        decimal plannedPay = shifts.Where(s => !s.worked).Sum(s => s.earned);

        return new DayDto(
            day.Date,
            shifts,
            sales,
            // Rounded on the way out as well as on the way in: rows written
            // before the rule, or by a path that skipped it, still have tails.
            Kopecks.Round(day.Tips),
            Kopecks.Round(day.TipsCash),
            Kopecks.Round(day.TipPool),
            tipOut,
            deductions,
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
            BelowFloor(day, locations),
            Math.Round(shifts.Where(s => s.worked).Sum(s => s.hours), 2),
            workedPay + salesPay + Kopecks.Round(day.Tips ?? 0m) - tipOut - deductions,
            plannedPay,
            day.Version,
            Kopecks.Round(day.Deductions ?? 0m)
        );
    }

    /// <summary>Whether any worked shift on this day came out under the floor its place is set to.</summary>
    private static bool BelowFloor(Day day, Dictionary<int, Location> locations)
    {
        foreach (var entry in day.Shifts ?? [])
        {
            if (!entry.Worked) continue;
            if (entry.Shift?.LocationId is not int placeId) continue;
            if (!locations.TryGetValue(placeId, out var place)) continue;
            if (place.MinimumHourly <= 0m) continue;

            var hours = (decimal)entry.PaidDuration.TotalHours;

            // No hours means no rate to judge: a period wage lands on the
            // range, not on the shift, and dividing by zero is not a verdict.
            if (hours <= 0m) continue;

            if (entry.Pay / hours < place.MinimumHourly) return true;
        }

        return false;
    }

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColour();
}
