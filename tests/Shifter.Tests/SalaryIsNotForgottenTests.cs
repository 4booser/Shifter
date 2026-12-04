using System.Text.RegularExpressions;

using Xunit;

namespace Shifter.Tests;

/// <summary>A weekly or monthly wage earns nothing per shift — it belongs to the period — so <see…</summary>
public class SalaryIsNotForgottenTests
{
    private static string Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);

        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "server")))
            here = here.Parent;

        Assert.NotNull(here);

        return here!.FullName;
    }

    /// <summary>Files that sum shift pay and are known to handle the period wage separately, each read before being listed.</summary>
    private static readonly Dictionary<string, string> Handled = new()
    {
        // The monthly letter's figures, moved out of the letter as they were.
        ["Earnings.cs"] = "TipsAndShiftsOn is per-shift on purpose; TipsShiftsAndWages adds PeriodSalary.Total",
        ["TaxService.cs"] = "its earned basis is EarnedByCurrency, read over the days ContextOf names",
        ["ReconciliationService.cs"] = "reconciles against the handler's own figures",
        // Not a figure anybody is shown as their income: it is one line of a
        // per-day change log, and a day's share of a monthly wage is not a
        // per-day fact — it moves every time another day in the month is
        // worked. Whether the log should carry a share at all is a separate
        // question from this one, and it predates this guard.
        ["DayAuditWriter.cs"] = "a per-day change log, not an income figure",
        // A draft prices what taking extra shifts would ADD. Extra days on a
        // weekly or monthly wage add nothing — the wage is fixed — so a
        // ghost's per-shift pay of zero is the honest answer here, not the
        // bug this guard exists to catch. Hourly and daily ghosts carry
        // their price in Pay, and overtime is added separately.
        ["DraftPricer.cs"] = "extra days on a fixed wage genuinely add nothing",
        // The months table is EarnedByCurrency, which adds each place's share
        // from PeriodSalary.ByPlace per month, the same rule as the tax figure.
        ["PapersService.cs"] = "its months are EarnedByCurrency, same rule as tax",
        // Each chapter adds its place's share from PeriodSalary.ByPlace; the
        // per-placement sum deliberately zeroes period-salary entries so the
        // wage arrives exactly once.
        ["ChronicleService.cs"] = "adds PeriodSalary.ByPlace per chapter",
        // «Где мой час дороже» compares hourly rates and nothing else: the
        // query filters SalaryPeriod == Hour before the sum, so a weekly or
        // monthly wage is out of scope by design, not forgotten — a salary
        // has no per-hour market band to sit next to.
        ["CityCompareService.cs"] = "hourly-only by an explicit filter before the sum",
    };

    [Fact]
    public void Nothing_calls_a_sum_of_shift_pay_somebody_income()
    {
        var offenders = new List<string>();

        foreach (var file in Directory.GetFiles(
            Path.Combine(Root(), "server", "src"), "*.cs", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);

            if (Handled.ContainsKey(name)) continue;

            var source = File.ReadAllText(file);

            // Sum(entry => entry.Pay) and its close relatives, in any spelling
            // of the lambda's parameter.
            if (Regex.IsMatch(source, @"Sum\(\s*\w+\s*=>\s*\w+\.Pay\b"))
                offenders.Add($"{name} sums DayShift.Pay without adding the period wage");
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_rule_still_lives_where_this_test_says_it_does()
    {
        // A guard whose escape list points at a file that no longer contains
        // the rule is a guard that has quietly stopped guarding.
        var rule = File.ReadAllText(Path.Combine(
            Root(), "server", "src", "Domain", "Payroll", "PeriodSalary.cs"));

        Assert.Contains("public static decimal Total(", rule);

        // Earnings.cs is listed because its letter figure adds the period
        // wage beside the shift pay; if it stops doing so, the listing lies.
        var earnings = File.ReadAllText(Path.Combine(
            Root(), "server", "src", "Domain", "Payroll", "Earnings.cs"));

        Assert.Contains("PeriodSalary.Total(", earnings);
    }
}
