using System.Text.Json.Nodes;

using Shifter.Application.Features.Records;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>The file a person's records are restored from: read whole, held to the app's rules, refused with every reason before anything is written.</summary>
public class RecordsFileTests
{
    /// <summary>Made up from start to end: a place, two templates, a position and three days.</summary>
    private const string Sample = """
        {
          "version": 1,
          "places":    [{"key": "p1", "name": "  Sample Place ", "currency": "uah", "colour": "#5b3a6b"},
                        {"key": "p2", "name": "Other Place", "currency": ""}],
          "templates": [{"key": "t1", "name": "Weekday", "place": "p1", "start": "11:00", "end": "22:00",
                         "pay": {"period": "day", "amount": 1000}},
                        {"key": "t2", "name": "Night", "place": "p2", "start": "22:00", "end": "06:00",
                         "pay": {"period": "hour", "amount": 150.5}}],
          "sales":     [{"key": "s1", "name": "Item", "price": 41.25, "percentage": 100},
                        {"key": "s2", "name": "Other item", "price": 10}],
          "days":      [{"date": "2026-08-01", "shifts": [{"template": "t1", "worked": true}],
                         "tips": 12.345, "note": "  a note  ", "sales": [{"item": "s1", "quantity": 19}, {"item": "s2", "quantity": 0}]},
                        {"date": "2026-08-02", "shifts": [{"template": "t2", "worked": false}]},
                        {"date": "2026-08-03", "shifts": [], "tips": 5, "note": "   "}]
        }
        """;

    private static JsonObject Doc() => JsonNode.Parse(Sample)!.AsObject();

    private static IReadOnlyList<string> Problems(string text)
        => Assert.Throws<RecordsFileException>(() => RecordsFile.Read(text)).Problems;

    private static IReadOnlyList<string> Problems(JsonObject doc) => Problems(doc.ToJsonString());

    [Fact]
    public void A_file_in_the_format_reads_into_its_records()
    {
        RecordsFile file = RecordsFile.Read(Sample);

        PlaceRecord place = Assert.Single(file.Places, place => place.Key == "p1");

        // Trimmed as the place form trims, coded as it codes.
        Assert.Equal("Sample Place", place.Name);
        Assert.Equal("UAH", place.Currency);
        Assert.Equal("#5B3A6B", place.Colour);
        Assert.Null(file.Places[1].Colour);
        Assert.Equal("", file.Places[1].Currency);

        TemplateRecord weekday = file.Templates[0];

        Assert.Equal((new TimeOnly(11, 0), new TimeOnly(22, 0)), (weekday.Start, weekday.End));
        Assert.Equal(SalaryPeriod.Day, weekday.Period);
        Assert.Equal(1000m, weekday.Amount);
        Assert.Equal(SalaryPeriod.Hour, file.Templates[1].Period);

        Assert.Equal(100m, file.Sales[0].Percentage);
        Assert.Null(file.Sales[1].Percentage);

        DayRecord first = file.Days[0];

        Assert.Equal(new DateOnly(2026, 8, 1), first.Date);
        Assert.Equal([new ShiftRecord("t1", true)], first.Shifts);
        // To the kopeck, as a save of the day keeps it.
        Assert.Equal(12.35m, first.Tips);
        Assert.Equal("a note", first.Note);
        // Nothing sold is not a line, as in the day panel.
        Assert.Equal([new DaySaleRecord("s1", 19)], first.Sales);

        Assert.Null(file.Days[1].Tips);
        Assert.Empty(file.Days[1].Sales);
        Assert.Null(file.Days[2].Note);
    }

    [Fact]
    public void A_shift_past_midnight_is_a_shift_as_it_is_everywhere_in_the_app()
    {
        TemplateRecord night = RecordsFile.Read(Sample).Templates[1];

        Assert.True(night.End < night.Start);
    }

    [Fact]
    public void Sections_may_be_left_out()
    {
        RecordsFile file = RecordsFile.Read("""{"version": 1}""");

        Assert.Empty(file.Places);
        Assert.Empty(file.Days);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    [InlineData("{\"version\": 1,}")]
    [InlineData("{\"version\": 1 /* a comment */}")]
    [InlineData("[1, 2]")]
    [InlineData("not json at all")]
    public void What_is_not_a_records_file_is_refused(string text)
    {
        Assert.NotEmpty(Problems(text));
    }

    [Fact]
    public void Another_version_is_refused()
    {
        JsonObject doc = Doc();
        doc["version"] = 2;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("version:"));
    }

    [Fact]
    public void A_missing_version_is_refused()
    {
        JsonObject doc = Doc();
        doc.Remove("version");

        Assert.Contains("version", Assert.Single(Problems(doc)));
    }

    [Theory]
    [InlineData("$")]
    [InlineData("places")]
    [InlineData("templates")]
    [InlineData("templates.pay")]
    [InlineData("sales")]
    [InlineData("days")]
    [InlineData("days.shifts")]
    [InlineData("days.sales")]
    public void A_key_the_format_does_not_have_is_refused_wherever_it_is(string where)
    {
        JsonObject doc = Doc();

        JsonObject target = where switch
        {
            "$" => doc,
            "templates.pay" => doc["templates"]![0]!["pay"]!.AsObject(),
            "days.shifts" => doc["days"]![0]!["shifts"]![0]!.AsObject(),
            "days.sales" => doc["days"]![0]!["sales"]![0]!.AsObject(),
            _ => doc[where]![0]!.AsObject(),
        };

        // A day's colour, say: a reader that dropped it quietly would lose it.
        target["colour2"] = "#000000";

        string problem = Assert.Single(Problems(doc));

        Assert.Contains("colour2", problem);
        Assert.Contains("not part of the format", problem);
    }

    [Fact]
    public void A_key_given_twice_is_refused()
    {
        string twice = Sample.Replace("\"version\": 1,", "\"version\": 1, \"version\": 1,");

        Assert.NotEmpty(Problems(twice));
    }

    [Theory]
    [InlineData("2026-8-1")]
    [InlineData("01.08.2026")]
    [InlineData("2026-02-30")]
    [InlineData("2026-08-01T00:00:00")]
    [InlineData("")]
    public void A_date_not_written_as_iso_is_refused(string date)
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["date"] = date;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[0].date:"));
    }

    [Fact]
    public void A_date_given_twice_is_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![1]!["date"] = "2026-08-01";

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[1].date:"));
    }

    [Theory]
    [InlineData("11:00", "11:00")]
    [InlineData("25:00", "22:00")]
    [InlineData("11", "22:00")]
    [InlineData("11:00", "10.00")]
    public void Hours_the_template_form_would_refuse_are_refused(string start, string end)
    {
        JsonObject doc = Doc();
        doc["templates"]![0]!["start"] = start;
        doc["templates"]![0]!["end"] = end;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("templates[0]:"));
    }

    [Theory]
    [InlineData("hourly")]
    [InlineData("Day")]
    [InlineData("")]
    public void A_pay_period_that_is_not_one_of_the_four_is_refused(string period)
    {
        JsonObject doc = Doc();
        doc["templates"]![0]!["pay"]!["period"] = period;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("templates[0].pay.period:"));
    }

    [Fact]
    public void A_negative_rate_is_refused()
    {
        JsonObject doc = Doc();
        doc["templates"]![0]!["pay"]!["amount"] = -1;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("templates[0]:"));
    }

    [Fact]
    public void A_template_name_the_form_would_not_keep_is_refused()
    {
        JsonObject doc = Doc();
        doc["templates"]![0]!["name"] = new string('x', 41);

        Assert.Contains(Problems(doc), problem => problem.StartsWith("templates[0]:"));
    }

    [Fact]
    public void A_key_that_names_nothing_in_the_file_is_refused()
    {
        JsonObject doc = Doc();
        doc["templates"]![0]!["place"] = "p9";
        doc["days"]![1]!["shifts"]![0]!["template"] = "t9";
        doc["days"]![0]!["sales"]![0]!["item"] = "s9";

        IReadOnlyList<string> problems = Problems(doc);

        Assert.Contains(problems, problem => problem.StartsWith("templates[0].place:"));
        Assert.Contains(problems, problem => problem.StartsWith("days[1].shifts[0].template:"));
        Assert.Contains(problems, problem => problem.StartsWith("days[0].sales[0].item:"));
    }

    [Fact]
    public void Every_problem_is_said_at_once()
    {
        JsonObject doc = Doc();
        doc["version"] = 3;
        doc["days"]![0]!["date"] = "yesterday";
        doc["days"]![2]!["tips"] = -5;

        Assert.Equal(3, Problems(doc).Count);
    }

    [Fact]
    public void A_key_used_twice_in_a_section_is_refused()
    {
        JsonObject doc = Doc();
        doc["places"]![1]!["key"] = "p1";

        Assert.Contains(Problems(doc), problem => problem.StartsWith("places[1].key:"));
    }

    [Fact]
    public void Two_places_of_one_name_are_refused_since_they_would_be_one_place()
    {
        JsonObject doc = Doc();
        doc["places"]![1]!["name"] = "SAMPLE PLACE";

        Assert.Contains(Problems(doc), problem => problem.StartsWith("places[1].name:"));
    }

    [Theory]
    [InlineData("US")]
    [InlineData("XYZ")]
    [InlineData("hryvnia")]
    public void A_currency_that_is_not_one_is_refused(string currency)
    {
        JsonObject doc = Doc();
        doc["places"]![0]!["currency"] = currency;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("places[0].currency:"));
    }

    [Fact]
    public void A_colour_that_is_not_hex_is_refused()
    {
        JsonObject doc = Doc();
        doc["places"]![0]!["colour"] = "purple";

        Assert.Contains(Problems(doc), problem => problem.StartsWith("places[0].colour:"));
    }

    [Fact]
    public void A_template_twice_on_one_day_is_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["shifts"]!.AsArray().Add(new JsonObject { ["template"] = "t1", ["worked"] = false });

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[0].shifts[1].template:"));
    }

    [Fact]
    public void Tips_the_day_panel_would_refuse_are_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["tips"] = -1;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[0]:"));
    }

    [Fact]
    public void A_note_longer_than_a_day_keeps_is_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["note"] = new string('n', 501);

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[0]:"));
    }

    [Theory]
    [InlineData("price", -1)]
    [InlineData("percentage", 101)]
    [InlineData("percentage", -1)]
    public void A_position_the_catalogue_would_refuse_is_refused(string field, int value)
    {
        JsonObject doc = Doc();
        doc["sales"]![0]![field] = value;

        Assert.Contains(Problems(doc), problem => problem.StartsWith($"sales[0].{field}:"));
    }

    [Fact]
    public void A_negative_quantity_is_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["sales"]![0]!["quantity"] = -3;

        Assert.Contains(Problems(doc), problem => problem.StartsWith("days[0].sales[0].quantity:"));
    }

    [Fact]
    public void A_required_value_left_out_or_null_is_refused()
    {
        JsonObject missing = Doc();
        missing["days"]![0]!.AsObject().Remove("shifts");

        JsonObject nulled = Doc();
        nulled["places"]![0]!["name"] = null;

        Assert.Contains("days[0]", Assert.Single(Problems(missing)));
        Assert.Contains("places[0]", Assert.Single(Problems(nulled)));
    }

    [Fact]
    public void A_number_written_as_text_is_refused()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["tips"] = "12";

        Assert.Single(Problems(doc));
    }
    [Fact]
    public void A_missing_key_is_named()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!.AsObject().Remove("shifts");

        Assert.Equal("$.days[0]: a required key is missing: 'shifts'.", Assert.Single(Problems(doc)));
    }

    [Fact]
    public void Text_where_a_number_belongs_is_said_as_such_rather_than_as_null()
    {
        JsonObject doc = Doc();
        doc["days"]![0]!["tips"] = "12";

        Assert.Contains("wrong kind", Assert.Single(Problems(doc)));
    }

    [Fact]
    public void Two_templates_of_one_name_at_one_place_are_refused_in_any_case()
    {
        JsonObject doc = Doc();
        doc["templates"]![1]!["place"] = "p1";
        doc["templates"]![1]!["name"] = "WEEKDAY";

        Assert.Contains(Problems(doc), problem => problem.StartsWith("templates[1].name:"));
    }

    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--urls", "http://0.0.0.0:8080" }, false)]
    [InlineData(new[] { "--environment=Development" }, false)]
    [InlineData(new[] { "restore-records", "--email", "a@example.test" }, false)]
    [InlineData(new[] { "restore", "--email", "a@example.test" }, true)]
    [InlineData(new[] { "restore-record" }, true)]
    public void A_bare_word_the_application_does_not_know_is_not_taken_for_a_server_start(string[] args, bool unknown)
    {
        Assert.Equal(unknown, RestoreRecordsCommand.Unknown(args));
    }
}
