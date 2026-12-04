using Shifter.Domain.Entities;

namespace Shifter.Domain.Payroll;

/// <summary>One day's own figures, each made of the rounded lines the day shows.</summary>
// Every amount on a day is rounded to the kopeck line by line, and the day's
// totals are the sums of those rounded lines, so a day reads the same added
// up by hand as it does from the server.
public sealed record DayTotals(
    decimal TipOut,
    decimal Deductions,
    bool BelowFloor,
    double Hours,
    decimal Earned,
    decimal Planned)
{
    public static DayTotals Of(Day day, Dictionary<int, Location> locations)
    {
        decimal tipOut = TipOutRule.For(day, locations);
        decimal deductions = DeductionRule.For(day, locations);

        DayShift[] shifts = (day.Shifts ?? []).ToArray();

        decimal salesPay = (day.Sales ?? []).Sum(entry => Kopecks.Round(entry.Earned));
        decimal workedPay = shifts.Where(entry => entry.Worked).Sum(entry => Kopecks.Round(entry.Pay));
        decimal plannedPay = shifts.Where(entry => !entry.Worked).Sum(entry => Kopecks.Round(entry.Pay));

        return new DayTotals(
            tipOut,
            deductions,
            FloorRule.BelowFloor(day, locations),
            Math.Round(shifts.Where(entry => entry.Worked).Sum(entry => Math.Round(entry.PaidDuration.TotalHours, 2)), 2),
            workedPay + salesPay + Kopecks.Round(day.Tips ?? 0m) - tipOut - deductions,
            plannedPay);
    }
}
