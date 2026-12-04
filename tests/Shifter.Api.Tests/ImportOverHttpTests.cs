using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A year carried in from another tracker, and what happens to the months already here.</summary>
[Collection("api")]
public sealed class ImportOverHttpTests(Api api)
{
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static MultipartFormDataContent File(string csv, params (string, string)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));

        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "history.csv");

        foreach (var (name, value) in fields) form.Add(new StringContent(value), name);

        return form;
    }

    /// <summary>The shape a foreign export actually arrives in: semicolons because the machine was Russian-locale, a quoted…</summary>
    private const string Foreign =
        "Дата;Часы;Сумма чаевых;Сумма;Заведение;Заметка\r\n"
        + "01.03.2019;8;200;800;\"Bar, The\";обычный день\r\n"
        + "02.03.2019;12;450;1 200,50;Bar, The;\r\n"
        + "вчера;5;0;300;Kitchen;битая строка\r\n";

    private const string Mapping =
        """{"date":0,"hours":1,"earned":3,"tips":2,"place":4,"note":5}""";

    [Fact]
    public async Task It_reads_the_file_before_writing_anything()
    {
        var (client, _) = await api.SignInAsync("preview");

        var preview = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(Foreign)));

        // The separator was found despite a comma inside a quoted venue name,
        // and "Сумма чаевых" went to the tips rather than to the wage — they
        // share a word, and only one reading is ever right.
        var mapping = preview.GetProperty("mapping");

        Assert.Equal(0, mapping.GetProperty("date").GetInt32());
        Assert.Equal(2, mapping.GetProperty("tips").GetInt32());
        Assert.Equal(3, mapping.GetProperty("earned").GetInt32());

        Assert.Contains(
            "undated:1",
            preview.GetProperty("problems").EnumerateArray().Select(one => one.GetString()));

        // Nothing was saved by looking.
        var range = await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-01&to=2019-03-31"));

        Assert.Equal(0m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task It_writes_the_rows_it_could_read_and_says_what_it_skipped()
    {
        var (client, _) = await api.SignInAsync("import");

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "18:00"))));

        Assert.Equal(2, written.GetProperty("days").GetInt32());
        Assert.Equal(1, written.GetProperty("skipped").GetInt32());

        var range = await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-01&to=2019-03-31"));

        // 800 + 200 tips, and 1 200,50 + 450 — the space in the thousands and
        // the comma in the decimal both read the way the exporting machine
        // meant them.
        Assert.Equal(1_000m + 1_650.50m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task A_row_past_the_one_bound_is_skipped_like_a_row_without_a_date()
    {
        // A wage column read from the till's running total: one row says a
        // day paid three hundred million. Taken, it would be the whole year.
        var (client, _) = await api.SignInAsync("importbound");

        const string file =
            "Дата;Часы;Сумма чаевых;Сумма;Заведение;Заметка\r\n"
            + "01.03.2019;8;200;800;Bar;\r\n"
            + "02.03.2019;8;0;300 000 000;Bar;\r\n"
            + "03.03.2019;8;100 000 001;800;Bar;\r\n";

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", Mapping), ("start", "18:00"))));

        Assert.Equal(1, written.GetProperty("days").GetInt32());
        Assert.Equal(2, written.GetProperty("skipped").GetInt32());

        var range = await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-01&to=2019-03-31"));

        Assert.Equal(1_000m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task A_day_that_is_already_there_survives_the_import()
    {
        // Somebody importing a year on top of three months of real work must
        // not lose the three months.
        var (client, _) = await api.SignInAsync("keep");

        var shift = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/shifts",
            new
            {
                name = "Своя смена",
                symbol = (string?)null,
                location_id = (int?)null,
                start_time = "10:00",
                end_time = "18:00",
                salary_period = "hour",
                salary_amount = 500m,
                break_minutes = 0,
            }));

        (await client.PutAsJsonAsync("/shifter/v1/days/2019-03-01", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shift.GetProperty("id").GetInt32(),
                    worked = true,
                    needs_cover = false,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                },
            },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "мой день",
        })).EnsureSuccessStatusCode();

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "18:00"))));

        // The first of March was already there, so one row landed and two were
        // left where they were.
        Assert.Equal(1, written.GetProperty("days").GetInt32());
        Assert.Equal(2, written.GetProperty("skipped").GetInt32());

        var day = (await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-01&to=2019-03-01")))
            .GetProperty("days").EnumerateArray().Single();

        Assert.Equal("мой день", day.GetProperty("note").GetString());
        Assert.Equal(4_000m, day.GetProperty("earned").GetDecimal());
    }

    [Fact]
    public async Task The_preview_names_the_days_that_are_already_there()
    {
        // Leaving a filled day alone is only half of it: the person has to see
        // which rows of the file that swallows before pressing the button, not
        // work it out from a count afterwards.
        var (client, _) = await api.SignInAsync("previewtaken");

        (await client.PutAsJsonAsync("/shifter/v1/days/2019-03-02", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = 300m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "уже есть",
        })).EnsureSuccessStatusCode();

        // The second of March twice, on a day that is there; the third twice,
        // on a day that is not.
        const string file =
            "Дата;Чаевые\r\n"
            + "01.03.2019;100\r\n"
            + "02.03.2019;200\r\n"
            + "02.03.2019;250\r\n"
            + "03.03.2019;300\r\n"
            + "03.03.2019;350\r\n";

        var preview = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file)));

        Assert.Equal(
            ["2019-03-02"],
            preview.GetProperty("taken").EnumerateArray().Select(one => one.GetString()));

        Assert.Equal(
            [false, true, true, false, false],
            preview.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("taken").GetBoolean()));

        var problems = preview.GetProperty("problems").EnumerateArray().Select(one => one.GetString()).ToArray();

        Assert.Contains("taken:2", problems);
        Assert.Contains("repeated:1", problems);

        // And the import skips exactly the rows the preview said it would.
        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", """{"date":0,"tips":1}"""), ("start", "12:00"))));

        Assert.Equal(2, written.GetProperty("days").GetInt32());
        Assert.Equal(3, written.GetProperty("skipped").GetInt32());

        var kept = (await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-02&to=2019-03-02")))
            .GetProperty("days").EnumerateArray().Single();

        Assert.Equal(300m, kept.GetProperty("tips").GetDecimal());
        Assert.Equal("уже есть", kept.GetProperty("note").GetString());
    }

    [Fact]
    public async Task A_preview_names_no_day_of_somebody_else()
    {
        // The first and the second of March are somebody's, and not this
        // person's: whose days they are is part of the question.
        var (other, _) = await api.SignInAsync("previewother");

        await Read(await other.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "12:00"))));

        var (client, _) = await api.SignInAsync("previewempty");

        var preview = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(Foreign)));

        Assert.Empty(preview.GetProperty("taken").EnumerateArray());
        Assert.All(
            preview.GetProperty("rows").EnumerateArray(),
            row => Assert.False(row.GetProperty("taken").GetBoolean()));
        Assert.DoesNotContain(
            preview.GetProperty("problems").EnumerateArray().Select(one => one.GetString()),
            problem => problem!.StartsWith("taken:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_preview_follows_the_date_column_a_person_chose()
    {
        // «День» is the weekday here and the date stands in the next column.
        // The guess takes the first, every row reads as undated, and which
        // days are taken can only be said once somebody has pointed at the
        // right one.
        var (client, _) = await api.SignInAsync("previewchosen");

        (await client.PutAsJsonAsync("/shifter/v1/days/2019-03-02", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = 300m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        const string file =
            "День;Когда;Чаевые\r\n"
            + "Пт;01.03.2019;100\r\n"
            + "Сб;02.03.2019;200\r\n";

        var guessed = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file)));

        Assert.Equal(0, guessed.GetProperty("mapping").GetProperty("date").GetInt32());
        Assert.Empty(guessed.GetProperty("taken").EnumerateArray());

        var chosen = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file, ("date", "1"))));

        Assert.Equal(1, chosen.GetProperty("mapping").GetProperty("date").GetInt32());
        Assert.Equal(
            ["2019-03-02"],
            chosen.GetProperty("taken").EnumerateArray().Select(one => one.GetString()));
        Assert.Equal(
            new[] { ("01.03.2019", false), ("02.03.2019", true) },
            chosen.GetProperty("rows").EnumerateArray().Select(row =>
                (row.GetProperty("date").GetString()!, row.GetProperty("taken").GetBoolean())));
        Assert.DoesNotContain(
            chosen.GetProperty("problems").EnumerateArray().Select(one => one.GetString()),
            problem => problem!.StartsWith("undated:", StringComparison.Ordinal));

        // A column the file does not have is nobody's choice, and the guess stands.
        var beyond = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file, ("date", "9"))));

        Assert.Equal(0, beyond.GetProperty("mapping").GetProperty("date").GetInt32());
    }

    [Fact]
    public async Task The_same_file_again_writes_nothing()
    {
        // A year is carried in, a month later the export is taken again and
        // carried in again. The second time has nothing to add.
        var (client, _) = await api.SignInAsync("importtwice");

        var first = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "18:00"))));

        Assert.Equal(2, first.GetProperty("days").GetInt32());
        Assert.Equal(1, first.GetProperty("places").GetInt32());

        async Task<string> Standing() =>
            (await Read(await client.GetAsync("/shifter/v1/days?from=2019-03-01&to=2019-03-31")))
                .GetProperty("days").GetRawText()
            + (await Read(await client.GetAsync("/shifter/v1/shifts"))).GetRawText();

        var before = await Standing();

        var second = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "18:00"))));

        Assert.Equal(0, second.GetProperty("days").GetInt32());
        Assert.Equal(3, second.GetProperty("skipped").GetInt32());
        Assert.Equal(0, second.GetProperty("places").GetInt32());

        // Not a day moved, versions included, and no second «Bar, The».
        Assert.Equal(before, await Standing());
    }

    [Fact]
    public async Task A_screen_still_holding_an_imported_date_as_empty_does_not_save_over_it()
    {
        var (client, _) = await api.SignInAsync("importstale");

        await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", Mapping), ("start", "18:00"))));

        // What a tab opened before the import sends for the first of March:
        // the day as it knew it, with nothing on it, at the version nothing has.
        var stale = await client.PutAsJsonAsync("/shifter/v1/days/2019-03-01", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "поверх",
            version = 0,
        });

        Assert.Equal(System.Net.HttpStatusCode.Conflict, stale.StatusCode);

        var day = (await Read(await client.GetAsync(
            "/shifter/v1/days?from=2019-03-01&to=2019-03-01")))
            .GetProperty("days").EnumerateArray().Single();

        Assert.Equal(1, day.GetProperty("version").GetInt32());
        Assert.Equal(200m, day.GetProperty("tips").GetDecimal());
        Assert.Equal("обычный день", day.GetProperty("note").GetString());
        Assert.Single(day.GetProperty("shifts").EnumerateArray());
    }

    [Fact]
    public async Task A_file_with_no_date_column_named_is_refused()
    {
        var (client, _) = await api.SignInAsync("nodate");

        var refused = await client.PostAsync(
            "/shifter/v1/import/csv",
            File(Foreign, ("mapping", """{"date":-1}"""), ("start", "18:00")));

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
    }
}
