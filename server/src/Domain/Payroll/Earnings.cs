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
    ZoneTotal[] ByZone);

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

        decimal plannedEarned = planned.Sum(entry => Kopecks.Round(entry.Pay))
            + PeriodSalary.ByPlace(days, workedOnly: false, around, today).Values.Sum(Kopecks.Round)
            - periodEarned;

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
            ZoneTips.Of(days));
    }

    /// <summary>A day's tips and the pay of its worked shifts, and nothing else.</summary>
    /// <remarks>Per shift on purpose: a weekly or monthly wage earns nothing on any one day, so this is no one's income
    /// on its own. It is what tells one day from another, where a share of a salary would not.</remarks>
    public static decimal TipsAndShiftsOn(Day day)
        => (day.Tips ?? 0m)
            + (day.Shifts ?? []).Where(entry => entry.Worked).Sum(entry => entry.Pay);

    /// <summary>Tips, the pay of the worked shifts and the range's share of weekly and monthly wages: the monthly
    /// letter's "earned".</summary>
    /// <remarks>Narrower than <see cref="For"/>, the same way <see cref="EarnedByCurrency"/> is, and kept so for the same
    /// reason: it is how the letter has always counted.</remarks>
    /// <param name="around">The days the wages are shared over.</param>
    public static decimal TipsShiftsAndWages(Day[] range, Day[] around)
        => range.Sum(TipsAndShiftsOn)
            + PeriodSalary.Total(range, workedOnly: true, around);
}
