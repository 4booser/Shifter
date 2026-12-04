using System.Text.RegularExpressions;

using Xunit;

namespace Shifter.Tests;

/// <summary>What work came to is counted by one rule, in Domain/Payroll, and every surface that states it asks that
/// rule rather than adding shift pay up for itself.</summary>
// The calendar, the income statement, the accountant's CSV, the tax card, the
// monthly letter and the chronicle each used to have a formula of their own:
// tips plus shift pay plus the period wage here, shift pay and the wage there,
// none of them with the night premium, overtime or sales, none of them less
// tip-out or deductions. They told one person four different figures for one
// month. A sum of DayShift.Pay outside the rules, or a payroll rule called to
// make a figure of one's own, is how that starts again.
public class EarnedHasOneRuleTests
{
    private static string Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);

        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "server")))
            here = here.Parent;

        Assert.NotNull(here);

        return here!.FullName;
    }

    /// <summary>Files outside Domain/Payroll that add shift pay up or call the rules piecemeal, each read before being
    /// listed, and none of them a figure somebody is told is their income.</summary>
    private static readonly Dictionary<string, string> NotIncome = new()
    {
        // One line of a per-day change log, not an income figure. A day's
        // share of a monthly wage moves every time another day in the month
        // is worked, which is no fact for a log.
        ["DayAuditWriter.cs"] = "a per-day change log, not an income figure",
        // A draft prices what taking extra shifts would add, and extra days on
        // a fixed wage add nothing but overtime, which it asks the rule for.
        ["DraftPricer.cs"] = "prices what extra shifts would add, overtime by the rule",
        // «Где мой час дороже» compares hourly rates, filtered to hourly
        // shifts before the sum: a salary has no market band to sit next to.
        ["CityCompareService.cs"] = "an hourly rate, hourly shifts only",
        // A row per shift whose month, place by place, is made to add up to
        // the calendar's own place totals (LocationTotals), checked by the
        // money golden test.
        ["TakeoutService.cs"] = "shift rows reconciled to LocationTotals month by month",
        // The CV's hourly rate for an employer to read: what the shifts paid
        // an hour, not what the person took home.
        ["WorkHistory.cs"] = "the rate the shifts paid, for a CV",
    };

    /// <summary>The surfaces that state "earned", and the rule each one must ask.</summary>
    private static readonly Dictionary<string, string> Surfaces = new()
    {
        ["PapersService.cs"] = "Earnings.ByMonth(",
        ["TaxService.cs"] = "Earnings.ByMonth(",
        ["MonthlyLetterService.cs"] = "Earnings.ByMonth(",
        ["ChronicleService.cs"] = "PlaceTotals.Of(",
    };

    private static IEnumerable<(string Name, string Source)> Outside()
        => Directory.GetFiles(Path.Combine(Root(), "server", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains(Path.Combine("Domain", "Payroll")))
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file)));

    [Fact]
    public void Nothing_outside_the_rules_adds_shift_pay_up_or_prices_a_range_of_its_own()
    {
        var offenders = new List<string>();

        foreach (var (name, source) in Outside())
        {
            if (NotIncome.ContainsKey(name)) continue;

            // Sum(entry => entry.Pay), Sum(pair => pair.Entry.Pay) and any
            // other spelling of adding shift pay up.
            if (Regex.IsMatch(source, @"\bSum\(\s*\w+\s*=>[^;)]*?\.Pay\b"))
                offenders.Add($"{name} adds DayShift.Pay up for itself");

            // The pieces of earned called one by one are a formula of one's
            // own in the making; the range is asked of Earnings or PlaceTotals.
            if (Regex.IsMatch(source, @"\b(PremiumRule|OvertimeRule)\s*\.|\bPeriodSalary\s*\.\s*(ByPlace|ByDay|Total)\b"))
                offenders.Add($"{name} calls a payroll rule piecemeal");
        }

        Assert.Empty(offenders);
    }

    [Fact]
    public void Every_surface_that_states_earned_asks_the_one_rule()
    {
        foreach (var (name, call) in Surfaces)
        {
            Assert.DoesNotContain(name, NotIncome.Keys);

            var source = Outside().Single(file => file.Name == name).Source;

            Assert.Contains(call, source);
        }
    }

    [Fact]
    public void The_listed_files_still_exist()
    {
        // A list that names a file which has gone is a list nobody reads.
        var names = Outside().Select(file => file.Name).ToHashSet();

        Assert.All(NotIncome.Keys.Concat(Surfaces.Keys), name => Assert.Contains(name, names));
    }
}
