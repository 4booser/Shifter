using System.Text;

namespace Shifter.Application.Features.Import;

/// <summary>A CSV reader that assumes as little as possible about the file.</summary>
public static class Csv
{
    public const int MaxRows = 5_000;
    public const int MaxColumns = 60;

    /// <summary>What a spreadsheet takes for the start of a formula, the tab and the carriage return it steps over on the way to one included.</summary>
    private const string OpensAFormula = "=+-@\t\r";

    /// <summary>
    /// A cell of words on its way out to a spreadsheet. One that opens with =,
    /// +, - or @ is worked out as a formula by whatever program opens the file,
    /// whoever typed it and whatever they meant; an apostrophe in front is how
    /// each of those programs is told the cell is text. For words only: a minus
    /// in front of a figure is the figure.
    /// </summary>
    /// <remarks>
    /// A cell that already opens with an apostrophe before such a character is
    /// marked too: the way back takes one apostrophe off, and without a second
    /// one in front a note written as '=1+1 would come back in as =1+1.
    /// </remarks>
    public static string Guarded(string text)
        => OpensLikeAFormula(text) || (text.Length > 1 && text[0] == '\'' && OpensLikeAFormula(text[1..]))
            ? $"'{text}"
            : text;

    private static bool OpensLikeAFormula(string text) => text.Length > 0 && OpensAFormula.Contains(text[0]);

    /// <summary>
    /// The same cell on its way back in. The apostrophe was the file's and not
    /// the person's, so it comes off, and a note carried out and in again is
    /// the note that was written.
    /// </summary>
    /// <remarks>Exactly the mark <see cref="Guarded"/> puts there: one apostrophe, in front of what it would have marked.</remarks>
    public static string Unguarded(string cell)
        => cell.Length > 1 && cell[0] == '\'' && Guarded(cell[1..]) != cell[1..] ? cell[1..] : cell;

    static Csv()
    {
        // The code pages Windows still saves in ship with .NET but stay off
        // until they are asked for. Asked once, here, before any file is read.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// The file's bytes as text, in the encoding it was saved in. A byte-order
    /// mark settles it. Without one the file is UTF-8 if it reads as UTF-8,
    /// and otherwise Windows-1251: what Excel on a Russian or Ukrainian
    /// Windows writes for a plain «CSV», and what a reader that assumed UTF-8
    /// turned into rows of «����» with no column it could recognise.
    /// </summary>
    /// <remarks>
    /// «Reads as UTF-8» is decided by the letters past ASCII rather than by
    /// the first byte that does not fit: a UTF-8 file with one stray byte in a
    /// note is still UTF-8 with one unreadable letter, and read as 1251 every
    /// Cyrillic word in it, the header included, would be noise. Windows-1251
    /// Cyrillic almost never forms a valid UTF-8 sequence, so a file whose
    /// sequences mostly do not fit is 1251.
    /// </remarks>
    public static string Decode(byte[] bytes)
    {
        // The mark itself comes off with the decoding, so «Дата» is not
        // «\uFEFFДата».
        if (bytes is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        var (valid, broken) = Utf8Sequences(bytes);

        return broken > valid
            ? Encoding.GetEncoding(1251).GetString(bytes)
            : Encoding.UTF8.GetString(bytes);
    }

    /// <summary>How many letters past ASCII the bytes spell in valid UTF-8, and how many bytes past ASCII do not fit it.</summary>
    private static (int Valid, int Broken) Utf8Sequences(byte[] bytes)
    {
        var valid = 0;
        var broken = 0;

        for (var index = 0; index < bytes.Length;)
        {
            var lead = bytes[index];

            if (lead < 0x80) { index += 1; continue; }

            var length = lead switch
            {
                >= 0xC2 and <= 0xDF => 2,
                >= 0xE0 and <= 0xEF => 3,
                >= 0xF0 and <= 0xF4 => 4,
                _ => 0,
            };

            var fits = length > 0 && index + length <= bytes.Length;

            for (var next = 1; fits && next < length; next += 1)
                fits = bytes[index + next] is >= 0x80 and <= 0xBF;

            if (fits)
            {
                valid += 1;
                index += length;
            }
            else
            {
                broken += 1;
                index += 1;
            }
        }

        return (valid, broken);
    }

    /// <summary>The separator this file actually uses.</summary>
    public static char Delimiter(string text)
    {
        var line = text.Split('\n', 2)[0];

        // Counted outside quotes only: "Bar, The";"12" is a semicolon file
        // with a comma in it, and counting naively calls it a comma file.
        var counts = new Dictionary<char, int> { [','] = 0, [';'] = 0, ['\t'] = 0 };
        var quoted = false;

        foreach (var letter in line)
        {
            if (letter == '"') quoted = !quoted;
            else if (!quoted && counts.ContainsKey(letter)) counts[letter] += 1;
        }

        var best = counts.MaxBy(pair => pair.Value);

        // Nothing found means one column, and a comma is the least surprising
        // thing to tell the rest of the code.
        return best.Value == 0 ? ',' : best.Key;
    }

    /// <summary>The file as a grid of trimmed strings.</summary>
    public static List<string[]> Parse(string text)
    {
        List<string[]> rows = [];

        if (string.IsNullOrWhiteSpace(text)) return rows;

        // Excel writes a byte-order mark and then the first header is called
        // "﻿Дата", which matches nothing.
        text = text.TrimStart('﻿');

        var delimiter = Delimiter(text);

        List<string> cells = [];
        var cell = new System.Text.StringBuilder();
        var quoted = false;

        for (var index = 0; index < text.Length; index += 1)
        {
            var letter = text[index];

            if (quoted)
            {
                if (letter != '"') { cell.Append(letter); continue; }

                // "" inside a quoted field is one quote, not the end of it.
                if (index + 1 < text.Length && text[index + 1] == '"')
                {
                    cell.Append('"');
                    index += 1;
                    continue;
                }

                quoted = false;
                continue;
            }

            if (letter == '"') { quoted = true; continue; }

            if (letter == delimiter)
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                continue;
            }

            if (letter is '\n' or '\r')
            {
                // \r\n is one break, and a file of empty rows is not a file of
                // rows: a trailing newline must not become a final blank row.
                if (letter == '\r' && index + 1 < text.Length && text[index + 1] == '\n') index += 1;

                cells.Add(cell.ToString().Trim());
                cell.Clear();

                if (cells.Any(value => value.Length > 0)) rows.Add([.. cells.Take(MaxColumns)]);

                cells.Clear();

                if (rows.Count >= MaxRows) return rows;

                continue;
            }

            cell.Append(letter);
        }

        cells.Add(cell.ToString().Trim());

        if (cells.Any(value => value.Length > 0)) rows.Add([.. cells.Take(MaxColumns)]);

        return rows;
    }
}
