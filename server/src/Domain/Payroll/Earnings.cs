using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>What a range of days came to, as the calendar shows it: the headline and every part of it.</summary>
public sealed record RangeEarnings(
    double Hours,
    double PlannedHours,
    decimal ShiftsEarned,
    decimal SalesEarned,
    decimal TipsEarned,
    /// <summary>Weekly and monthly wages, counted once per period they cover.</summary>
    decimal PeriodEarned,
    /// <summary>Everything already earned in the range.</summary>
    decimal TotalEarned,
    /// <summary>Shifts in the range that are still ahead.</summary>
    decimal PlannedEarned,
    int DaysWorked,
    int DaysPlanned,
    decimal Paid,
    /// <summary>Paid less the take-home: negative means the payment fell short.</summary>
    decimal Difference,
    decimal TipOut,
    decimal Deductions,
    decimal Tax,
    decimal NetEarned,
    decimal HolidayAccrued,
    /// <summary>Every currency the places of the range are paid in, where one is set.</summary>
    string[] Currencies,
    PlaceTotal[] Places,
    double OvertimeHours,
    decimal OvertimeEarned,
    double NightHours,
    decimal PremiumEarned,
    /// <summary>The share of the takings, already inside ShiftsEarned.</summary>
    decimal RevenueEarned,
    decimal RevenueCounted,
    int GuestsCounted,
    decimal? AverageCheque,
    ZoneTotal[] ByZone,
    /// <summary>Each day's part of the overtime and of the weekly and monthly wages: the money of the range no day's
    /// own earned holds. A day's earned plus its parts, added up over the range, is TotalEarned.</summary>
    Dictionary<DateOnly, DayParts> ByDay);

/// <summary>A day's part of the money that belongs to a period rather than to the day.</summary>
/// <param name="Overtime">What the hours past the week's threshold worked on the day add.</param>
/// <param name="Salary">The day's share of its weekly and monthly wages, in whole kopecks.</param>
public sealed record DayParts(decimal Overtime, decimal Salary);

/// <summary>One month of a range in one currency, as the calendar shows that month.</summary>
/// <param name="Month">"yyyy-MM".</param>
/// <param name="Days">Days with a worked shift at a place paid in the currency.</param>
/// <param name="Earned">The places paid in the currency, each as the calendar adds it up.</param>
/// <param name="Tips">Their share of the month's tips, already inside Earned.</param>
public sealed record MonthEarnings(string Month, string Currency, int Days, double Hours, decimal Earned, decimal Tips);

/// <summary>"Earned" over a range of days.</summary>
public static class Earnings
{
    /// <summary>The range as the calendar shows it: shifts, sales, tips, the period wage, overtime and premiums, less
    /// tip-out and deductions, place by place and summed from the places.</summary>
    /// <param name="days">The days of the range.</param>
    /// <param name="around">The days around it, wide enough for every week and month the range touches.</param>
    /// <param name="payouts">What arrived for the range.</param>
    /// <param name="today">One today for every share in the answer, so the parts and the places agree on what a running
    /// month is divided between.</param>
    public static RangeEarnings For(
        Day[] days,
        Day[] around,
        Dictionary<int, Location> locations,
        Payout[] payouts,
        DateOnly from,
        DateOnly to,
        DateOnly today)
    {
        DayShift[] entries = days.SelectMany(day => day.Shifts ?? []).ToArray();
        DayShift[] worked = entries.Where(entry => entry.Worked).ToArray();
        DayShift[] planned = entries.Where(entry => !entry.Worked).ToArray();

        // Shifts as the days show them, and the period wage, overtime and
        // premiums as each place holds them, so the parts of the headline
        // add up to the places below to the kopeck. Revenue is a note beside
        // them, already inside the shifts, and is rounded once.
        decimal shiftsEarned = worked.Sum(entry => Kopecks.Round(entry.Pay));
        decimal periodEarned = PeriodSalary.ByPlace(days, workedOnly: true, around, today).Values.Sum(Kopecks.Round);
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

        // Both are kept per place and summed here for the headline, so the
        // figure on the dashboard and the figure inside each place's tax are
        // the same arithmetic rather than two that happen to agree.
        var overtime = OvertimeRule.ByPlace(around, locations, from, to);
        var premiums = PremiumRule.ByPlace(days, locations);

        double overtimeHours = Math.Round(overtime.Values.Sum(pair => pair.Hours), 2);
        decimal overtimeExtra = overtime.Values.Sum(pair => Kopecks.Round(pair.Extra));
        double nightHours = Math.Round(premiums.Values.Sum(pair => pair.Night), 2);
        decimal premiumExtra = premiums.Values.Sum(pair => Kopecks.Round(pair.Extra));

        // The planned shifts as the days show them, with the premium they will
        // add, and the wage still to come with them: the shares of the shifts
        // still ahead in the range, divided the way the earned shares are, so
        // what is earned and what is ahead never overlap and neither is below
        // zero, whatever slice of a running month is asked about.
        decimal plannedEarned = planned.Sum(entry => Kopecks.Round(entry.Pay))
            + days.Sum(day => PremiumRule.Of(day, locations, worked: false))
            + PeriodSalary.Ahead(days, around, today).Values.Sum(Kopecks.Round);

        decimal paid = Kopecks.Round(payouts.Sum(payout => payout.Amount));

        PlaceTotal[] places = PlaceTotals.Of(days, locations, around, today);

        // Summed from the per-place figures rather than recomputed: each place
        // taxes differently, and one blended rate would be a fiction. The
        // places are rounded line by line, so the headline is the sum of
        // what the places show — shifts, sales, tips, the period wage,
        // overtime and premiums, less tip-out and deductions — to the kopeck.
        decimal totalEarned = places.Sum(total => total.Earned);
        decimal tax = places.Sum(total => total.Tax);

        // The period wage is not attached to any one place, so it is taxed at
        // the rate of the place its shifts belong to; where that is unknown it
        // stays untaxed rather than guessed at.
        string[] currencies = places
            .Select(total => total.Currency)
            .Where(code => code.Length > 0)
            .Distinct()
            .Order()
            .ToArray();

        return new RangeEarnings(
            Math.Round(worked.Sum(entry => entry.PaidDuration.TotalHours), 2),
            Math.Round(planned.Sum(entry => entry.PaidDuration.TotalHours), 2),
            shiftsEarned,
            places.Sum(total => total.Sales),
            places.Sum(total => total.Tips),
            periodEarned,
            totalEarned,
            plannedEarned,
            days.Count(day => (day.Shifts ?? []).Any(entry => entry.Worked)),
            days.Count(day => (day.Shifts ?? []).Any(entry => !entry.Worked)),
            paid,
            // A recorded payout is the money that reached the hand, so it is
            // set against the take-home, as the payout schedule does; against
            // the gross every taxed period would look short by its tax.
            paid == 0m ? 0m : paid - (totalEarned - tax),
            places.Sum(total => total.TipOut),
            places.Sum(total => total.Deductions),
            tax,
            totalEarned - tax,
            places.Sum(total => total.Holiday),
            currencies,
            places,
            overtimeHours,
            overtimeExtra,
            nightHours,
            premiumExtra,
            revenueEarned,
            revenueCounted,
            guestsCounted,
            averageCheque,
            ZoneTips.Of(days),
            PartsByDay(days, around, locations, from, to, today));
    }

    /// <summary>Each day's part of the overtime and the period wages, from the same lines the places add up.</summary>
    /// <param name="days">The days of the range.</param>
    /// <param name="around">The days around it, wide enough for every week and month the range touches.</param>
    public static Dictionary<DateOnly, DayParts> PartsByDay(
        Day[] days, Day[] around, Dictionary<int, Location> locations, DateOnly from, DateOnly to, DateOnly today)
    {
        var overtime = OvertimeRule.ByDay(around, locations, from, to);
        var salary = PeriodSalary.ByDay(days, workedOnly: true, around, today);

        return overtime.Select(pair => (pair.Key.Date, Overtime: pair.Value.Extra, Salary: 0m))
            .Concat(salary.Select(pair => (pair.Key.Date, Overtime: 0m, Salary: pair.Value)))
            .GroupBy(part => part.Date)
            .ToDictionary(
                group => group.Key,
                group => new DayParts(group.Sum(part => part.Overtime), group.Sum(part => part.Salary)));
    }

    /// <summary>Each month of the range exactly as the calendar shows it asked for that month alone.</summary>
    /// <remarks>Overtime is a weekly threshold and a salary is shared over its whole month, so a month is not a slice of
    /// one long range: each is reckoned on its own, with the same days around it the calendar reads for it, by
    /// <see cref="For"/> itself. Nothing arrived is set against the months, so their Paid and Difference are nought.
    /// </remarks>
    /// <param name="around">The days of the range and 35 either side of it, as the calendar reads them.</param>
    public static IEnumerable<(DateOnly From, DateOnly To, RangeEarnings Earned)> MonthByMonth(
        Day[] around, Dictionary<int, Location> locations, DateOnly from, DateOnly to, DateOnly today)
    {
        for (DateOnly first = new(from.Year, from.Month, 1); first <= to; first = first.AddMonths(1))
        {
            DateOnly start = first < from ? from : first;
            DateOnly last = first.AddMonths(1).AddDays(-1);
            DateOnly end = last > to ? to : last;

            Day[] context = around
                .Where(day => day.Date >= start.AddDays(-35) && day.Date <= end.AddDays(35))
                .ToArray();
            Day[] month = context.Where(day => day.Date >= start && day.Date <= end).ToArray();

            yield return (start, end, For(month, context, locations, [], start, end, today));
        }
    }

    /// <summary>What the range came to, a month and a currency at a time: each month exactly as the calendar shows that
    /// month, its places put under the currency each is paid in.</summary>
    /// <remarks>The one "earned" every paper says: the income statement, the accountant's CSV, the tax card on the
    /// earned basis and the monthly letter. Shifts, premiums, overtime, sales, tips and the share of weekly and monthly
    /// wages, less tip-out and deductions — the same sum <see cref="For"/> makes, from the same places. Two places in
    /// two currencies are two lines; adding them is the reader's call, at a rate they can see. A month cut by the
    /// range is that part of the month, as the calendar would show it asked for that part.</remarks>
    /// <param name="days">The days of the range and the days around it, as far as <see cref="PeriodSalary.ContextOf"/>
    /// reaches: a monthly wage is shared over its whole month, overtime over its whole week.</param>
    /// <param name="locations">Every place of the account, archived ones too.</param>
    public static MonthEarnings[] ByMonth(
        Day[] days, Dictionary<int, Location> locations, DateOnly from, DateOnly to, DateOnly today)
    {
        string PlaceCurrency(int place)
            => CurrencyOf(locations.TryGetValue(place, out var rules) ? rules.Currency : null);

        List<MonthEarnings> lines = [];

        for (DateOnly first = new(from.Year, from.Month, 1); first <= to; first = first.AddMonths(1))
        {
            DateOnly start = first < from ? from : first;
            DateOnly last = first.AddMonths(1).AddDays(-1);
            DateOnly end = last > to ? to : last;

            Day[] month = days.Where(day => day.Date >= start && day.Date <= end).ToArray();

            // The same days around the month the calendar reads for it.
            Day[] around = days.Where(day => day.Date >= start.AddDays(-35) && day.Date <= end.AddDays(35)).ToArray();

            var places = PlaceTotals.Of(month, locations, around, today);

            var shifts = month
                .SelectMany(day => (day.Shifts ?? [])
                    .Where(entry => entry.Worked)
                    .Select(entry => (Day: day.Date, Currency: PlaceCurrency(entry.Shift?.LocationId ?? 0), Entry: entry)))
                .ToArray();

            lines.AddRange(places
                .GroupBy(place => PlaceCurrency(place.LocationId))
                .Select(currency =>
                {
                    var theirs = shifts.Where(shift => shift.Currency == currency.Key).ToArray();

                    return new MonthEarnings(
                        first.ToString("yyyy-MM"),
                        currency.Key,
                        theirs.Select(shift => shift.Day).Distinct().Count(),
                        Math.Round(theirs.Sum(shift => shift.Entry.PaidDuration.TotalHours), 1),
                        currency.Sum(place => place.Earned),
                        currency.Sum(place => place.Tips));
                })
                // A currency with nothing in it this month: no work, and no
                // money from tips left on a day of only planned shifts.
                .Where(line => line.Days > 0 || line.Earned != 0m));
        }

        return lines
            .OrderBy(line => line.Month, StringComparer.Ordinal)
            .ThenBy(line => line.Currency, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>A currency as the papers write it: the code, and the hryvnia for a place or a payment that has none.</summary>
    public static string CurrencyOf(string? code)
    {
        var upper = Currencies.Code(code);

        return upper.Length == 0 ? Currencies.Hryvnia : upper;
    }
}
