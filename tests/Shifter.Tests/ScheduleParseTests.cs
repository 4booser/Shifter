using Shifter.Application.Features.Import;

using Xunit;

namespace Shifter.Tests;

public class ScheduleParseTests
{
    /// <summary>The month the person asked the photo to be read for.</summary>
    private static ParsedShiftDto[] Read(string text) => ScheduleParse.FromModelText(text, 2026, 3);

    [Fact]
    public void ReadsCleanJson()
    {
        var rows = Read(
            """{"days":[{"date":"2026-03-02","name":"Будний","start":"11:00","end":"22:00"}]}""");

        Assert.Single(rows);
        Assert.Equal("2026-03-02", rows[0].Date);
        Assert.Equal("11:00", rows[0].Start);
        Assert.False(rows[0].Outside);
    }

    [Fact]
    public void DigsJsonOutOfProseAndFences()
    {
        var rows = Read(
            "Here is the schedule you asked for:\n```json\n" +
            """{"days":[{"date":"2026-03-02","name":"Д","start":"09:00","end":"18:00"}]}""" +
            "\n```\nLet me know if you need anything else!");

        Assert.Single(rows);
    }

    [Fact]
    public void DropsRowsWithBrokenDatesAndKeepsBrokenHoursAsUnknown()
    {
        var rows = Read(
            """
            {"days":[
              {"date":"2026-03-02","name":"ok","start":"11:00","end":"22:00"},
              {"date":"march 3rd","name":"bad date","start":"11:00","end":"22:00"},
              {"date":"2026-03-04","name":"bad time","start":"25:99","end":"22:00"},
              {"date":"2026-03-06","name":"","start":"25:99","end":"22:00"}
            ]}
            """);

        // A date that does not read cannot be placed; hours that do not read
        // leave a day with a name on it, and the person says which shift it
        // is. With neither hours nor a name there is nothing to recognise.
        Assert.Equal(["2026-03-02", "2026-03-04"], rows.Select(row => row.Date));
        Assert.Null(rows[1].Start);
        Assert.Null(rows[1].End);
    }

    [Fact]
    public void ACodeWithoutHoursIsKeptWithItsNameAndNoHours()
    {
        // A sheet of Д and Н with no legend: the prompt asks for 00:00 for
        // both, or null, and either used to be thrown away as a zero span,
        // so a rota in codes came back empty after costing a reading.
        var rows = Read(
            """
            {"days":[
              {"date":"2026-03-02","name":"Д","start":"00:00","end":"00:00"},
              {"date":"2026-03-03","name":"Н","start":null,"end":null},
              {"date":"2026-03-04","name":"Д"},
              {"date":"2026-03-05","name":"zero span","start":"11:00","end":"11:00"},
              {"date":"2026-03-06","name":"Ночь","start":"00:00","end":"08:00"}
            ]}
            """);

        Assert.Equal(5, rows.Length);
        Assert.All(rows.Take(4), row => Assert.Null(row.Start));
        Assert.All(rows.Take(4), row => Assert.Null(row.End));
        Assert.Equal(["Д", "Н", "Д", "zero span"], rows.Take(4).Select(row => row.Name));

        // Midnight is an hour like any other where the two edges differ.
        Assert.Equal(("00:00", "08:00"), (rows[4].Start, rows[4].End));
    }

    [Fact]
    public void ADateOutsideTheMonthIsDroppedOrMarkedAtTheEdges()
    {
        var rows = Read(
            """
            {"days":[
              {"date":"2025-03-05","name":"a","start":"11:00","end":"22:00"},
              {"date":"2027-03-05","name":"b","start":"11:00","end":"22:00"},
              {"date":"2026-04-20","name":"c","start":"11:00","end":"22:00"},
              {"date":"2026-02-23","name":"d","start":"11:00","end":"22:00"},
              {"date":"2026-02-22","name":"e","start":"11:00","end":"22:00"},
              {"date":"2026-03-15","name":"f","start":"11:00","end":"22:00"},
              {"date":"2026-04-06","name":"g","start":"11:00","end":"22:00"},
              {"date":"2026-04-07","name":"h","start":"11:00","end":"22:00"}
            ]}
            """);

        // A year or a month misread is not offered at all; the week the sheet
        // shows on either side of March is, marked as not March.
        Assert.Equal(["d", "f", "g"], rows.Select(row => row.Name));
        Assert.Equal([true, false, true], rows.Select(row => row.Outside));
    }

    [Fact]
    public void OneRowPerDateAndSortedByDate()
    {
        var rows = Read(
            """
            {"days":[
              {"date":"2026-03-09","name":"b","start":"11:00","end":"22:00"},
              {"date":"2026-03-02","name":"a","start":"11:00","end":"22:00"},
              {"date":"2026-03-02","name":"duplicate","start":"12:00","end":"20:00"}
            ]}
            """);

        Assert.Equal(2, rows.Length);
        Assert.Equal("2026-03-02", rows[0].Date);
        Assert.Equal("a", rows[0].Name);
    }

    [Fact]
    public void GarbageComesBackEmptyRatherThanThrowing()
    {
        Assert.Empty(Read("I could not find that employee."));
        Assert.Empty(Read("{not json at all"));
        Assert.Empty(Read(""));
    }

    [Fact]
    public void ThePromptAsksForNoHoursRatherThanAGuess()
    {
        var prompt = ScheduleParse.Prompt("Олена", 2026, 3);

        Assert.Contains("use null for both start", prompt);
        Assert.DoesNotContain("\"00:00\" for both", prompt);
        Assert.Contains("2026-03", prompt);
    }
}
