using System.Text.RegularExpressions;

using Xunit;

namespace Shifter.Tests;

/// <summary>The money rules live in Domain/Payroll, and nothing reaches for them through the calendar's service.</summary>
// Overtime, premiums, tip-out, deductions, period wages and the per-place
// aggregate used to be statics on DayHandler that other features called
// directly, and the aggregate returned the API's own DTO. A rule that lives
// inside one service and answers in its wire format is a rule every other
// feature either borrows from that service or writes again.
public class PayrollBoundaryTests
{
    private static string Root()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory);

        while (here is not null && !Directory.Exists(Path.Combine(here.FullName, "server")))
            here = here.Parent;

        Assert.NotNull(here);

        return here!.FullName;
    }

    [Fact]
    public void Nothing_outside_the_calendar_service_calls_it_statically()
    {
        var offenders = Directory
            .GetFiles(Path.Combine(Root(), "server", "src"), "*.cs", SearchOption.AllDirectories)
            .Where(file => Path.GetFileName(file) != "DayHandler.cs")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bDayHandler\s*\.\s*[A-Z]"))
            .Select(Path.GetFileName)
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void The_payroll_rules_know_nothing_of_the_database_or_the_wire()
    {
        var files = Directory.GetFiles(
            Path.Combine(Root(), "server", "src", "Domain", "Payroll"), "*.cs", SearchOption.AllDirectories);

        Assert.NotEmpty(files);

        var offenders = new List<string>();

        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            var name = Path.GetFileName(file);

            if (Regex.IsMatch(source, @"\bShifter\.(Application|Infrastructure)\b"))
                offenders.Add($"{name} reaches into Application or Infrastructure");

            if (Regex.IsMatch(source, @"\b(EntityFrameworkCore|DbContext|IQueryable)\b"))
                offenders.Add($"{name} touches the database");

            if (Regex.IsMatch(source, @"\b\w+Dto\b"))
                offenders.Add($"{name} speaks the API's wire format");
        }

        Assert.Empty(offenders);
    }
}
