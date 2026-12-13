using System.Globalization;
using System.IO.Compression;
using System.Xml;

using Shifter.Application.Common.Exceptions;

namespace Shifter.Application.Features.Import;

/// <summary>
/// The first sheet of an Excel workbook as the same grid of strings a CSV
/// becomes, so a table goes through one reader of columns, one preview and
/// one set of rules whichever way it was saved.
/// </summary>
/// <remarks>
/// A workbook is a zip of XML parts, and of those only the list of sheets, the
/// first sheet, its shared words and its number formats are opened. Pictures
/// and every other sheet stay packed. Each part opened is read through a
/// counter that stops at <see cref="MaxPartBytes"/>, whatever size the archive
/// claims for it: a file of a few hundred kilobytes can unpack into gigabytes.
/// What comes out is bounded as well, a cell at <see cref="MaxCellChars"/> and
/// the sheet at <see cref="MaxSheetChars"/>: a single long shared word costs
/// the sheet nothing to repeat in every cell, and repeated it would be a copy
/// in each.
/// </remarks>
public static class Xlsx
{
    /// <summary>The most one part of the workbook may unpack to. Five thousand rows of sixty columns fit well inside it.</summary>
    public const long MaxPartBytes = 24L * 1024 * 1024;

    /// <summary>The longest a cell is kept. Far more than a note keeps, and short enough that every cell of a sheet at it still fits.</summary>
    public const int MaxCellChars = 2_000;

    /// <summary>The most text a sheet may come to, all its cells together: about what a CSV under the upload limit can hold.</summary>
    public const long MaxSheetChars = 8_000_000;

    public const string TooLarge = "The spreadsheet is too large once unpacked.";
    public const string Unreadable = "The spreadsheet could not be read. Save it as CSV UTF-8 and choose that.";
    public const string NoSheet = "The workbook has no sheet in it.";

    /// <summary>Whether these bytes are a zip, which is what a workbook is.</summary>
    public static bool Is(byte[] bytes) => bytes is [0x50, 0x4B, 0x03, 0x04, ..];

    /// <summary>The old binary workbook, from before 2007, which is not a zip and is not read here.</summary>
    public static bool IsLegacy(byte[] bytes) => bytes is [0xD0, 0xCF, 0x11, 0xE0, ..];

    public static List<string[]> Read(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);

            var (sheet, epoch) = FirstSheet(zip);
            var words = Words(zip);
            var formats = Formats(zip);

            if (sheet is null || zip.GetEntry(sheet) is not { } part) throw new ValidationException(NoSheet, ErrorCodes.ImportUnreadable);

            return Rows(part, words, formats, epoch);
        }
        catch (Exception problem) when (problem is InvalidDataException or IOException or NotSupportedException
                                           or XmlException or FormatException or OverflowException)
        {
            throw new ValidationException(Unreadable, ErrorCodes.ImportUnreadable);
        }
    }

    /// <summary>
    /// The part holding the sheet a person sees first: the first visible
    /// worksheet the workbook lists, found through its relation, and not
    /// whichever happened to be packed first. And the day its dates count
    /// from, which a workbook from an old Mac sets four years later.
    /// </summary>
    private static (string? Part, DateOnly Epoch) FirstSheet(ZipArchive zip)
    {
        List<string> ids = [];
        var epoch = new DateOnly(1899, 12, 30);

        if (zip.GetEntry("xl/workbook.xml") is { } book)
        {
            using var reader = Open(book);

            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;

                if (reader.LocalName == "workbookPr" && reader.GetAttribute("date1904") is "1" or "true")
                    epoch = new DateOnly(1904, 1, 1);

                if (reader.LocalName != "sheet") continue;

                // A sheet somebody hid is not the one they mean.
                if (reader.GetAttribute("state") is "hidden" or "veryHidden") continue;

                // r:id, under whichever namespace the writer used for relations.
                while (reader.MoveToNextAttribute())
                {
                    if (reader.LocalName == "id" && reader.Prefix.Length > 0) ids.Add(reader.Value);
                }
            }
        }

        if (ids.Count > 0 && zip.GetEntry("xl/_rels/workbook.xml.rels") is { } rels)
        {
            Dictionary<string, string> targets = [];

            using var reader = Open(rels);

            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Relationship") continue;

                if (reader.GetAttribute("Id") is { } id && reader.GetAttribute("Target") is { } target)
                    targets[id] = target.StartsWith('/') ? target[1..] : $"xl/{target}";
            }

            // A chart sheet has no cells; the first sheet with some is the table.
            var first = ids
                .Select(id => targets.GetValueOrDefault(id))
                .FirstOrDefault(target => target?.Contains("worksheets/", StringComparison.Ordinal) == true);

            if (first is not null) return (first, epoch);
        }

        // A workbook without the list is not one Excel writes, but one other
        // programs might; the lowest-numbered sheet is the next best guess.
        return (zip.Entries
            .Select(entry => entry.FullName)
            .Where(name => name.StartsWith("xl/worksheets/", StringComparison.Ordinal) && name.EndsWith(".xml", StringComparison.Ordinal))
            .OrderBy(name => name.Length)
            .ThenBy(name => name, StringComparer.Ordinal)
            .FirstOrDefault(), epoch);
    }

    /// <summary>The words the sheet refers to by number, each with its runs of formatting put back together.</summary>
    private static List<string> Words(ZipArchive zip)
    {
        List<string> words = [];

        if (zip.GetEntry("xl/sharedStrings.xml") is not { } part) return words;

        using var reader = Open(part);

        System.Text.StringBuilder? word = null;

        // Reading a word's text leaves the reader on the node after it, which
        // the next turn must look at rather than step over.
        var standing = false;

        while (standing ? !reader.EOF : reader.Read())
        {
            standing = false;

            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
            {
                word = new System.Text.StringBuilder();

                if (reader.IsEmptyElement) { words.Add(string.Empty); word = null; }
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "si" && word is not null)
            {
                words.Add(Capped(word.ToString()));
                word = null;
            }
            // Phonetic runs are a reading aid printed above the word, not the word.
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "rPh")
            {
                reader.Skip();
                standing = true;
            }
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && word is not null && !reader.IsEmptyElement)
            {
                // Only as much as a cell keeps is kept, however long the run.
                if (word.Length <= MaxCellChars) word.Append(Capped(reader.ReadElementContentAsString()));
                else reader.Skip();

                standing = true;
            }
        }

        return words;
    }

    private enum Kind { Number, Date, Time }

    /// <summary>
    /// What each cell style shows a number as. A date is kept as a count of
    /// days and a length of time as a fraction of one, and only the style
    /// says which; read without it, 01.03.2026 is 46082 and eight and a half
    /// hours are 0.354.
    /// </summary>
    private static List<Kind> Formats(ZipArchive zip)
    {
        List<Kind> styles = [];

        if (zip.GetEntry("xl/styles.xml") is not { } part) return styles;

        Dictionary<int, Kind> custom = [];

        using var reader = Open(part);

        var inCells = false;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "numFmt"
                && int.TryParse(reader.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var id))
            {
                custom[id] = OfCode(reader.GetAttribute("formatCode") ?? string.Empty);
            }
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "cellXfs")
            {
                inCells = !reader.IsEmptyElement;
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "cellXfs")
            {
                inCells = false;
            }
            else if (inCells && reader.NodeType == XmlNodeType.Element && reader.LocalName == "xf")
            {
                var format = int.TryParse(reader.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var number) ? number : 0;

                styles.Add(custom.TryGetValue(format, out var kind) ? kind : Builtin(format));
            }
        }

        return styles;
    }

    /// <summary>The formats every copy of Excel has without writing them down.</summary>
    private static Kind Builtin(int id) => id switch
    {
        >= 14 and <= 17 or 22 or >= 27 and <= 36 or >= 50 and <= 58 => Kind.Date,
        >= 18 and <= 21 or >= 45 and <= 47 => Kind.Time,
        _ => Kind.Number,
    };

    /// <summary>A format written out: with a day or a year in it, a date; with only hours, minutes and seconds, a length of time.</summary>
    private static Kind OfCode(string code)
    {
        // What is quoted is printed as it stands, and a bracket names a colour
        // or a locale and says nothing about the number, except [h], [mm] and
        // [ss], which are hours, minutes and seconds past a day.
        var plain = System.Text.RegularExpressions.Regex.Replace(code, "\"[^\"]*\"|\\[(?![hHmMsS]+\\])[^\\]]*\\]|\\\\.", string.Empty)
            .ToLowerInvariant();

        if (plain.Contains('y') || plain.Contains('d')) return Kind.Date;
        if (plain.Contains('h') || plain.Contains('s')) return Kind.Time;

        return Kind.Number;
    }

    private static List<string[]> Rows(ZipArchiveEntry part, List<string> words, List<Kind> formats, DateOnly epoch)
    {
        List<string[]> rows = [];
        long characters = 0;

        using var reader = Open(part);

        string[]? row = null;
        var next = 0;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "row")
            {
                row = new string[Csv.MaxColumns];
                next = 0;

                if (reader.IsEmptyElement) row = null;
            }
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "row" && row is not null)
            {
                Keep(rows, row);
                row = null;

                if (rows.Count >= Csv.MaxRows) break;
            }
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "c" && row is not null)
            {
                // A cell names its own column, and an empty one in between is
                // simply not written; without a name it follows the last.
                var at = Column(reader.GetAttribute("r")) ?? next;

                next = at + 1;

                var type = reader.GetAttribute("t");
                var style = int.TryParse(reader.GetAttribute("s"), CultureInfo.InvariantCulture, out var s) ? s : 0;
                var value = Cell(reader, type);

                if (at >= Csv.MaxColumns || value is null) continue;

                var text = type switch
                {
                    "s" => int.TryParse(value, CultureInfo.InvariantCulture, out var index) && index >= 0 && index < words.Count
                        ? words[index]
                        : string.Empty,
                    "b" => value == "1" ? "TRUE" : "FALSE",
                    null or "n" => Shown(value, style < formats.Count ? formats[style] : Kind.Number, epoch),
                    _ => value,
                };

                row[at] = Capped(text);
                characters += row[at].Length;

                if (characters > MaxSheetChars) throw new ValidationException(TooLarge, ErrorCodes.ImportTooLarge);
            }
        }

        return rows;
    }

    /// <summary>A row as the CSV reader would have kept it: trimmed, cut after its last filled cell, and not kept at all when blank.</summary>
    private static void Keep(List<string[]> rows, string[] row)
    {
        var last = Array.FindLastIndex(row, cell => !string.IsNullOrWhiteSpace(cell));

        if (last < 0) return;

        rows.Add(row.Take(last + 1).Select(cell => cell?.Trim() ?? string.Empty).ToArray());
    }

    /// <summary>The raw value of the cell under the reader, which is left past it.</summary>
    private static string? Cell(XmlReader reader, string? type)
    {
        if (reader.IsEmptyElement) return null;

        var depth = reader.Depth;
        string? value = null;
        System.Text.StringBuilder? inline = null;
        var standing = false;

        // Ends on the cell's own closing tag, which the caller steps past.
        while (standing ? !reader.EOF : reader.Read())
        {
            standing = false;

            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) break;
            if (reader.NodeType != XmlNodeType.Element || reader.IsEmptyElement) continue;

            if (reader.LocalName == "v")
            {
                value = reader.ReadElementContentAsString();
                standing = true;
            }
            else if (type == "inlineStr" && reader.LocalName == "t")
            {
                inline ??= new();

                if (inline.Length <= MaxCellChars) inline.Append(Capped(reader.ReadElementContentAsString()));
                else reader.Skip();
                standing = true;
            }
            else if (reader.LocalName == "rPh")
            {
                reader.Skip();
                standing = true;
            }
        }

        return (inline?.ToString() ?? value) is { } text ? Capped(text) : null;
    }

    private static string Capped(string text) => text.Length > MaxCellChars ? text[..MaxCellChars] : text;

    /// <summary>A number the way its cell shows it: a date as a date, a length of time as hours and minutes.</summary>
    private static string Shown(string value, Kind kind, DateOnly epoch)
    {
        if (kind == Kind.Number
            || !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            || number < 0)
            return value;

        // The last day a date can be counts from this book's own start: a book
        // on the 1904 system reaches the end of the calendar four years sooner.
        if (kind == Kind.Date && number >= 1 && number <= DateOnly.MaxValue.DayNumber - epoch.DayNumber)
            return epoch.AddDays((int)Math.Floor(number)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (kind == Kind.Time || number < 1)
        {
            var minutes = (long)Math.Round(number * 24 * 60);

            return $"{minutes / 60}:{minutes % 60:00}";
        }

        return value;
    }

    /// <summary>The column of a reference like «AB12», from nought.</summary>
    private static int? Column(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;

        var column = 0;
        var letters = 0;

        foreach (var letter in reference)
        {
            if (letter is < 'A' or > 'Z') break;

            column = column * 26 + (letter - 'A' + 1);
            letters += 1;

            // Past three letters is past any sheet Excel can make.
            if (letters > 3) return null;
        }

        return letters == 0 ? null : column - 1;
    }

    private static XmlReader Open(ZipArchiveEntry entry)
    {
        // The size the archive claims is checked first, and the bytes as they
        // come out are counted anyway: the claim is the file's word for it.
        if (entry.Length > MaxPartBytes) throw new ValidationException(TooLarge, ErrorCodes.ImportTooLarge);

        return XmlReader.Create(
            new Bounded(entry.Open(), MaxPartBytes),
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = false,
                CloseInput = true,
            });
    }

    /// <summary>A stream that refuses to give more than so many bytes.</summary>
    private sealed class Bounded(Stream inner, long limit) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var got = inner.Read(buffer, offset, count);

            _read += got;

            if (_read > limit) throw new ValidationException(TooLarge, ErrorCodes.ImportTooLarge);

            return got;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();

            base.Dispose(disposing);
        }
    }
}
