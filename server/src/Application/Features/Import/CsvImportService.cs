using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Import;

/// <summary>A year of somebody's records, carried in from whatever they used before.</summary>
public sealed class CsvImportService
{
    private readonly ShifterDbContext _db;

    public CsvImportService(ShifterDbContext db) => _db = db;

    /// <summary>Rows shown before anybody commits to anything.</summary>
    public const int PreviewRows = 20;

    public sealed record Cell(string Date, string Hours, string Earned, string Tips, string Place, string Note)
    {
        /// <summary>The row falls on a day this person already has, which the import leaves as it is.</summary>
        public bool Taken { get; init; }
    }

    public sealed record Preview(
        string[] Header,
        Dictionary<string, int> Mapping,
        Cell[] Rows,
        int TotalRows,
        /// <summary>Rows that would be skipped, and why. Said before, not after.</summary>
        string[] Problems)
    {
        /// <summary>The dates of the file this person already has a day on, in the order the file names them.</summary>
        public DateOnly[] Taken { get; init; } = [];
    }

    /// <summary>
    /// What the file says, set against the days this person already has. The
    /// import leaves those exactly as they are, so which rows of the file they
    /// swallow is said here, before anybody commits, and not as a count after.
    /// Counted the way <see cref="ApplyAsync"/> skips: a row on a day that is
    /// there, and a row naming a date the file has named already.
    /// </summary>
    /// <param name="chosenDate">
    /// The column a person said holds the date, where the guess was not it.
    /// The days a file names are the days of that column and of no other.
    /// </param>
    public async Task<Preview> ReadAsync(int userId, string text, int? chosenDate, CancellationToken ct)
    {
        var rows = Csv.Parse(text);
        var preview = Read(rows, chosenDate);
        var dateAt = preview.Mapping["date"];

        if (dateAt < 0) return preview;

        var dates = rows.Skip(1).Select(row => CsvGuess.Date(At(row, dateAt))).ToArray();
        var named = dates.OfType<DateOnly>().Distinct().ToArray();

        var existing = (await _db.Days
                .AsNoTracking()
                .Where(day => day.UserId == userId && named.Contains(day.Date))
                .Select(day => day.Date)
                .ToListAsync(ct))
            .ToHashSet();

        HashSet<DateOnly> seen = [];
        List<DateOnly> taken = [];
        var onTaken = 0;
        var repeated = 0;

        foreach (var date in dates.OfType<DateOnly>())
        {
            var first = seen.Add(date);

            if (existing.Contains(date))
            {
                onTaken += 1;

                if (first) taken.Add(date);
            }
            else if (!first)
            {
                repeated += 1;
            }
        }

        List<string> problems = [.. preview.Problems];

        if (onTaken > 0) problems.Add($"taken:{onTaken}");
        if (repeated > 0) problems.Add($"repeated:{repeated}");

        return preview with
        {
            Rows = preview.Rows
                .Select((row, index) => row with { Taken = dates[index] is { } date && existing.Contains(date) })
                .ToArray(),
            Problems = [.. problems],
            Taken = [.. taken],
        };
    }

    private static Preview Read(List<string[]> rows, int? chosenDate)
    {
        if (rows.Count < 2)
            throw new ValidationException("The file needs a header row and at least one row of data.");

        var header = rows[0];
        var mapping = CsvGuess.Map(header);

        if (chosenDate is { } chosen && chosen >= 0 && chosen < header.Length)
            mapping["date"] = chosen;
        var body = rows.Skip(1).ToArray();

        List<string> problems = [];

        if (mapping["date"] < 0)
            problems.Add("no-date-column");

        // Counted over the whole file rather than the twenty rows shown, so
        // "42 rows will be skipped" is the truth and not a sample of it.
        var undated = mapping["date"] < 0
            ? body.Length
            : body.Count(row => CsvGuess.Date(At(row, mapping["date"])) is null);

        if (undated > 0) problems.Add($"undated:{undated}");

        return new Preview(
            header,
            mapping,
            body.Take(PreviewRows).Select(row => new Cell(
                At(row, mapping["date"]),
                At(row, mapping["hours"]),
                At(row, mapping["earned"]),
                At(row, mapping["tips"]),
                Words(row, mapping["place"]),
                Words(row, mapping["note"]))).ToArray(),
            body.Length,
            [.. problems]);
    }

    public sealed record Written(int Days, int Skipped, int Places);

    /// <summary>Writes the file, under the mapping a person confirmed.</summary>
    public async Task<Written> ApplyAsync(
        int userId,
        string text,
        Dictionary<string, int> mapping,
        TimeOnly start,
        CancellationToken ct)
    {
        var rows = Csv.Parse(text);

        if (rows.Count < 2) throw new ValidationException("Nothing to import.");
        if (!mapping.TryGetValue("date", out var dateAt) || dateAt < 0)
            throw new ValidationException("Say which column holds the date.");

        var body = rows.Skip(1).ToArray();

        var existing = await _db.Days
            .AsNoTracking()
            .Where(day => day.UserId == userId)
            .Select(day => day.Date)
            .ToListAsync(ct);

        var taken = existing.ToHashSet();

        // Grouped rather than keyed directly: two templates called "Бар" and
        // "бар" are an ordinary thing to have, and a dictionary would throw on
        // the second one and take the whole import with it.
        var templates = (await _db.Shifts
                .Where(shift => shift.UserId == userId)
                .ToArrayAsync(ct))
            .GroupBy(shift => shift.Name.ToLowerInvariant())
            .ToDictionary(group => group.Key, group => group.First());

        var made = 0;
        var skipped = 0;
        var placesMade = 0;

        foreach (var row in body)
        {
            if (CsvGuess.Date(At(row, dateAt)) is not { } date) { skipped += 1; continue; }
            if (!taken.Add(date)) { skipped += 1; continue; }

            var hours = CsvGuess.Number(At(row, Get(mapping, "hours"))) ?? 0m;
            var earned = CsvGuess.Number(At(row, Get(mapping, "earned")));
            var tips = CsvGuess.Number(At(row, Get(mapping, "tips")));
            var place = Words(row, Get(mapping, "place"));
            var note = Words(row, Get(mapping, "note"));

            // The same one bound as every other way in: a wage or tips past it
            // is a column read wrong or a broken export, and taken it would
            // swell every month and year the day is part of. Skipped and
            // counted, like a row without a date.
            if (MoneyLimits.Exceeds(earned) || MoneyLimits.Exceeds(tips)) { skipped += 1; continue; }

            var name = place.Length > 0 ? place : "Импорт";
            var key = name.ToLowerInvariant();

            if (!templates.TryGetValue(key, out var template))
            {
                template = new Shift
                {
                    UserId = userId,
                    Name = name.Length > 60 ? name[..60] : name,
                    // Paid by the day, with the day's own figure. An hourly
                    // rate worked back from wage ÷ hours would be a rate this
                    // person never agreed to, printed on every future shift.
                    SalaryPeriod = SalaryPeriod.Day,
                    SalaryAmount = 0m,
                    StartTime = start,
                    EndTime = start,
                };

                _db.Shifts.Add(template);
                templates[key] = template;
                placesMade += 1;

                // Saved per new template rather than at the end, because the
                // placement below needs an identifier and two rows naming the
                // same new venue must find the same one.
                await _db.SaveChangesAsync(ct);
            }

            var span = hours > 0m ? (double)hours : 0;
            var end = start.AddHours(span);

            _db.Days.Add(new Day
            {
                UserId = userId,
                Date = date,
                // One, as every new day starts. No row reads as version zero,
                // so a screen that still holds this date as empty would save
                // over a day left at zero and be told nothing.
                Version = 1,
                Tips = Kopecks.Round(tips),
                Note = note.Length > 0 ? note : null,
                Shifts =
                [
                    new DayShift
                    {
                        ShiftId = template.Id,
                        // The same line the app draws everywhere else: a day
                        // behind us was worked, one ahead is a plan. A file
                        // containing next month's rota would otherwise land as
                        // money already earned.
                        Worked = date <= DateOnly.FromDateTime(DateTime.UtcNow),
                        SalaryPeriod = SalaryPeriod.Day,
                        // The file's own figure, not a rate multiplied back
                        // out. Whatever the other app paid, this day paid.
                        SalaryAmount = earned ?? 0m,
                        StartTime = start,
                        EndTime = end,
                    },
                ],
            });

            made += 1;

            // Batched, or a year of days is a year of round trips.
            if (made % 200 == 0) await _db.SaveChangesAsync(ct);
        }

        await _db.SaveChangesAsync(ct);

        return new Written(made, skipped, placesMade);
    }

    private static int Get(Dictionary<string, int> mapping, string field)
        => mapping.TryGetValue(field, out var index) ? index : -1;

    private static string At(string[] row, int index)
        => index >= 0 && index < row.Length ? row[index] : string.Empty;

    /// <summary>A cell of words, without the apostrophe an export put in front of it to keep a spreadsheet from working it out.</summary>
    private static string Words(string[] row, int index) => Csv.Unguarded(At(row, index));
}
