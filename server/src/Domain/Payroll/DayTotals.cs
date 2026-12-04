using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>One day's own figures, each made of the rounded lines the day shows.</summary>
// Every amount on a day is rounded to the kopeck line by line, and the day's
// totals are the sums of those rounded lines, so a day reads the same added
// up by hand as it does from the server.
//
// A day's earned is everything the day itself brought: its shifts, their
// night and holiday premium, sales and tips, less tip-out and deductions.
// Overtime and the weekly and monthly wage are not in it. Both belong to a
// period — a week's threshold, a month's salary — and a day saved on its own
// cannot know them; the calendar's list states each day's part of them beside
// earned, and the range's total is the days' earned plus those parts.
public sealed record DayTotals(
    decimal TipOut,
    decimal Deductions,
    bool BelowFloor,
    double Hours,
    decimal Earned,
    decimal Planned,
    /// <summary>The night and holiday premium of the worked shifts, already inside Earned.</summary>
    decimal Premium)
{
    public static DayTotals Of(Day day, Dictionary<int, Location> locations)
    {
        decimal tipOut = TipOutRule.For(day, locations);
        decimal deductions = DeductionRule.For(day, locations);

        DayShift[] shifts = (day.Shifts ?? []).ToArray();

        decimal salesPay = (day.Sales ?? []).Sum(entry => Kopecks.Round(entry.Earned));
        decimal workedPay = shifts.Where(entry => entry.Worked).Sum(entry => Kopecks.Round(entry.Pay));
        decimal plannedPay = shifts.Where(entry => !entry.Worked).Sum(entry => Kopecks.Round(entry.Pay));

        // The premium the night and holiday rules add, each place's to the
        // kopeck, the same lines the range adds up; and for the shifts still
        // planned, what they will add once worked.
        decimal premium = PremiumRule.Of(day, locations);
        decimal plannedPremium = PremiumRule.Of(day, locations, worked: false);

        return new DayTotals(
            tipOut,
            deductions,
            FloorRule.BelowFloor(day, locations),
            Math.Round(shifts.Where(entry => entry.Worked).Sum(entry => Math.Round(entry.PaidDuration.TotalHours, 2)), 2),
            workedPay + premium + salesPay + Kopecks.Round(day.Tips ?? 0m) - tipOut - deductions,
            plannedPay + plannedPremium,
            premium);
    }
}
