using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.Services;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Records;

/// <summary>How many of one kind of record the account already had, and how many the restore makes.</summary>
public sealed record RestoreTally(int Found, int Created);

/// <summary>One date of the file and whether the restore makes it or leaves the day already there.</summary>
public sealed record RestoreDay(DateOnly Date, bool Created);

/// <summary>What a restore found and made, or would make: the plan and the report are the one thing.</summary>
public sealed record RestoreReport(
    int UserId,
    bool Applied,
    RestoreTally Places,
    RestoreTally Templates,
    RestoreTally Sales,
    IReadOnlyList<RestoreDay> Days,
    /// <summary>Where the account's own record stands in for the file's and they disagree.</summary>
    IReadOnlyList<string> Notes);

/// <summary>Who the address belongs to, as far as the restore is concerned.</summary>
public enum RestorePerson
{
    Found,
    Nobody,
    SeveralPeople,
}

public sealed record RestoreOutcome(RestorePerson Person, RestoreReport? Report);

/// <summary>Whose records: by the address the person gave the app for recovering a password, or by their login.</summary>
public sealed record RestoreWho(string Value, bool ByLogin);

/// <summary>
/// Writes somebody's records back from a file of theirs, by their address and without their password, for an
/// administrator at the server. Adds and never changes: a place, template or position the account already has is used
/// as it is, and a date the account already has a day on is left exactly as it stands. So running the same file twice
/// writes nothing the second time.
/// </summary>
public sealed class RecordsRestore
{
    /// <summary>What the day's history says wrote the days made here.</summary>
    public const string Source = "restore-records";

    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;

    public RecordsRestore(ShifterDbContext db, AppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>The plan, and with <paramref name="apply"/> the records written by it, all in one transaction or not at all.</summary>
    public async Task<RestoreOutcome> RunAsync(RestoreWho who, RecordsFile file, bool apply, CancellationToken ct)
    {
        string wanted = who.Value.Trim().ToLowerInvariant();

        // Addresses are kept in lower case by everything that writes one now;
        // a row from before that is matched all the same. A login is matched
        // without regard to case as well: an administrator retyping one from a
        // letter cannot be expected to keep it. A demonstration is nobody's
        // records to put back.
        IQueryable<User> found = who.ByLogin
            ? _db.Users.Where(user => user.Login.ToLower() == wanted)
            : _db.Users.Where(user => user.Email != null && user.Email.ToLower() == wanted);

        int[] people = await found
            .AsNoTracking()
            .Where(user => user.DemoUntil == null)
            .OrderBy(user => user.Id)
            .Select(user => user.Id)
            .Take(2)
            .ToArrayAsync(ct);

        if (people.Length == 0) return new RestoreOutcome(RestorePerson.Nobody, null);

        // The address is not unique in the schema, and records written to the
        // wrong one of two people are worse than none.
        if (people.Length > 1) return new RestoreOutcome(RestorePerson.SeveralPeople, null);

        int userId = people[0];

        if (!apply) return new RestoreOutcome(RestorePerson.Found, (await PlanAsync(userId, file, ct)).Report(applied: false));

        // The context retries a dropped connection, and a transaction of one's
        // own has to be handed to it whole to be retried whole.
        RestoreReport report = await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            _db.ChangeTracker.Clear();

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // Planned inside the transaction, so what is written is what was
            // read a moment before, not what a dry run saw a minute ago.
            Plan plan = await PlanAsync(userId, file, ct);

            await WriteAsync(userId, plan, ct);

            await transaction.CommitAsync(ct);

            return plan.Report(applied: true);
        });

        return new RestoreOutcome(RestorePerson.Found, report);
    }

    /// <summary>Every key of the file resolved to the account's own record or a new one, and every date to make or leave.</summary>
    private sealed class Plan
    {
        public required int UserId { get; init; }
        public required Dictionary<string, Location> Places { get; init; }
        public required Dictionary<string, Shift> Templates { get; init; }
        public required Dictionary<string, Sales> Sales { get; init; }
        public required List<Location> NewPlaces { get; init; }
        public required List<Shift> NewTemplates { get; init; }
        public required List<Sales> NewSales { get; init; }
        public required List<(DayRecord Day, bool Create)> Days { get; init; }
        public required List<string> Notes { get; init; }

        public RestoreReport Report(bool applied) => new(
            UserId,
            applied,
            new RestoreTally(Places.Count - NewPlaces.Count, NewPlaces.Count),
            new RestoreTally(Templates.Count - NewTemplates.Count, NewTemplates.Count),
            new RestoreTally(Sales.Count - NewSales.Count, NewSales.Count),
            Days.Select(entry => new RestoreDay(entry.Day.Date, entry.Create)).ToArray(),
            Notes);
    }

    private async Task<Plan> PlanAsync(int userId, RecordsFile file, CancellationToken ct)
    {
        List<string> notes = [];

        // Archived places too: a template may stand on any place of the
        // account, and a second place of the same name beside the archived
        // one is a duplicate the person never asked for. Oldest first, so the
        // same one is found every time.
        List<Location> ownPlaces = await _db.Locations
            .Where(place => place.UserId == userId)
            .OrderBy(place => place.Id)
            .ToListAsync(ct);

        // Templates and positions only as the day panel can still use them:
        // an archived one is refused there, and so it is not found here.
        List<Shift> ownTemplates = await _db.Shifts
            .Include(shift => shift.Location)
            .Include(shift => shift.Breaks)
            .Where(shift => shift.UserId == userId && !shift.Archived)
            .OrderBy(shift => shift.Id)
            .ToListAsync(ct);

        List<Sales> ownSales = await _db.Sales
            .Where(position => position.UserId == userId && !position.Archived)
            .OrderBy(position => position.Id)
            .ToListAsync(ct);

        DateOnly[] wanted = file.Days.Select(day => day.Date).ToArray();

        HashSet<DateOnly> taken = (await _db.Days
                .AsNoTracking()
                .Where(day => day.UserId == userId && wanted.Contains(day.Date))
                .Select(day => day.Date)
                .ToListAsync(ct))
            .ToHashSet();

        Dictionary<string, Location> places = [];
        List<Location> newPlaces = [];

        foreach (PlaceRecord record in file.Places)
        {
            Location? place = ownPlaces.FirstOrDefault(own => Same(own.Name, record.Name));

            if (place is null)
            {
                place = new Location { UserId = userId, Name = record.Name, Currency = record.Currency };

                // Unsaid keeps the colour a new place starts with anyway.
                if (record.Colour is not null) place.Colour = record.Colour;

                newPlaces.Add(place);
            }
            else if (!string.Equals(place.Currency, record.Currency, StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"place \"{record.Name}\": the account's is in {Code(place.Currency)}, the file says {Code(record.Currency)}; the account's stays.");
            }

            places[record.Key] = place;
        }

        Dictionary<string, Shift> templates = [];
        List<Shift> newTemplates = [];

        foreach (TemplateRecord record in file.Templates)
        {
            Location place = places[record.Place];

            // A new place has no templates yet, whatever the names say.
            Shift? template = place.Id == 0
                ? null
                : ownTemplates.FirstOrDefault(own => own.LocationId == place.Id && Same(own.Name, record.Name));

            if (template is null)
            {
                template = new Shift
                {
                    UserId = userId,
                    Name = record.Name,
                    Location = place,
                    StartTime = record.Start,
                    EndTime = record.End,
                    SalaryPeriod = record.Period,
                    SalaryAmount = record.Amount,
                    Breaks = [],
                };

                newTemplates.Add(template);
            }
            else if (template.StartTime != record.Start || template.EndTime != record.End
                || template.SalaryPeriod != record.Period || template.SalaryAmount != record.Amount)
            {
                notes.Add($"template \"{record.Name}\" at \"{place.Name}\": the account's hours or pay differ from the file's; days take the account's.");
            }

            templates[record.Key] = template;
        }

        Dictionary<string, Sales> sales = [];
        List<Sales> newSales = [];

        foreach (SaleRecord record in file.Sales)
        {
            Sales? position = ownSales.FirstOrDefault(own => Same(own.Name, record.Name));

            if (position is null)
            {
                position = new Sales
                {
                    UserId = userId,
                    Name = record.Name,
                    Price = record.Price,
                    Percentage = record.Percentage,
                };

                newSales.Add(position);
            }
            else if (position.Price != record.Price || position.Percentage != record.Percentage)
            {
                notes.Add($"position \"{record.Name}\": the account's price or share differs from the file's; days take the account's.");
            }

            sales[record.Key] = position;
        }

        return new Plan
        {
            UserId = userId,
            Places = places,
            Templates = templates,
            Sales = sales,
            NewPlaces = newPlaces,
            NewTemplates = newTemplates,
            NewSales = newSales,
            Days = file.Days
                .OrderBy(day => day.Date)
                .Select(day => (day, !taken.Contains(day.Date)))
                .ToList(),
            Notes = notes,
        };
    }

    private async Task WriteAsync(int userId, Plan plan, CancellationToken ct)
    {
        _db.Locations.AddRange(plan.NewPlaces);
        _db.Shifts.AddRange(plan.NewTemplates);
        _db.Sales.AddRange(plan.NewSales);

        // The new templates and positions need their keys before a day can
        // point at them; inside the transaction this commits nothing yet.
        await _db.SaveChangesAsync(ct);

        // The hours a shift is paid for are real hours where its owner is.
        TimeZoneInfo zone = await UserZones.OfAsync(_db, _clock, userId, ct);

        foreach ((DayRecord record, bool create) in plan.Days)
        {
            if (!create) continue;

            Day day = NewDay(userId, record, plan, zone, _clock.UtcNow);

            _db.Days.Add(day);

            // Beside the day, in the same save: a day written with no line
            // saying where it came from is the one thing this must not leave.
            DayAudit line = DayAuditWriter.Line(userId, day, Source);

            line.At = _clock.UtcNow;

            _db.DayAudits.Add(line);
        }

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>A day as a save from the day panel makes one on an empty date.</summary>
    private static Day NewDay(int userId, DayRecord record, Plan plan, TimeZoneInfo zone, DateTime utcNow)
    {
        List<DayShift> shifts = record.Shifts
            .Select(entry =>
            {
                Shift template = plan.Templates[entry.Template];

                // The template's terms as they stand, at its hours for the
                // date, measured where the person is.
                DayShift placed = DayShift.From(template, entry.Worked, record.Date).On(record.Date, zone);

                // And the place's break rule, which a new placement takes.
                placed.BreakMinutes = placed.BreakUnder(template.Location);

                // The file says this one was not worked, and it is already
                // over. Left as it is, the automatic close would find it among
                // the last few days within a minute and pay it as worked; this
                // is the same «leave it alone» a person gives the close by
                // answering it in the day panel.
                if (!placed.Worked && template.AutoClock
                    && ShiftClock.Instant(ShiftWindow.Of(record.Date, placed).Closes, zone) <= utcNow)
                    placed.AutoClosedAtUtc = utcNow;

                return placed;
            })
            .ToList();

        // Price and share copied from the position as it is, as a save copies
        // them: repricing the catalogue later must not rewrite these days.
        List<DaySale> sales = record.Sales
            .Select(entry =>
            {
                Sales position = plan.Sales[entry.Item];

                return new DaySale
                {
                    Sales = position,
                    Quantity = entry.Quantity,
                    UnitPrice = position.Price,
                    Percentage = position.Percentage ?? 0m,
                };
            })
            .ToList();

        return new Day
        {
            UserId = userId,
            Date = record.Date,
            // One, as every new day starts: no row reads as version zero.
            Version = 1,
            Shifts = shifts,
            Sales = sales,
            Tips = record.Tips,
            // The file says nothing of cash, which a save reads as none of it.
            TipsCash = record.Tips is null ? null : 0m,
            Note = record.Note,
        };
    }

    private static bool Same(string left, string right)
        => string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string Code(string currency) => currency.Length == 0 ? "the app's currency" : currency;
}
