namespace Shifter.Domain.Entities;

/// <summary>The one way money is rounded to the kopeck, everywhere it is rounded at all.</summary>
// Half a kopeck goes up, away from zero, the way a payroll and an accountant
// round it. Math.Round on its own rounds a decimal half to even, so 752.625
// came out as 752.62 against a payslip's 752.63, and the screen that holds the
// two side by side reported a kopeck that was never missing. Hours, shares and
// percentages are not money and keep their own rounding.
public static class Kopecks
{
    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    public static decimal? Round(decimal? amount) => amount is decimal value ? Round(value) : null;
}
