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
