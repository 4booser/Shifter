using System.IO.Compression;
using System.Text;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Import;

using Xunit;

namespace Shifter.Tests;

/// <summary>A file saved the way Excel on a Russian or Ukrainian Windows saves it reads as the same rows as one saved in UTF-8.</summary>
public class CsvEncodingTests
{
    private const string Sheet = "Дата;Часы;Заработано;Чаевые;Место;Заметка\r\n01.10.2026;8;1500;300;Бар Ромашка;норм\r\n";

    static CsvEncodingTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [Fact]
    public void A_plain_Excel_CSV_in_windows_1251_is_read_as_Cyrillic()
    {
        var rows = Csv.Parse(Csv.Decode(Encoding.GetEncoding(1251).GetBytes(Sheet)));

        Assert.Equal(["Дата", "Часы", "Заработано", "Чаевые", "Место", "Заметка"], rows[0]);
        Assert.Equal("Бар Ромашка", rows[1][4]);
        Assert.Equal("норм", rows[1][5]);

        var map = CsvGuess.Map(rows[0]);

        Assert.Equal(0, map["date"]);
        Assert.Equal(4, map["place"]);
    }

    [Fact]
    public void One_stray_byte_in_a_UTF_8_file_leaves_the_rest_of_it_UTF_8()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("Дата;Часы;Заметка\r\n01.10.2026;8;норм"), 0xA0, .. Encoding.UTF8.GetBytes(" день\r\n")];

        var rows = Csv.Parse(Csv.Decode(bytes));

        Assert.Equal(["Дата", "Часы", "Заметка"], rows[0]);
        Assert.StartsWith("норм", rows[1][2]);
    }

    [Fact]
    public void UTF_8_with_and_without_a_mark_and_UTF_16_with_one_read_as_before()
    {
        byte[][] files =
        [
            Encoding.UTF8.GetBytes(Sheet),
            [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Sheet)],
            [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Sheet)],
            [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Sheet)],
        ];

        foreach (var bytes in files)
        {
            var rows = Csv.Parse(Csv.Decode(bytes));

            Assert.Equal("Дата", rows[0][0]);
            Assert.Equal("Бар Ромашка", rows[1][4]);
        }
    }
}

/// <summary>Which way round 03/04 is written is read from the whole column, and a date that does not exist is no date.</summary>
public class ImportDateTests
{
    [Fact]
    public void One_date_past_twelve_in_the_second_place_makes_the_whole_column_month_first()
    {
        var (order, ambiguous) = CsvGuess.Order(["03/04/2025", "03/05/2025", "03/15/2025", "03/16/2025"]);

        Assert.Equal(DateOrder.MonthFirst, order);
        Assert.False(ambiguous);
        Assert.Equal(new DateOnly(2025, 3, 4), CsvGuess.Date("03/04/2025", order));
        Assert.Equal(new DateOnly(2025, 3, 15), CsvGuess.Date("03/15/2025", order));
    }

    [Fact]
    public void One_date_past_twelve_in_the_first_place_makes_it_day_first()
    {
        var (order, ambiguous) = CsvGuess.Order(["03/04/2025", "15/03/2025"]);

        Assert.Equal(DateOrder.DayFirst, order);
        Assert.False(ambiguous);
        Assert.Equal(new DateOnly(2025, 4, 3), CsvGuess.Date("03/04/2025", order));
    }

    [Fact]
    public void A_column_that_never_says_is_read_day_first_and_called_ambiguous()
    {
        var (order, ambiguous) = CsvGuess.Order(["03/04/2025", "05/06/2025", ""]);

        Assert.Equal(DateOrder.DayFirst, order);
        Assert.True(ambiguous);

        // ISO dates say it themselves and nobody needs asking.
        Assert.False(CsvGuess.Order(["2025-03-04", "2025-03-05"]).Ambiguous);
    }

    [Theory]
    [InlineData("31.02.2026")]
    [InlineData("15/15/2025")]
    [InlineData("2026-13-01")]
    [InlineData("00.01.2026")]
    public void A_date_that_does_not_exist_is_no_date(string text)
    {
        Assert.Null(CsvGuess.Date(text));
        Assert.Null(CsvGuess.Date(text, DateOrder.MonthFirst));
    }

    [Theory]
    [InlineData("46083", 2026, 3, 2)]
    [InlineData("46000.5", 2025, 12, 9)]
    [InlineData("2026-03-02 00:00:00", 2026, 3, 2)]
    [InlineData("02.03.2026 18:00", 2026, 3, 2)]
    [InlineData("2 Mar 2026", 2026, 3, 2)]
    public void Excel_serials_and_dates_with_a_time_after_them_are_read(string text, int year, int month, int day)
    {
        Assert.Equal(new DateOnly(year, month, day), CsvGuess.Date(text));
    }
}

public class ImportHoursTests
{
    [Theory]
    [InlineData("8", 8)]
    [InlineData("8,5", 8.5)]
    [InlineData("8.5 ч", 8.5)]
    [InlineData("8:30", 8.5)]
    [InlineData("08:30:00", 8.5)]
    [InlineData("30", 30)]
    [InlineData("10 hrs", 10)]
    public void Hours_are_read_as_a_sheet_writes_them(string text, double expected)
    {
        Assert.Equal((decimal)expected, CsvGuess.Hours(text));
    }

    [Theory]
    [InlineData("8 ч 30 мин")]
    [InlineData("8:75")]
    [InlineData("много")]
    [InlineData("-3")]
    public void Hours_that_are_something_else_are_not_read_as_a_number(string text)
    {
        Assert.Null(CsvGuess.Hours(text));
    }

    [Theory]
    [InlineData("EUR", "EUR")]
    [InlineData(" eur ", "EUR")]
    [InlineData("грн", "UAH")]
    [InlineData("€", "EUR")]
    [InlineData("ABC", null)]
    [InlineData("", null)]
    public void A_currency_is_a_code_or_a_sign_nobody_can_mistake(string text, string? expected)
    {
        Assert.Equal(expected, CsvGuess.Currency(text));
    }

    [Theory]
    [InlineData("−300", -300)]
    [InlineData("(300)", -300)]
    [InlineData("1,234.56", 1234.56)]
    [InlineData("1.234,56", 1234.56)]
    public void A_negative_and_a_grouped_figure_are_read_as_written(string text, double expected)
    {
        Assert.Equal((decimal)expected, CsvGuess.Number(text));
    }

    [Fact]
    public void A_column_about_the_shifts_clock_is_not_taken_for_its_place()
    {
        Assert.Equal(-1, CsvGuess.Map(["Дата", "Начало смены", "Конец смены"])["place"]);
        Assert.Equal(-1, CsvGuess.Map(["Date", "Shift start", "Shift end"])["place"]);
        Assert.Equal(3, CsvGuess.Map(["Date", "Shift start", "Shift end", "Shift"])["place"]);
    }

    [Fact]
    public void The_import_takes_the_shift_and_currency_columns_of_the_apps_own_export()
    {
        var map = CsvGuess.Map(["Дата", "Смена", "Часы", "Заработано", "Чаевые", "Валюта", "Заметка"]);

        Assert.Equal(1, map["place"]);
        Assert.Equal(2, map["hours"]);
        Assert.Equal(3, map["earned"]);
        Assert.Equal(4, map["tips"]);
        Assert.Equal(5, map["currency"]);
        Assert.Equal(6, map["note"]);
    }
}

/// <summary>An Excel workbook goes through the same reader of columns as a CSV, and opens only the parts it needs.</summary>
public class XlsxTests
{
    private const string WorkbookRels =
        """<?xml version="1.0"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">"""
        + """<Relationship Id="rId1" Type="worksheet" Target="worksheets/sheet1.xml"/>"""
        + """<Relationship Id="rId2" Type="worksheet" Target="worksheets/sheet2.xml"/></Relationships>""";

    /// <summary>Two sheets, listed second-then-first, so the first the person sees is sheet2.xml.</summary>
    private const string Workbook =
        """<?xml version="1.0"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">"""
        + """<sheets><sheet name="Смены" sheetId="2" r:id="rId2"/><sheet name="Черновик" sheetId="1" r:id="rId1"/></sheets></workbook>""";

    private const string Strings =
        """<?xml version="1.0"?><sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">"""
        + """<si><t>Дата</t></si><si><t>Часы</t></si><si><t>Заработано</t></si><si><r><t>Бар </t></r><r><t>Ромашка</t></r></si><si><t>Место</t></si></sst>""";

    /// <summary>Style 0 plain, 1 a date, 2 a length of time written out as [h]:mm.</summary>
    private const string Styles =
        """<?xml version="1.0"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">"""
        + """<numFmts count="1"><numFmt numFmtId="164" formatCode="[h]:mm"/></numFmts>"""
        + """<cellXfs count="3"><xf numFmtId="0"/><xf numFmtId="14"/><xf numFmtId="164"/></cellXfs></styleSheet>""";

    private const string Shifts =
        """<?xml version="1.0"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>"""
        + """<row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="s"><v>2</v></c><c r="D1" t="s"><v>4</v></c></row>"""
        + """<row r="2"><c r="A2" s="1"><v>46082</v></c><c r="B2" s="2"><v>0.354166666666667</v></c><c r="C2"><v>1500.5</v></c><c r="D2" t="s"><v>3</v></c></row>"""
        + """<row r="3"><c r="A3"><v>46000.5</v></c><c r="C3"><v>800</v></c><c r="D3" t="inlineStr"><is><t>Кухня</t></is></c></row>"""
        + """</sheetData></worksheet>""";

    private const string Draft =
        """<?xml version="1.0"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>"""
        + """<row r="1"><c r="A1" t="inlineStr"><is><t>не тот лист</t></is></c></row></sheetData></worksheet>""";

    private static byte[] Book(bool streamed, params (string Name, byte[] Body)[] extra)
    {
        (string, byte[])[] parts =
        [
            // The draft first in the archive: the order of the parts is not
            // the order of the tabs.
            ("xl/worksheets/sheet1.xml", Encoding.UTF8.GetBytes(Draft)),
            ("xl/workbook.xml", Encoding.UTF8.GetBytes(Workbook)),
            ("xl/_rels/workbook.xml.rels", Encoding.UTF8.GetBytes(WorkbookRels)),
            ("xl/sharedStrings.xml", Encoding.UTF8.GetBytes(Strings)),
            ("xl/styles.xml", Encoding.UTF8.GetBytes(Styles)),
            ("xl/worksheets/sheet2.xml", Encoding.UTF8.GetBytes(Shifts)),
            .. extra,
        ];

        var output = new MemoryStream();

        // A writer that cannot seek back puts each part's sizes after it, in a
        // data descriptor, and leaves zeros in the header in front.
        using (var zip = new ZipArchive(streamed ? new OneWay(output) : output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, body) in parts)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();

                entry.Write(body);
            }
        }

        return output.ToArray();
    }

    [Fact]
    public void The_first_sheet_is_the_first_tab_and_its_cells_read_as_they_show()
    {
        var bytes = Book(streamed: false);

        Assert.True(Xlsx.Is(bytes));

        var rows = Xlsx.Read(bytes);

        Assert.Equal(["Дата", "Часы", "Заработано", "Место"], rows[0]);
        // A date cell as a date, a length of time as hours and minutes, and a
        // word put together from its runs of formatting.
        Assert.Equal(["2026-03-01", "8:30", "1500.5", "Бар Ромашка"], rows[1]);
        Assert.Equal(["46000.5", "", "800", "Кухня"], rows[2]);

        Assert.Equal(new DateOnly(2025, 12, 9), CsvGuess.Date(rows[2][0]));
        Assert.Equal(8.5m, CsvGuess.Hours(rows[1][1]));
    }

    [Fact]
    public void A_workbook_written_with_data_descriptors_reads_the_same()
    {
        var streamed = Book(streamed: true);

        // Bit 3 of the first local header's flags: the sizes come after the body.
        Assert.Equal(0x08, streamed[6] & 0x08);
        Assert.Equal(Xlsx.Read(Book(streamed: false)), Xlsx.Read(streamed));
    }

    [Fact]
    public void A_huge_picture_in_the_workbook_is_never_unpacked()
    {
        var picture = new byte[Xlsx.MaxPartBytes + 1024];

        var rows = Xlsx.Read(Book(streamed: false, ("xl/media/image1.bin", picture)));

        Assert.Equal("Дата", rows[0][0]);
    }

    [Fact]
    public void A_sheet_that_unpacks_past_the_limit_is_refused_in_words_a_person_can_read()
    {
        // A small file that would unpack into tens of megabytes of nothing.
        var padding = new string(' ', (int)Xlsx.MaxPartBytes + 1024);
        var bomb = Shifts.Replace("<sheetData>", "<sheetData>" + padding);
        var bytes = Book(streamed: false);

        using (var output = new MemoryStream())
        {
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var (name, body) in new[]
                {
                    ("xl/workbook.xml", Workbook),
                    ("xl/_rels/workbook.xml.rels", WorkbookRels),
                    ("xl/worksheets/sheet2.xml", bomb),
                })
                {
                    using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();

                    entry.Write(Encoding.UTF8.GetBytes(body));
                }
            }

            bytes = output.ToArray();
        }

        Assert.True(bytes.Length < 1024 * 1024);

        var refused = Assert.Throws<ValidationException>(() => Xlsx.Read(bytes));

        Assert.Equal(Xlsx.TooLarge, refused.Message);
    }

    private static byte[] Zip(params (string Name, string Body)[] parts)
    {
        using var output = new MemoryStream();

        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, body) in parts)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();

                entry.Write(Encoding.UTF8.GetBytes(body));
            }
        }

        return output.ToArray();
    }

    private static string SheetOf(int rows, int columns, string cell)
    {
        var sheet = new StringBuilder("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");

        for (var row = 1; row <= rows; row += 1)
        {
            sheet.Append("<row>");

            for (var column = 0; column < columns; column += 1) sheet.Append(cell);

            sheet.Append("</row>");
        }

        return sheet.Append("</sheetData></worksheet>").ToString();
    }

    [Fact]
    public void One_long_shared_word_costs_a_cell_its_limit_and_no_more()
    {
        // Three megabytes of one word, which the sheet may point at as often
        // as it likes for a few bytes each time.
        var word = $"""<sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><si><t>{new string('a', 3_000_000)}</t></si></sst>""";
        var cell = """<c t="s"><v>0</v></c>""";

        var few = Xlsx.Read(Zip(("xl/sharedStrings.xml", word), ("xl/worksheets/sheet1.xml", SheetOf(2, 3, cell))));

        Assert.All(few.SelectMany(row => row), value => Assert.Equal(Xlsx.MaxCellChars, value.Length));

        // Pointed at from every cell of a sheet, it would be gigabytes of copies.
        var many = Zip(("xl/sharedStrings.xml", word), ("xl/worksheets/sheet1.xml", SheetOf(200, 60, cell)));

        Assert.True(many.Length < 1024 * 1024);
        Assert.Equal(Xlsx.TooLarge, Assert.Throws<ValidationException>(() => Xlsx.Read(many)).Message);
    }

    [Fact]
    public void A_part_that_claims_to_be_small_is_still_stopped_at_the_limit()
    {
        var padding = new string(' ', (int)Xlsx.MaxPartBytes + 1024);
        var bytes = Zip(("xl/worksheets/sheet1.xml", SheetOf(1, 1, "<c><v>1</v></c>").Replace("<sheetData>", "<sheetData>" + padding)));

        // The sizes the archive writes for the part, in its local header and
        // in the central directory, both rewritten to a kilobyte.
        static void Claim(byte[] zip, int at) => BitConverter.TryWriteBytes(zip.AsSpan(at, 4), 1024);

        for (var index = 0; index + 4 <= bytes.Length; index += 1)
        {
            if (bytes[index] == 0x50 && bytes[index + 1] == 0x4B && bytes[index + 2] == 0x03 && bytes[index + 3] == 0x04)
                Claim(bytes, index + 22);
            else if (bytes[index] == 0x50 && bytes[index + 1] == 0x4B && bytes[index + 2] == 0x01 && bytes[index + 3] == 0x02)
                Claim(bytes, index + 24);
        }

        // Refused either way: by the counter, or by the archive noticing it lied.
        Assert.Throws<ValidationException>(() => Xlsx.Read(bytes));
    }

    [Fact]
    public void A_hidden_first_sheet_is_passed_over_and_a_1904_workbook_dates_from_1904()
    {
        const string book =
            """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">"""
            + """<workbookPr date1904="1"/><sheets><sheet name="Служебный" sheetId="1" state="hidden" r:id="rId1"/><sheet name="Смены" sheetId="2" r:id="rId2"/></sheets></workbook>""";

        var rows = Xlsx.Read(Zip(
            ("xl/workbook.xml", book),
            ("xl/_rels/workbook.xml.rels", WorkbookRels),
            ("xl/styles.xml", Styles),
            ("xl/worksheets/sheet1.xml", Draft),
            ("xl/worksheets/sheet2.xml", SheetOf(1, 1, """<c s="1"><v>44621</v></c>"""))));

        // 44621 days after the first of January 1904.
        Assert.Equal("2026-03-02", rows[0][0]);
    }

    [Fact]
    public void A_1904_date_past_the_end_of_the_calendar_is_left_as_a_number_and_does_not_stop_the_book()
    {
        const string book =
            """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">"""
            + """<workbookPr date1904="1"/><sheets><sheet name="Смены" sheetId="1" r:id="rId1"/></sheets></workbook>""";

        // Past 9999-12-31 when counted from 1904, though not from 1899.
        var rows = Xlsx.Read(Zip(
            ("xl/workbook.xml", book),
            ("xl/_rels/workbook.xml.rels", WorkbookRels),
            ("xl/styles.xml", Styles),
            ("xl/worksheets/sheet1.xml", SheetOf(1, 1, """<c s="1"><v>2958000</v></c>"""))));

        Assert.Equal("2958000", rows[0][0]);
    }

    [Fact]
    public void Something_that_is_not_a_workbook_is_refused_in_words_a_person_can_read()
    {
        byte[] broken = [0x50, 0x4B, 0x03, 0x04, 1, 2, 3, 4, 5, 6, 7, 8];

        Assert.Equal(Xlsx.Unreadable, Assert.Throws<ValidationException>(() => Xlsx.Read(broken)).Message);
        Assert.Equal(
            CsvImportService.Legacy,
            Assert.Throws<ValidationException>(() => CsvImportService.Grid([0xD0, 0xCF, 0x11, 0xE0, 0, 0])).Message);
    }

    /// <summary>A stream that only goes forward, as a socket or a pipe does.</summary>
    private sealed class OneWay(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }
}

/// <summary>The import's columns and dates against shared/import/import.cases.json, which the web's import window names its columns from.</summary>
public class ImportSharedCasesTests
{
    private static readonly Lazy<System.Text.Json.JsonElement> Cases = new(() =>
        System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "shared/import/import.cases.json")))
            .RootElement.Clone());

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Shifter.sln")))
            directory = directory.Parent;

        Assert.NotNull(directory);

        return directory!.FullName;
    }

    [Fact]
    public void The_columns_read_are_the_columns_the_window_offers()
    {
        Assert.Equal(
            Cases.Value.GetProperty("columns").EnumerateArray().Select(column => column.GetString()),
            CsvGuess.Fields);
    }

    [Fact]
    public void Every_shared_date_reads_as_the_cases_say()
    {
        foreach (var entry in Cases.Value.GetProperty("dates").EnumerateArray())
        {
            var text = entry.GetProperty("text").GetString()!;
            var order = entry.GetProperty("order").GetString() == "mdy" ? DateOrder.MonthFirst : DateOrder.DayFirst;
            var expected = entry.GetProperty("expected").ValueKind == System.Text.Json.JsonValueKind.Null
                ? null
                : entry.GetProperty("expected").GetString();

            Assert.True(
                expected == CsvGuess.Date(text, order)?.ToString("yyyy-MM-dd"),
                $"{text} ({order}) should read as {expected ?? "nothing"}, read as {CsvGuess.Date(text, order)?.ToString("yyyy-MM-dd") ?? "nothing"}");
        }
    }
}
