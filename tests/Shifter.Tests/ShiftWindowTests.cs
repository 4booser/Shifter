using System.Globalization;
using System.Text.Json;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>When a shift opens and closes, against shared/time/shift-window.cases.json: the cases both clients run too, because the server closing a shift and a client watching it close have to agree to the minute.</summary>
public class ShiftWindowTests
{
    private const string Fixture = "shared/time/shift-window.cases.json";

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

    public static IEnumerable<object[]> Windows()
        => Cases.Value.GetProperty("windows").EnumerateArray()
            .Select(entry => new object[] { entry.GetProperty("name").GetString()! });

    private static JsonElement Case(string name)
        => Cases.Value.GetProperty("windows").EnumerateArray()
            .Single(entry => entry.GetProperty("name").GetString() == name);

    private static string? Text(JsonElement entry, string field)
        => entry.GetProperty(field).ValueKind == JsonValueKind.Null ? null : entry.GetProperty(field).GetString();

    private static TimeOnly? Time(JsonElement entry, string field)
        => Text(entry, field) is string text ? TimeOnly.ParseExact(text, "HH:mm", CultureInfo.InvariantCulture) : null;

    private static DateTime Wall(string text)
        => DateTime.ParseExact(text, "yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);

    private static DateTime Utc(string text)
        => DateTime.ParseExact(
            text,
            "yyyy-MM-ddTHH:mm'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    [Theory]
    [MemberData(nameof(Windows))]
    public void The_shared_cases_hold(string name)
    {
        JsonElement entry = Case(name);
        DateOnly date = DateOnly.ParseExact(entry.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(entry.GetProperty("zone").GetString()!);
        TimeOnly start = Time(entry, "start")!.Value;
        TimeOnly end = Time(entry, "end")!.Value;
        TimeOnly? actualStart = Time(entry, "actual_start");
        TimeOnly? actualEnd = Time(entry, "actual_end");

        ShiftWindow window = ShiftWindow.Of(date, start, end, actualStart, actualEnd);

        Assert.Equal(Wall(entry.GetProperty("opens").GetString()!), window.Opens);
        Assert.Equal(Wall(entry.GetProperty("closes").GetString()!), window.Closes);
        Assert.Equal(Utc(entry.GetProperty("opens_utc").GetString()!), AppClock.ToUtc(window.Opens, zone));
        Assert.Equal(Utc(entry.GetProperty("closes_utc").GetString()!), AppClock.ToUtc(window.Closes, zone));

        DateTime? late = ShiftWindow.StartedAfterPlan(date, start, end, actualStart, actualEnd);

        Assert.Equal(Text(entry, "started_after_plan") is string said ? Wall(said) : null, late);

        // Where a clock on a late start stops, the way ShiftCloser closes it:
        // the limit on from the start, in real hours, and its wall in the zone.
        if (late is DateTime from)
        {
            DateTime limit = AppClock.ToUtc(from, zone) + ShiftCloser.ForgottenAfter;

            Assert.Equal(Utc(entry.GetProperty("limit_utc").GetString()!), limit);
            Assert.Equal(Wall(entry.GetProperty("limit").GetString()!), TimeZoneInfo.ConvertTimeFromUtc(limit, zone));
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("limit_utc").ValueKind);
        }
    }

    [Fact]
    public void There_are_enough_cases_to_hold_three_copies_to()
        => Assert.True(Cases.Value.GetProperty("windows").GetArrayLength() >= 30);

    [Fact]
    public void The_forgotten_shift_limit_is_the_one_the_clients_hold()
        => Assert.Equal(Cases.Value.GetProperty("forgotten_after_hours").GetDouble(), ShiftCloser.ForgottenAfter.TotalHours);

    [Fact]
    public void A_placement_is_read_on_its_own_times_and_edges()
    {
        DateOnly monday = new(2026, 11, 2);
        DayShift entry = new()
        {
            StartTime = new TimeOnly(22, 0),
            EndTime = new TimeOnly(2, 0),
            ActualStart = new TimeOnly(0, 30),
        };

        Assert.Equal(
            ShiftWindow.Of(monday, new TimeOnly(22, 0), new TimeOnly(2, 0), new TimeOnly(0, 30)),
            ShiftWindow.Of(monday, entry));
    }
}
