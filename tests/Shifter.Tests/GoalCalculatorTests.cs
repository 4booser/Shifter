using System.Globalization;
using System.Text.Json;

using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

public class GoalCalculatorTests
{
    private static Goal Standing(GoalPeriod period, decimal amount)
        => new Goal { Id = 1, UserId = Build.UserId, Period = period, Amount = amount };

    private static Goal Specific(GoalPeriod period, decimal amount, string anchor)
        => new Goal
        {
            Id = 2,
            UserId = Build.UserId,
            Period = period,
            Amount = amount,
            Anchor = DateOnly.Parse(anchor),
        };

    [Fact]
    public void AMonthRunsFromTheFirstToTheLast()
    {
        var (from, to) = GoalCalculator.PeriodFor(GoalPeriod.Month, new DateOnly(2026, 2, 17));

        Assert.Equal(new DateOnly(2026, 2, 1), from);
        Assert.Equal(new DateOnly(2026, 2, 28), to);
    }

    [Fact]
    public void AWeekStartsOnMonday()
    {
        // 2026-08-22 is a Saturday.
        var (from, to) = GoalCalculator.PeriodFor(GoalPeriod.Week, new DateOnly(2026, 8, 22));

        Assert.Equal(new DateOnly(2026, 8, 17), from);
        Assert.Equal(new DateOnly(2026, 8, 23), to);
    }

    [Fact]
    public void AStandingGoalGovernsEveryPeriod()
    {
        Goal[] goals = [Standing(GoalPeriod.Month, 30_000)];

        Assert.Equal(30_000, GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 3, 9))?.Amount);
        Assert.Equal(30_000, GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 11, 30))?.Amount);
    }

    [Fact]
    public void OneMonthsOwnGoalBeatsTheStandingOne()
    {
        // The whole reason for writing down "45 000 this December" is that it
        // should win over "30 000 a month".
        Goal[] goals = [Standing(GoalPeriod.Month, 30_000), Specific(GoalPeriod.Month, 45_000, "2026-12-01")];

        Assert.Equal(45_000, GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 12, 20))?.Amount);
        Assert.Equal(30_000, GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 11, 20))?.Amount);
    }

    [Fact]
    public void AnyDateInsideThePeriodNamesIt()
    {
        // The client may send the first of the month or the day on screen.
        Goal[] goals = [Specific(GoalPeriod.Month, 45_000, "2026-12-24")];

        Assert.Equal(45_000, GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 12, 1))?.Amount);
    }

    [Fact]
    public void GoalsOfAnotherPeriodAreNotConsulted()
    {
        Goal[] goals = [Standing(GoalPeriod.Day, 2_000)];

        Assert.Null(GoalCalculator.ResolveFor(goals, GoalPeriod.Month, new DateOnly(2026, 3, 9)));
    }

    [Fact]
    public void ADailyGoalOverAMonthIsThatManyDays()
        => Assert.Equal(60_000, GoalCalculator.TargetOver(
            [Standing(GoalPeriod.Day, 2_000)], GoalPeriod.Day, new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30))?.Target);

    [Fact]
    public void APartialMonthHasNoComparableTarget()
    {
        // Half a month is not half a monthly target in any sense a reader would
        // accept, so there is no figure rather than a prorated fiction.
        Assert.Null(GoalCalculator.TargetOver(
            [Standing(GoalPeriod.Month, 30_000)], GoalPeriod.Month, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 20)));

        Assert.Null(GoalCalculator.TargetOver(
            [Standing(GoalPeriod.Week, 8_000)], GoalPeriod.Week, new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 4)));
    }

    // ==== The cases the web and the phone run too ====

    private const string Fixture = "shared/goals/goal-target.cases.json";

    private static readonly Lazy<JsonElement> Cases = new(() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), Fixture))).RootElement.Clone());

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    public static IEnumerable<object[]> SharedCases()
        => Cases.Value.GetProperty("cases").EnumerateArray()
            .Select(entry => new object[] { entry.GetProperty("name").GetString()! });

    private static DateOnly Day(JsonElement element)
        => DateOnly.ParseExact(element.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static GoalPeriod PeriodOf(string name) => name switch
    {
        "day" => GoalPeriod.Day,
        "week" => GoalPeriod.Week,
        "month" => GoalPeriod.Month,
        _ => GoalPeriod.Year,
    };

    [Theory]
    [MemberData(nameof(SharedCases))]
    public void TheSharedCasesHold(string name)
    {
        JsonElement entry = Cases.Value.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name);

        Goal[] goals = entry.GetProperty("goals").EnumerateArray()
            .Select((goal, index) => new Goal
            {
                Id = index + 1,
                Period = PeriodOf(goal.GetProperty("period").GetString()!),
                Amount = goal.GetProperty("amount").GetDecimal(),
                Anchor = goal.GetProperty("anchor").ValueKind == JsonValueKind.Null ? null : Day(goal.GetProperty("anchor")),
            })
            .ToArray();

        DateOnly from = Day(entry.GetProperty("from"));
        DateOnly to = Day(entry.GetProperty("to"));
        JsonElement active = entry.GetProperty("active");
        GoalTarget? found = GoalCalculator.ActiveOver(goals, from, to);

        if (active.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(found);
        }
        else
        {
            Assert.NotNull(found);
            Assert.Equal(PeriodOf(active.GetProperty("period").GetString()!), found!.Period);
            Assert.Equal(active.GetProperty("target").GetDecimal(), found.Target);

            JsonElement goal = active.GetProperty("goal");

            Assert.Equal(goal.ValueKind == JsonValueKind.Null ? null : goals[goal.GetInt32()], found.Goal);
        }

        foreach (JsonProperty target in entry.GetProperty("targets").EnumerateObject())
        {
            decimal? expected = target.Value.ValueKind == JsonValueKind.Null ? null : target.Value.GetDecimal();

            Assert.Equal(expected, GoalCalculator.TargetOver(goals, PeriodOf(target.Name), from, to)?.Target);
        }
    }

    [Fact]
    public void ThereAreEnoughSharedCases()
        => Assert.True(Cases.Value.GetProperty("cases").GetArrayLength() >= 15);
}
