using System.Globalization;
using System.Text.Json;

using Shifter.Application.Features.Brief;

using Xunit;

namespace Shifter.Tests;

/// <summary>The month's forecast against the cases the web runs too, so the day's summary and the tile beside it cannot drift apart again.</summary>
public class MonthForecastSharedCasesTests
{
    private const string Fixture = "shared/forecast/forecast.cases.json";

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

    public static TheoryData<string> Names()
    {
        var names = new TheoryData<string>();

        foreach (var entry in Cases.Value.GetProperty("cases").EnumerateArray())
            names.Add(entry.GetProperty("name").GetString()!);

        return names;
    }

    private static DateOnly Date(JsonElement element)
        => DateOnly.ParseExact(element.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [MemberData(nameof(Names))]
    public void TheServerProjectsTheMonthAsTheWebDoes(string name)
    {
        var entry = Cases.Value.GetProperty("cases").EnumerateArray()
            .Single(item => item.GetProperty("name").GetString() == name);

        var days = entry.GetProperty("days").EnumerateArray()
            .Select(day => new ForecastDay(
                Date(day.GetProperty("date")),
                day.GetProperty("earned").GetDecimal(),
                day.GetProperty("planned").GetDecimal()))
            .ToArray();

        var away = entry.TryGetProperty("away", out var list)
            ? list.EnumerateArray().Select(Date).ToHashSet()
            : [];

        var outside = entry.GetProperty("outside");
        var expected = entry.GetProperty("expected");

        var result = MonthForecast.Project(
            days,
            Date(entry.GetProperty("from")),
            Date(entry.GetProperty("to")),
            Date(entry.GetProperty("today")),
            away,
            outside.GetProperty("earned").GetDecimal(),
            outside.GetProperty("planned").GetDecimal());

        Assert.Equal(expected.GetProperty("elapsed").GetInt32(), result.Elapsed);
        Assert.Equal(expected.GetProperty("remaining").GetInt32(), result.Remaining);
        Assert.Equal(expected.GetProperty("earned_so_far").GetDecimal(), result.EarnedSoFar);
        Assert.Equal(expected.GetProperty("planned_ahead").GetDecimal(), result.PlannedAhead);
        Assert.Equal((double)expected.GetProperty("projected").GetDecimal(), (double)result.Projected, 0.01);
        Assert.Equal(expected.GetProperty("rounded").GetDecimal(), result.Rounded);
    }
}
