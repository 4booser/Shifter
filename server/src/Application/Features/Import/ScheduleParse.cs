using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shifter.Application.Features.Import;

/// <summary>One recognised line of the rota: a date, a span, what it was called.</summary>
public sealed class ParsedShiftDto
{
    [JsonPropertyName("date")] public string Date { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    /// <summary>"HH:mm", or null where the sheet gives a code and no hours for it, such as «Д» with no legend.</summary>
    [JsonPropertyName("start")] public string? Start { get; set; }

    /// <summary>"HH:mm", or null together with <see cref="Start"/>.</summary>
    [JsonPropertyName("end")] public string? End { get; set; }

    /// <summary>The date is not in the month that was asked about, but in a week at its edge the sheet also shows. A client shows it with its year and does not place it unasked.</summary>
    [JsonPropertyName("outside")] public bool Outside { get; set; }
}

public sealed class ParsedScheduleDto
{
    [JsonPropertyName("days")] public List<ParsedShiftDto> Days { get; set; } = [];
}

/// <summary>Turns whatever the model said into rows worth showing a person.</summary>
public static class ScheduleParse
{
    /// <summary>
    /// How far past either end of the month a date may lie and still be shown: a rota sheet is laid out in whole
    /// weeks, and the first and the last of them run into the months beside it. Anything further is a misread year
    /// or month, and is not offered at all.
    /// </summary>
    public const int EdgeDays = 6;

    /// <param name="year">The year the person asked about.</param>
    /// <param name="month">The month the person asked about.</param>
    public static ParsedShiftDto[] FromModelText(string text, int year, int month)
    {
        int open = text.IndexOf('{');

        if (open < 0) return [];

        // Walk to the matching close brace of the first object, string-aware
        // enough for this shape: the payload never contains braces in values.
        int depth = 0;
        int close = -1;

        for (int index = open; index < text.Length; index += 1)
        {
            if (text[index] == '{') depth += 1;
            if (text[index] == '}' && --depth == 0)
            {
                close = index;
                break;
            }
        }

        if (close < 0) return [];

        ParsedScheduleDto? parsed;

        try
        {
            parsed = JsonSerializer.Deserialize<ParsedScheduleDto>(text[open..(close + 1)]);
        }
        catch (JsonException)
        {
            return [];
        }

        if (parsed is null) return [];

        var first = new DateOnly(year, month, 1);
        var last = first.AddMonths(1).AddDays(-1);

        return parsed.Days
            .Select(row => Read(row, first, last))
            .OfType<ParsedShiftDto>()
            .GroupBy(row => row.Date)
            .Select(group => group.First())
            .OrderBy(row => row.Date)
            .ToArray();
    }

    /// <summary>
    /// One line of the model's answer as it is shown, or null where there is nothing to show.
    /// </summary>
    /// <remarks>
    /// A rota written in codes — Д, Н, В — with no legend has no hours to read, and the model is told to say so
    /// rather than guess. Such a line is still a day of work: it is kept, with its code and without hours, and the
    /// person says which of their shifts it is. Two equal edges are read the same way. 00:00–00:00 is what the model
    /// writes for «no hours», and 08:00–08:00 is a day round the clock or a misread, and either way a guess at the
    /// hours would be ours, not the sheet's.
    /// </remarks>
    private static ParsedShiftDto? Read(ParsedShiftDto row, DateOnly first, DateOnly last)
    {
        if (!DateOnly.TryParseExact(row.Date, "yyyy-MM-dd", out var date)) return null;

        // A year or a month misread by the model would put the row somewhere
        // nobody looked; only the weeks at the month's edges are let through.
        if (date < first.AddDays(-EdgeDays) || date > last.AddDays(EdgeDays)) return null;

        var name = (row.Name ?? "").Trim();
        var known = TimeOnly.TryParseExact(row.Start, "HH:mm", out var from)
            && TimeOnly.TryParseExact(row.End, "HH:mm", out var to)
            && from != to;

        // Neither hours nor a name: nothing a person could recognise or place.
        if (!known && name.Length == 0) return null;

        return new ParsedShiftDto
        {
            Date = row.Date,
            Name = name,
            Start = known ? row.Start : null,
            End = known ? row.End : null,
            Outside = date < first || date > last,
        };
    }

    /// <summary>The instruction the image travels with.</summary>
    public static string Prompt(string employee, int year, int month) =>
        $$"""
        This image is a work rota / shift schedule. Extract the shifts for the
        employee named "{{employee}}" (match the name loosely: initials,
        surname-only, transliteration).

        Rules:
        - Output STRICTLY one JSON object, no prose, no code fences:
          {"days":[{"date":"YYYY-MM-DD","name":"<shift label as written>","start":"HH:mm" or null,"end":"HH:mm" or null}]}
        - When the sheet shows day numbers without a month, assume {{year}}-{{month:00}}.
        - A cell like "11-22" or "11:00-22:00" means start 11:00 end 22:00.
        - Letters codes (Д/Н/В etc.) are the shift name; give times only when
          the sheet legend defines them, otherwise use null for both start and
          end to signal unknown times. Never guess the times of a code.
        - Only dates of {{year}}-{{month:00}}, plus the days of the first and
          last week when the sheet shows them in the same grid.
        - Days off, empty cells and other employees are omitted entirely.
        - If the employee cannot be found, output {"days":[]}.
        """;
}
