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

    private static MultipartFormDataContent Bytes(byte[] bytes, string name, params (string, string)[] fields)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);

        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", name);

        foreach (var (field, value) in fields) form.Add(new StringContent(value), field);

        return form;
    }

    private static string[] Problems(JsonElement preview)
        => preview.GetProperty("problems").EnumerateArray().Select(one => one.GetString()!).ToArray();

    [Fact]
    public async Task A_row_the_day_panel_would_refuse_is_named_in_the_preview_and_not_written()
    {
        // Minus tips and a minus wage, hours past a day, hours written as a
        // clock, and a note longer than any day keeps.
        var (client, _) = await api.SignInAsync("importrules");
        var longNote = new string('н', 600);

        var file =
            "Дата;Часы;Заработано;Чаевые;Место;Заметка\r\n"
            + "01.03.2019;8;800;-300;Bar;\r\n"
            + "02.03.2019;8;-5000;100;Bar;\r\n"
            + "03.03.2019;30;800;100;Bar;\r\n"
            + "04.03.2019;8:30;800;100;Bar;\r\n"
            + $"05.03.2019;6;600;0;Bar;{longNote}\r\n"
            + "06.03.2019;8 ч 30 мин;600;0;Bar;\r\n";

        var preview = await Read(await client.PostAsync("/shifter/v1/import/csv/preview", File(file)));
        var problems = Problems(preview);

        Assert.Contains("invalid:2", problems);
        Assert.Contains("hours:2", problems);
        Assert.Contains("note-cut:1", problems);

        Assert.Equal(
            ["Tips cannot be negative.", "Salary cannot be negative.", "Hours must be from 0 to under 24.", null, null, "The hours are not readable."],
            preview.GetProperty("rows").EnumerateArray().Select(row =>
                row.GetProperty("problem").ValueKind == JsonValueKind.Null ? null : row.GetProperty("problem").GetString()));

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", """{"date":0,"hours":1,"earned":2,"tips":3,"place":4,"note":5}"""), ("start", "18:00"))));

        Assert.Equal(2, written.GetProperty("days").GetInt32());
        Assert.Equal(4, written.GetProperty("skipped").GetInt32());

        var days = (await Read(await client.GetAsync("/shifter/v1/days?from=2019-03-01&to=2019-03-31")))
            .GetProperty("days").EnumerateArray().ToArray();

        Assert.Equal(["2019-03-04", "2019-03-05"], days.Select(day => day.GetProperty("date").GetString()));

        // «8:30» is eight and a half hours, not eight hundred and thirty.
        var clock = days[0].GetProperty("shifts")[0];

        Assert.Equal("18:00", clock.GetProperty("start_time").GetString());
        Assert.Equal("02:30", clock.GetProperty("end_time").GetString());
        Assert.Equal(8.5, clock.GetProperty("hours").GetDouble());

        // The note was cut to what a day keeps, so the day saves again as it is.
        var note = days[1].GetProperty("note").GetString()!;

        Assert.Equal(500, note.Length);

        (await client.PutAsJsonAsync("/shifter/v1/days/2019-03-05", new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note,
            version = days[1].GetProperty("version").GetInt32(),
        })).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_place_the_import_makes_is_one_the_template_form_takes_back_unchanged()
    {
        var (client, _) = await api.SignInAsync("importplace");
        var name = new string('Б', 60);

        await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File($"Дата;Часы;Место\r\n01.03.2019;;{name}\r\n02.03.2019;6;{name}\r\n",
                ("mapping", """{"date":0,"hours":1,"place":2}"""), ("start", "10:00"))));

        var template = (await Read(await client.GetAsync("/shifter/v1/shifts"))).EnumerateArray().Single();

        Assert.Equal(40, template.GetProperty("name").GetString()!.Length);
        // As long as the first row of it that says how long, not a shift that
        // ends when it starts.
        Assert.Equal("10:00", template.GetProperty("start_time").GetString());
        Assert.Equal("16:00", template.GetProperty("end_time").GetString());

        // Saved back through the form exactly as it stands.
        (await client.PutAsJsonAsync($"/shifter/v1/shifts/{template.GetProperty("id").GetInt32()}", new
        {
            name = template.GetProperty("name").GetString(),
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = template.GetProperty("start_time").GetString(),
            end_time = template.GetProperty("end_time").GetString(),
            salary_period = template.GetProperty("salary_period").GetString(),
            salary_amount = template.GetProperty("salary_amount").GetDecimal(),
            break_minutes = 0,
        })).EnsureSuccessStatusCode();

        // The row without hours has no length rather than one made up for it.
        var first = (await Read(await client.GetAsync("/shifter/v1/days?from=2019-03-01&to=2019-03-01")))
            .GetProperty("days")[0].GetProperty("shifts")[0];

        Assert.Equal(0d, first.GetProperty("hours").GetDouble());
    }

    [Fact]
    public async Task A_CSV_saved_by_Excel_in_windows_1251_is_read_and_written_in_Cyrillic()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        var (client, _) = await api.SignInAsync("import1251");

        var bytes = Encoding.GetEncoding(1251).GetBytes(
            "Дата;Часы;Заработано;Чаевые;Место;Заметка\r\n01.10.2026;8;1500;300;Бар Ромашка;норм\r\n");

        var preview = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", Bytes(bytes, "days.csv")));

        var mapping = preview.GetProperty("mapping");

        Assert.Equal(0, mapping.GetProperty("date").GetInt32());
        Assert.Equal(4, mapping.GetProperty("place").GetInt32());
        Assert.Empty(Problems(preview));

        await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            Bytes(bytes, "days.csv", ("mapping", mapping.GetRawText()), ("start", "12:00"))));

        var day = (await Read(await client.GetAsync("/shifter/v1/days?from=2026-10-01&to=2026-10-01")))
            .GetProperty("days")[0];

        Assert.Equal("норм", day.GetProperty("note").GetString());
        Assert.Equal("Бар Ромашка", day.GetProperty("shifts")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task American_dates_are_read_month_first_from_the_whole_column_and_shown_as_read()
    {
        var (client, _) = await api.SignInAsync("importus");

        const string file =
            "Date,Hours,Pay,Tips,Venue\r\n"
            + "03/04/2025,8,100,10,Diner\r\n"
            + "03/05/2025,8,100,10,Diner\r\n"
            + "03/15/2025,8,100,10,Diner\r\n"
            + "03/16/2025,8,100,10,Diner\r\n";

        var preview = await Read(await client.PostAsync("/shifter/v1/import/csv/preview", File(file)));

        Assert.Equal("mdy", preview.GetProperty("order").GetString());
        Assert.False(preview.GetProperty("ambiguous").GetBoolean());
        Assert.Empty(Problems(preview));
        Assert.Equal(
            ["2025-03-04", "2025-03-05", "2025-03-15", "2025-03-16"],
            preview.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("day").GetString()));

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", preview.GetProperty("mapping").GetRawText()), ("start", "12:00"))));

        Assert.Equal(4, written.GetProperty("days").GetInt32());

        var march = (await Read(await client.GetAsync("/shifter/v1/days?from=2025-03-01&to=2025-03-31")))
            .GetProperty("days").EnumerateArray().Select(day => day.GetProperty("date").GetString());

        Assert.Equal(["2025-03-04", "2025-03-05", "2025-03-15", "2025-03-16"], march);
    }

    [Fact]
    public async Task A_file_whose_dates_never_say_which_way_round_asks_and_takes_the_answer()
    {
        var (client, _) = await api.SignInAsync("importmdy");

        const string file = "Date,Tips\r\n03/04/2025,10\r\n05/06/2025,20\r\n";

        var guessed = await Read(await client.PostAsync("/shifter/v1/import/csv/preview", File(file)));

        Assert.Equal("dmy", guessed.GetProperty("order").GetString());
        Assert.True(guessed.GetProperty("ambiguous").GetBoolean());
        Assert.Equal("2025-04-03", guessed.GetProperty("rows")[0].GetProperty("day").GetString());

        var answered = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file, ("order", "mdy"))));

        Assert.Equal("mdy", answered.GetProperty("order").GetString());
        Assert.Equal("2025-03-04", answered.GetProperty("rows")[0].GetProperty("day").GetString());

        await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", """{"date":0,"tips":1}"""), ("start", "12:00"), ("order", "mdy"))));

        var days = (await Read(await client.GetAsync("/shifter/v1/days?from=2025-03-01&to=2025-05-31")))
            .GetProperty("days").EnumerateArray().Select(day => day.GetProperty("date").GetString());

        Assert.Equal(["2025-03-04", "2025-05-06"], days);
    }

    [Fact]
    public async Task An_Excel_workbook_goes_through_the_same_door_as_a_CSV()
    {
        var (client, _) = await api.SignInAsync("importxlsx");

        var output = new MemoryStream();

        using (var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string body)
            {
                using var entry = zip.CreateEntry(name).Open();

                entry.Write(Encoding.UTF8.GetBytes(body));
            }

            Part("xl/workbook.xml",
                """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Лист1" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Part("xl/_rels/workbook.xml.rels",
                """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Target="worksheets/sheet1.xml"/></Relationships>""");
            Part("xl/styles.xml",
                """<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><cellXfs count="2"><xf numFmtId="0"/><xf numFmtId="14"/></cellXfs></styleSheet>""");
            Part("xl/worksheets/sheet1.xml",
                """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>"""
                + """<row r="1"><c r="A1" t="inlineStr"><is><t>Дата</t></is></c><c r="B1" t="inlineStr"><is><t>Часы</t></is></c><c r="C1" t="inlineStr"><is><t>Заработано</t></is></c><c r="D1" t="inlineStr"><is><t>Чаевые</t></is></c></row>"""
                + """<row r="2"><c r="A2" s="1"><v>43525</v></c><c r="B2"><v>8</v></c><c r="C2"><v>800</v></c><c r="D2"><v>200</v></c></row>"""
                + """</sheetData></worksheet>""");
        }

        var bytes = output.ToArray();

        var preview = await Read(await client.PostAsync("/shifter/v1/import/csv/preview", Bytes(bytes, "days.xlsx")));

        Assert.Equal("2019-03-01", preview.GetProperty("rows")[0].GetProperty("day").GetString());

        await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            Bytes(bytes, "days.xlsx", ("mapping", preview.GetProperty("mapping").GetRawText()), ("start", "12:00"))));

        var range = await Read(await client.GetAsync("/shifter/v1/days?from=2019-03-01&to=2019-03-31"));

        Assert.Equal(1_000m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task The_preview_reads_by_the_columns_a_person_pointed_at()
    {
        // «Смена» holds the clock here, and the hours are in the next column.
        // The preview says what the import will leave out of the columns it
        // will write, not of the ones it guessed.
        var (client, _) = await api.SignInAsync("previewcols");

        const string file =
            "Дата;Часы;Длина;Чаевые\r\n"
            + "01.03.2019;08:00-16:00;8;100\r\n"
            + "02.03.2019;10:00-18:00;23:59:59;100\r\n";

        var guessed = await Read(await client.PostAsync("/shifter/v1/import/csv/preview", File(file)));

        Assert.Contains("hours:2", Problems(guessed));

        var mapping = guessed.GetProperty("mapping").EnumerateObject()
            .ToDictionary(field => field.Name, field => field.Value.GetInt32());

        mapping["hours"] = 2;

        var pointed = await Read(await client.PostAsync(
            "/shifter/v1/import/csv/preview", File(file, ("mapping", JsonSerializer.Serialize(mapping)))));

        Assert.Equal(2, pointed.GetProperty("mapping").GetProperty("hours").GetInt32());
        // A minute short of a day rounds to a whole day, which is no length at all.
        Assert.Contains("hours:1", Problems(pointed));

        var written = await Read(await client.PostAsync(
            "/shifter/v1/import/csv",
            File(file, ("mapping", JsonSerializer.Serialize(mapping)), ("start", "12:00"))));

        Assert.Equal(1, written.GetProperty("days").GetInt32());
        Assert.Equal(1, written.GetProperty("skipped").GetInt32());
    }
}
