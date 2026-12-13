using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.DTOs;
using Shifter.Application.Features.Business.Services;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Import;

/// <summary>A year of somebody's records, carried in from whatever they used before.</summary>
public sealed class CsvImportService
{
    private readonly ShifterDbContext _db;
    private readonly UserToday _today;

    public CsvImportService(ShifterDbContext db, UserToday today)
    {
        _db = db;
        _today = today;
    }

    /// <summary>Rows shown before anybody commits to anything.</summary>
    public const int PreviewRows = 20;

    /// <summary>The length a template made by the import runs where the file never says how long its shifts were.</summary>
    private const int DefaultTemplateHours = 8;

    /// <summary>The old binary workbook, and a workbook under a password, which is packed the same way.</summary>
    public const string Legacy = "An old .xls workbook, or one under a password, cannot be read. Save it without a password as .xlsx or as CSV UTF-8.";

    /// <summary>
    /// A file as rows of cells, whichever way it was saved: an Excel workbook
    /// read from its first sheet, a CSV in whatever encoding Excel or anything
    /// else wrote it in.
    /// </summary>
    public static List<string[]> Grid(byte[] bytes)
    {
        if (Xlsx.IsLegacy(bytes)) throw new ValidationException(Legacy, ErrorCodes.ImportLegacy);

        return Xlsx.Is(bytes) ? Xlsx.Read(bytes) : Csv.Parse(Csv.Decode(bytes));
    }

    public sealed record Cell(string Date, string Hours, string Earned, string Tips, string Place, string Note)
    {
        /// <summary>The row falls on a day this person already has, which the import leaves as it is.</summary>
        public bool Taken { get; init; }

        /// <summary>The date as the import will write it, or null where it reads none.</summary>
        public DateOnly? Day { get; init; }

        public string Currency { get; init; } = string.Empty;

        /// <summary>Why the import will leave this row out, in the words a save of the day would have used.</summary>
        public string? Problem { get; init; }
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

        /// <summary>Which way round the dates were read.</summary>
        public DateOrder Order { get; init; }

        /// <summary>No date of the file said which way round it is written, so the person is asked.</summary>
        public bool Ambiguous { get; init; }
    }

    /// <summary>
    /// One row as the import understands it, read by one rule for the preview
    /// and for the writing, so what the preview promises is what is written.
    /// </summary>
    private sealed record Line(
        DateOnly? Date,
        decimal Hours,
        decimal? Earned,
        decimal? Tips,
        string Place,
        string? Currency,
        string Note,
        bool NoteCut,
        /// <summary>Which count of the preview the row goes to when it is left out.</summary>
        string? Reason,
        string? Problem);

    /// <summary>
    /// What the file says, set against the days this person already has. The
    /// import leaves those exactly as they are, so which rows of the file they
    /// swallow is said here, before anybody commits, and not as a count after.
    /// Counted the way <see cref="ApplyAsync"/> skips: a row the rules refuse,
    /// a row on a day that is there, and a row naming a date the file has
    /// named already.
    /// </summary>
    /// <param name="chosenDate">
    /// The column a person said holds the date, where the guess was not it.
    /// The days a file names are the days of that column and of no other.
    /// </param>
    /// <param name="chosen">
    /// The columns a person pointed at, any of them, so that what the preview
    /// says it will leave out is said of the columns that will be written.
    /// A column the file does not have is nobody's choice, and the guess stands.
    /// </param>
    /// <param name="order">Which way round a person said the dates are written, where they said.</param>
    public async Task<Preview> ReadAsync(
        int userId,
        List<string[]> rows,
        int? chosenDate,
        IReadOnlyDictionary<string, int>? chosen,
        DateOrder? order,
        CancellationToken ct)
    {
        if (rows.Count < 2)
            throw new ValidationException("The file needs a header row and at least one row of data.", ErrorCodes.ImportEmpty);

        var header = rows[0];
        var mapping = CsvGuess.Map(header);

        foreach (var (field, column) in chosen ?? new Dictionary<string, int>())
        {
            if (mapping.ContainsKey(field) && column >= -1 && column < header.Length) mapping[field] = column;
        }

        if (chosenDate is { } pointed && pointed >= 0 && pointed < header.Length)
            mapping["date"] = pointed;

        var body = rows.Skip(1).ToArray();
        var (read, ambiguous) = Ordered(body, mapping, order);
        var lines = body.Select(row => Understood(row, mapping, read)).ToArray();

        List<string> problems = [];

        if (mapping["date"] < 0) problems.Add("no-date-column");

        // Counted over the whole file rather than the twenty rows shown, so
        // "42 rows will be skipped" is the truth and not a sample of it.
        foreach (var reason in new[] { "undated", "hours", "invalid", "currency" })
        {
            var count = lines.Count(line => line.Reason == reason);

            if (count > 0) problems.Add($"{reason}:{count}");
        }

        var cut = lines.Count(line => line.Reason is null && line.NoteCut);

        if (cut > 0) problems.Add($"note-cut:{cut}");

        var named = lines.Where(line => line.Reason is null).Select(line => line.Date!.Value).Distinct().ToArray();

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

        foreach (var date in lines.Where(line => line.Reason is null).Select(line => line.Date!.Value))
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

        if (onTaken > 0) problems.Add($"taken:{onTaken}");
        if (repeated > 0) problems.Add($"repeated:{repeated}");

        return new Preview(
            header,
            mapping,
            body.Take(PreviewRows).Select((row, index) => new Cell(
                At(row, mapping["date"]),
                At(row, mapping["hours"]),
                At(row, mapping["earned"]),
                At(row, mapping["tips"]),
                Words(row, mapping["place"]),
                Words(row, mapping["note"]))
            {
                Day = lines[index].Date,
                Currency = At(row, mapping["currency"]),
                Problem = lines[index].Problem,
                Taken = lines[index].Reason is null && existing.Contains(lines[index].Date!.Value),
            }).ToArray(),
            body.Length,
            [.. problems])
        {
            Taken = [.. taken],
            Order = read,
            Ambiguous = ambiguous,
        };
    }

    public sealed record Written(int Days, int Skipped, int Places);

    /// <summary>Writes the file, under the mapping a person confirmed.</summary>
    public async Task<Written> ApplyAsync(
        int userId,
        List<string[]> rows,
        Dictionary<string, int> mapping,
        TimeOnly start,
        DateOrder? order,
        CancellationToken ct)
    {
        if (rows.Count < 2) throw new ValidationException("Nothing to import.", ErrorCodes.ImportEmpty);
        if (!mapping.TryGetValue("date", out var dateAt) || dateAt < 0)
            throw new ValidationException("Say which column holds the date.", ErrorCodes.ImportDateColumn);

        var body = rows.Skip(1).ToArray();
        var (read, _) = Ordered(body, mapping, order);
        var lines = body.Select(row => Understood(row, mapping, read)).ToArray();

        var existing = await _db.Days
            .AsNoTracking()
            .Where(day => day.UserId == userId)
            .Select(day => day.Date)
            .ToListAsync(ct);

        // Their own today, the line between worked and planned: past midnight
        // in Kyiv the date in UTC is still yesterday, and today's shift from
        // the file would land as a plan.
        DateOnly today = await _today.OfAsync(userId, ct);

        var taken = existing.ToHashSet();

        var templates = await _db.Shifts
            .Include(shift => shift.Location)
            .Where(shift => shift.UserId == userId)
            .ToListAsync(ct);

        var places = await _db.Locations
            .Where(place => place.UserId == userId)
            .ToListAsync(ct);

        var made = 0;
        var skipped = 0;
        var placesMade = 0;

        foreach (var line in lines)
        {
            if (line.Reason is not null) { skipped += 1; continue; }

            var date = line.Date!.Value;

            if (!taken.Add(date)) { skipped += 1; continue; }

            var name = line.Place.Length > 0 ? line.Place : "Импорт";
            var template = Find(templates, name, line.Currency);

            if (template is null)
            {
                // As long as the first row of the file under this name says
                // its shifts run, so the template is one the form would take
                // and painting it onto a day later gives a day of that length.
                var length = lines
                    .Where(other => other.Reason is null && Minutes(other.Hours) > 0
                        && string.Equals(other.Place.Length > 0 ? other.Place : "Импорт", name, StringComparison.OrdinalIgnoreCase)
                        && other.Currency == line.Currency)
                    .Select(other => other.Hours)
                    .FirstOrDefault(DefaultTemplateHours);

                template = new Shift
                {
                    UserId = userId,
                    Name = name,
                    Location = PlaceFor(places, userId, name, line.Currency),
                    // Paid by the day, with the day's own figure. An hourly
                    // rate worked back from wage ÷ hours would be a rate this
                    // person never agreed to, printed on every future shift.
                    SalaryPeriod = SalaryPeriod.Day,
                    SalaryAmount = 0m,
                    StartTime = start,
                    EndTime = Ended(start, length),
                };

                if (ShiftHandler.Refusal(new ShiftCreateDto(
                        template.Name, null, null,
                        template.StartTime.ToString("HH:mm"), template.EndTime.ToString("HH:mm"),
                        "day", template.SalaryAmount, 0)) is { } refusal)
                    throw new ValidationException(refusal.Message, refusal.Code);

                _db.Shifts.Add(template);
                templates.Add(template);
                placesMade += 1;

                // Saved per new template rather than at the end, because the
                // placement below needs an identifier and two rows naming the
                // same new venue must find the same one.
                await _db.SaveChangesAsync(ct);
            }

            _db.Days.Add(new Day
            {
                UserId = userId,
                Date = date,
                // One, as every new day starts. No row reads as version zero,
                // so a screen that still holds this date as empty would save
                // over a day left at zero and be told nothing.
                Version = 1,
                Tips = Kopecks.Round(line.Tips),
                Note = line.Note.Length > 0 ? line.Note : null,
                Shifts =
                [
                    new DayShift
                    {
                        ShiftId = template.Id,
                        // The same line the app draws everywhere else: a day
                        // behind us was worked, one ahead is a plan. A file
                        // containing next month's rota would otherwise land as
                        // money already earned.
                        Worked = date <= today,
                        SalaryPeriod = SalaryPeriod.Day,
                        // The file's own figure, not a rate multiplied back
                        // out. Whatever the other app paid, this day paid.
                        SalaryAmount = Kopecks.Round(line.Earned) ?? 0m,
                        StartTime = start,
                        // A row without hours has no length, rather than one
                        // made up for it.
                        EndTime = Ended(start, line.Hours),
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

    /// <summary>
    /// The order the dates are read in: the person's where they chose one,
    /// otherwise what the date column as a whole says.
    /// </summary>
    private static (DateOrder Order, bool Ambiguous) Ordered(
        string[][] body, Dictionary<string, int> mapping, DateOrder? chosen)
    {
        var dateAt = Get(mapping, "date");
        var (found, ambiguous) = CsvGuess.Order(body.Select(row => At(row, dateAt)));

        return (chosen ?? found, ambiguous);
    }

    /// <summary>
    /// The row by the rules a day and a template answer to wherever they are
    /// saved from: those of the day panel and of the template form, asked
    /// here rather than copied, so a row the app would refuse is not written
    /// by the import either. A note past the limit is cut to it and said; it
    /// is the one thing worth keeping most of rather than none of.
    /// </summary>
    private static Line Understood(string[] row, Dictionary<string, int> mapping, DateOrder order)
    {
        var date = CsvGuess.Date(At(row, Get(mapping, "date")), order);

        var note = Words(row, Get(mapping, "note")).Trim();
        var noteCut = note.Length > DayRules.NoteMaxLength;

        if (noteCut) note = note[..DayRules.NoteMaxLength].TrimEnd();

        var place = Words(row, Get(mapping, "place")).Trim();

        if (place.Length > ShiftHandler.NameLimit) place = place[..ShiftHandler.NameLimit].TrimEnd();

        var hoursText = At(row, Get(mapping, "hours"));
        var hours = hoursText.Length == 0 ? 0m : CsvGuess.Hours(hoursText);
        var earnedText = At(row, Get(mapping, "earned"));
        var earned = CsvGuess.Number(earnedText);
        var tipsText = At(row, Get(mapping, "tips"));
        var tips = CsvGuess.Number(tipsText);
        var currencyText = At(row, Get(mapping, "currency"));
        var currency = CsvGuess.Currency(currencyText);

        Line Refused(string reason, string problem)
            => new(date, hours ?? 0m, earned, tips, place, currency, note, noteCut, reason, problem);

        if (date is null) return Refused("undated", "The date is not readable.");

        if (hours is null) return Refused("hours", "The hours are not readable.");

        // Up to a day, and not a whole one, to the minute it is written at:
        // a shift that ends when it starts is a shift of no length at all.
        // Nought is a row with no length, which is how a day of tips alone
        // is written.
        if (hours < 0m || Minutes(hours.Value) >= 24 * 60) return Refused("hours", "Hours must be from 0 to under 24.");

        if ((earnedText.Length > 0 && earned is null) || (tipsText.Length > 0 && tips is null))
            return Refused("invalid", "The amount is not readable.");

        if (DayRules.Refusal(new DaySaveDto(null, null, tips, null, null, null, note)) is { } day)
            return Refused("invalid", day.Message);

        if (ShiftHandler.SalaryRefusal(earned) is { } pay)
            return Refused("invalid", pay.Message);

        if (currencyText.Length > 0 && currency is null)
            return Refused("currency", "The currency is not a code such as EUR.");

        return new Line(date, hours.Value, earned, tips, place, currency, note, noteCut, null, null);
    }

    /// <summary>
    /// The template a row goes under: one of that name, and where the row says
    /// what it was paid in, one at a place paid in that. Without the currency
    /// a shift in euros came back as one in hryvnias.
    /// </summary>
    private static Shift? Find(List<Shift> templates, string name, string? currency)
        => templates
            .Where(shift =>
                string.Equals(shift.Name, name, StringComparison.OrdinalIgnoreCase)
                && (currency is null || PaidIn(shift) == currency))
            // One still in use before one put away, where both carry the name.
            .OrderBy(shift => shift.Archived)
            .FirstOrDefault();

    /// <summary>What a template is paid in: its place's currency, and the app's own where the place names none.</summary>
    private static string PaidIn(Shift shift)
    {
        var code = Currencies.Code(shift.Location?.Currency);

        return code.Length == 0 ? Currencies.Hryvnia : code;
    }

    /// <summary>
    /// The place a new template is paid at, which only matters where the file
    /// names a currency other than the app's own. A place of that name and
    /// currency first, then the one place paid in it, and otherwise a new one
    /// under the template's name.
    /// </summary>
    private Location? PlaceFor(List<Location> places, int userId, string name, string? currency)
    {
        if (currency is null || currency == Currencies.Hryvnia) return null;

        var paid = places.Where(place => Currencies.Code(place.Currency) == currency && !place.Archived).ToArray();

        var found = paid.FirstOrDefault(place => string.Equals(place.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? (paid.Length == 1 ? paid[0] : null);

        if (found is not null) return found;

        var made = new Location { UserId = userId, Name = name, Currency = currency };

        _db.Locations.Add(made);
        places.Add(made);

        return made;
    }

    /// <summary>The end of a stretch of so many hours from the start, to the minute.</summary>
    private static TimeOnly Ended(TimeOnly start, decimal hours) => start.AddMinutes(Minutes(hours));

    private static int Minutes(decimal hours) => (int)Math.Round(hours * 60m, MidpointRounding.AwayFromZero);

    private static int Get(Dictionary<string, int> mapping, string field)
        => mapping.TryGetValue(field, out var index) ? index : -1;

    private static string At(string[] row, int index)
        => index >= 0 && index < row.Length ? row[index] : string.Empty;

    /// <summary>A cell of words, without the apostrophe an export put in front of it to keep a spreadsheet from working it out.</summary>
    private static string Words(string[] row, int index) => Csv.Unguarded(At(row, index));
}
