using System.IO.Compression;
using System.Text;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Business.Services;
using Shifter.Application.Features.Import;
using Shifter.Application.Features.Rosters;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Papers;

/// <summary>The whole account, in one archive somebody can walk away with.</summary>
public sealed class TakeoutService
{
    private readonly ShifterDbContext _db;
    private readonly UserToday _today;

    public TakeoutService(ShifterDbContext db, UserToday today)
    {
        _db = db;
        _today = today;
    }

    public async Task<byte[]> BuildAsync(int userId, CancellationToken ct)
    {
        var days = await _db.Days
            .AsNoTracking()
            .Include(day => day.Shifts)!
            .ThenInclude(entry => entry.Shift)
            .Include(day => day.Sales)
            .Where(day => day.UserId == userId)
            .OrderBy(day => day.Date)
            .ToArrayAsync(ct);

        // The hours in the archive are the hours the calendar shows: real ones
        // where the person is, on the nights the clocks change too.
        var zone = await _today.ZoneAsync(userId, ct);

        foreach (var day in days) day.InZone(zone);

        var shifts = await _db.Shifts.AsNoTracking()
            .Where(shift => shift.UserId == userId).OrderBy(shift => shift.Id).ToArrayAsync(ct);
        var places = await _db.Locations.AsNoTracking()
            .Where(place => place.UserId == userId).OrderBy(place => place.Id).ToArrayAsync(ct);
        var payouts = await _db.Payouts.AsNoTracking()
            .Where(payout => payout.UserId == userId).OrderBy(payout => payout.ReceivedOn).ToArrayAsync(ct);
        var expenses = await _db.Expenses.AsNoTracking()
            .Where(expense => expense.UserId == userId).OrderBy(expense => expense.Date).ToArrayAsync(ct);
        var events = await _db.Events.AsNoTracking()
            .Where(item => item.UserId == userId).OrderBy(item => item.StartDate).ToArrayAsync(ct);
        var goals = await _db.Goals.AsNoTracking()
            .Where(goal => goal.UserId == userId).OrderBy(goal => goal.Id).ToArrayAsync(ct);
        var positions = await _db.Sales.AsNoTracking()
            .Where(position => position.UserId == userId).OrderBy(position => position.Id).ToArrayAsync(ct);
        var rosters = await _db.Rosters.AsNoTracking()
            .Include(roster => roster.People!).ThenInclude(person => person.MorePositions)
            .Include(roster => roster.Positions)
            .AsSplitQuery()
            .Where(roster => roster.UserId == userId).OrderBy(roster => roster.Id).ToArrayAsync(ct);
        var rosterShifts = (await _db.RosterShifts.AsNoTracking()
            .Where(shift => shift.Roster!.UserId == userId).OrderBy(shift => shift.Date).ToArrayAsync(ct))
            .ToLookup(shift => shift.RosterPersonId);

        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            async Task WriteAsync(string name, string content)
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);

                await using var stream = entry.Open();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(content), ct);
            }

            // The machine half: everything, once, with its links intact.
            await WriteAsync("days.json", JsonSerializer.Serialize(days.Select(day => new
            {
                date = day.Date.ToString("yyyy-MM-dd"),
                tips = day.Tips,
                tips_cash = day.TipsCash,
                tip_pool = day.TipPool,
                deductions = day.Deductions,
                deduction_reason = day.DeductionReason,
                note = day.Note,
                colour = day.Colour,
                shifts = (day.Shifts ?? []).Select(entry => new
                {
                    shift = entry.Shift?.Name,
                    worked = entry.Worked,
                    start = entry.StartTime.ToString("HH:mm"),
                    end = entry.EndTime.ToString("HH:mm"),
                    break_minutes = entry.BreakMinutes,
                    salary_period = entry.SalaryPeriod.ToString().ToLowerInvariant(),
                    salary_amount = entry.SalaryAmount,
                    revenue = entry.Revenue,
                    guests = entry.Guests,
                }),
            }), options));

            await WriteAsync("places.json", JsonSerializer.Serialize(places.Select(place => new
            {
                name = place.Name,
                address = place.Address,
                currency = place.Currency,
                pay_period = place.PayPeriod.ToString().ToLowerInvariant(),
                overtime_weekly_hours = place.OvertimeWeeklyHours,
                overtime_multiplier = place.OvertimeMultiplier,
                tax_percent = place.TaxPercent,
                meal_deduction = place.MealDeduction,
            }), options));

            await WriteAsync("shifts.json", JsonSerializer.Serialize(shifts.Select(shift => new
            {
                name = shift.Name,
                symbol = shift.Symbol,
                start = shift.StartTime.ToString("HH:mm"),
                end = shift.EndTime.ToString("HH:mm"),
                week_hours = shift.WeekHours.Select(entry => new
                {
                    weekday = entry.Weekday,
                    start = entry.StartTime.ToString("HH:mm"),
                    end = entry.EndTime.ToString("HH:mm"),
                }),
                salary_period = shift.SalaryPeriod.ToString().ToLowerInvariant(),
                salary_amount = shift.SalaryAmount,
                revenue_percent = shift.RevenuePercent,
                archived = shift.Archived,
            }), options));

            await WriteAsync("payouts.json", JsonSerializer.Serialize(payouts.Select(payout => new
            {
                received_on = payout.ReceivedOn.ToString("yyyy-MM-dd"),
                period_from = payout.PeriodFrom.ToString("yyyy-MM-dd"),
                period_to = payout.PeriodTo.ToString("yyyy-MM-dd"),
                amount = payout.Amount,
                currency = payout.Currency,
                note = payout.Note,
            }), options));

            await WriteAsync("expenses.json", JsonSerializer.Serialize(expenses.Select(expense => new
            {
                spent_on = expense.Date.ToString("yyyy-MM-dd"),
                kind = expense.Kind,
                amount = expense.Amount,
                note = expense.Note,
            }), options));

            await WriteAsync("events.json", JsonSerializer.Serialize(events.Select(item => new
            {
                from = item.StartDate.ToString("yyyy-MM-dd"),
                to = item.EndDate.ToString("yyyy-MM-dd"),
                name = item.Name,
                kind = item.Kind,
                cost = item.Cost,
            }), options));

            // The human half: the days as a spreadsheet, semicolons for the
            // Excel this part of the world actually runs, and importable back
            // through the app's own CSV door — the circle closes.
            // A running month's wage shared out to the person's own date, as
            // the calendar shares it, so the sheet's month adds up to the screen's.
            var sheet = new StringBuilder(DaysSheet(days, places, await _today.OfAsync(userId, ct)));

            await WriteAsync("goals.json", JsonSerializer.Serialize(goals.Select(goal => new
            {
                period = goal.Period.ToString().ToLowerInvariant(),
                amount = goal.Amount,
                anchor = goal.Anchor?.ToString("yyyy-MM-dd"),
                note = goal.Note,
            }), options));

            await WriteAsync("sales.json", JsonSerializer.Serialize(positions.Select(position => new
            {
                id = position.Id,
                name = position.Name,
                price = position.Price,
                percentage = position.Percentage,
                archived = position.Archived,
            }), options));

            // The link stays behind: it is a key, and an archive gets passed around.
            // A position goes by its name, as the people on it do.
            await WriteAsync("rosters.json", JsonSerializer.Serialize(rosters.Select(roster => new
            {
                title = roster.Title,
                venue_hours = Week(roster.VenueHours),
                positions = (roster.Positions ?? []).OrderBy(position => position.Id).Select(position => new
                {
                    name = position.Name,
                    hours = new
                    {
                        mode = position.HoursMode.ToString().ToLowerInvariant(),
                        start = position.StartTime?.ToString("HH:mm"),
                        end = position.EndTime?.ToString("HH:mm"),
                        week_hours = Week(position.WeekHours),
                    },
                }),
                people = (roster.People ?? []).OrderBy(person => person.Id).Select(person => new
                {
                    name = person.Name,
                    position = PositionName(roster, RosterRules.MainPosition(person)),
                    also = RosterRules.PositionIds(person).Skip(1).Select(id => PositionName(roster, id)).OfType<string>().ToArray(),
                    colour = person.Colour,
                    hours = person.StartTime is TimeOnly start && person.EndTime is TimeOnly end
                        ? new { start = start.ToString("HH:mm"), end = end.ToString("HH:mm"), week_hours = Week(person.WeekHours) }
                        : null,
                    pattern = Pattern(person),
                    shifts = rosterShifts[person.Id].Select(shift => new
                    {
                        date = shift.Date.ToString("yyyy-MM-dd"),
                        start = shift.StartTime?.ToString("HH:mm"),
                        end = shift.EndTime?.ToString("HH:mm"),
                        position = PositionName(roster, RosterRules.PositionOf(person, shift.RosterPositionId)),
                    }),
                }),
            }), options));

            await WriteAsync("days.csv", "﻿" + sheet);

            await WriteAsync("README.txt",
                "Ваш аккаунт Shifter, целиком.\r\n\r\n"
                + "JSON — для машин: все записи с настоящими датами в ISO.\r\n"
                + "days.csv — для людей: открывается экселем, импортируется обратно\r\n"
                + "в Shifter через «Перенести записи из другого приложения».\r\n\r\n"
                + $"Собрано {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC.\r\n");
        }

        return buffer.ToArray();
    }

    /// <summary>The days as a spreadsheet: a row for each shift worked, adding up to what the calendar shows for each month.</summary>
    // Each row is its own shift's pay. The place's other money that day — its
    // share of a weekly or monthly wage, overtime, premiums, sales, less
    // tip-out and deductions — sits on the first row of that place for the
    // day. The day's tips are written once, on one row of the day in the
    // currency they were counted in, and that row comes first: repeated on
    // every row of a two-shift day they added up to twice what was written
    // down, and the import, which keeps the first row of a date, would read
    // a day whose tips sat further down as a day without tips. The months
    // are reckoned as the calendar reckons them, and the odd kopeck between a
    // month and its days, from wages and overtime rounded once a month, goes
    // on the last row of the place, or of the currency for tips, so
    // "Заработано" and "Чаевые" over a month add up to what the calendar
    // shows. "Заработано" leaves the tips out: the import reads the two
    // columns as the day's pay and the day's tips.
    internal static string DaysSheet(Day[] days, Location[] places, DateOnly today)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var byId = places.ToDictionary(place => place.Id);

        string CurrencyOf(int place)
        {
            var code = byId.TryGetValue(place, out var rules) ? Money.NbuRateClient.Code(rules.Currency) : string.Empty;

            return code.Length == 0 ? "UAH" : code;
        }

        var sheet = new StringBuilder("Дата;Смена;Часы;Заработано;Чаевые;Валюта;Заметка\r\n");

        foreach (var month in days.GroupBy(day => (day.Date.Year, day.Date.Month)))
        {
            var first = new DateOnly(month.Key.Year, month.Key.Month, 1);
            var (contextFrom, contextTo) = PeriodSalary.ContextOf(first, first.AddMonths(1).AddDays(-1));
            var around = days.Where(day => day.Date >= contextFrom && day.Date <= contextTo).ToArray();

            List<Row> rows = [];

            foreach (var day in month)
            {
                var entries = day.Shifts ?? [];
                var held = LocationTotals.Of([day], byId, around, today).ToDictionary(total => total.location_id);
                HashSet<int> started = [];

                var dayStart = rows.Count;

                Row Open(int place, string name, double hours)
                {
                    var row = new Row(day, place, name, hours);

                    if (started.Add(place) && held.TryGetValue(place, out var total))
                    {
                        // The first row of the place carries the place's day
                        // less the shifts that have rows of their own.
                        var own = entries
                            .Where(entry => entry.Worked && (entry.Shift?.LocationId ?? 0) == place)
                            .Sum(entry => Kopecks.Round(entry.Pay));

                        row.Earned += total.earned - total.tips - own;
                    }

                    rows.Add(row);

                    return row;
                }

                foreach (var entry in entries.Where(entry => entry.Worked))
                {
                    Open(entry.Shift?.LocationId ?? 0, entry.Shift?.Name ?? "", Math.Round(entry.PaidDuration.TotalHours, 2))
                        .Earned += Kopecks.Round(entry.Pay);
                }

                // Money on a place with no shift worked there that day — tips
                // on a day whose shift is still marked planned — still gets
                // a row, or it would be missing from the month.
                foreach (var place in held.Keys.Where(place => !started.Contains(place)))
                {
                    var name = entries.FirstOrDefault(entry => (entry.Shift?.LocationId ?? 0) == place)?.Shift?.Name ?? "";

                    if (held[place].earned != 0m || held[place].tips != 0m) Open(place, name, 0);
                }

                // The tips of each currency on the first row of the day in it.
                // Places in one currency share the day's tips by hours, which
                // a sheet with one tips cell per day has no need to show.
                var ofDay = rows.GetRange(dayStart, rows.Count - dayStart);

                foreach (var currency in ofDay.GroupBy(row => CurrencyOf(row.Place)))
                {
                    currency.First().Tips = currency
                        .Select(row => row.Place)
                        .Distinct()
                        .Sum(place => held.TryGetValue(place, out var total) ? total.tips : 0m);
                }

                // The row with the tips first: in one currency they are on the
                // first row already; across two they all belong to one place.
                var tipped = ofDay.FindIndex(row => row.Tips != 0m);

                if (tipped > 0)
                {
                    var row = rows[dayStart + tipped];

                    rows.RemoveAt(dayStart + tipped);
                    rows.Insert(dayStart, row);
                }
            }

            // The month as the calendar shows it, and the odd kopeck its days
            // leave over on the last row of each place, and for tips, which
            // are written by currency rather than by place, of each currency.
            var monthly = LocationTotals.Of([.. month], byId, around, today);

            foreach (var total in monthly)
            {
                var last = rows.LastOrDefault(row => row.Place == total.location_id);

                if (last is null)
                {
                    last = new Row(month.Last(), total.location_id, "", 0);
                    rows.Add(last);
                }

                var mine = rows.Where(row => row.Place == total.location_id).ToArray();

                last.Earned += total.earned - total.tips - mine.Sum(row => row.Earned);
            }

            foreach (var currency in monthly.GroupBy(total => CurrencyOf(total.location_id)))
            {
                var mine = rows.Where(row => CurrencyOf(row.Place) == currency.Key).ToArray();

                mine[^1].Tips += currency.Sum(total => total.tips) - mine.Sum(row => row.Tips);
            }

            foreach (var row in rows)
            {
                var cells = new[]
                {
                    row.Day.Date.ToString("yyyy-MM-dd"),
                    TextCell(row.Name),
                    row.Hours.ToString(invariant),
                    row.Earned.ToString("0.##", invariant),
                    row.Tips.ToString("0.##", invariant),
                    CurrencyOf(row.Place),
                    TextCell(row.Day.Note ?? ""),
                };

                sheet.Append(string.Join(';', cells)).Append("\r\n");
            }
        }

        return sheet.ToString();
    }

    /// <summary>One line of the days sheet, filled in as the day and then the month are counted.</summary>
    private sealed class Row(Day day, int place, string name, double hours)
    {
        public Day Day { get; } = day;
        public int Place { get; } = place;
        public string Name { get; } = name;
        public double Hours { get; } = hours;
        public decimal Earned { get; set; }
        public decimal Tips { get; set; }
    }

    /// <summary>Weekdays and their hours with the archive's own keys. A row the release before this one wrote can hold no list at all.</summary>
    private static object[] Week(List<WeekdayHours>? week)
        => (week ?? [])
            .OrderBy(entry => entry.Weekday)
            .Select(entry => (object)new
            {
                weekday = entry.Weekday,
                start = entry.StartTime.ToString("HH:mm"),
                end = entry.EndTime.ToString("HH:mm"),
            })
            .ToArray();

    /// <summary>Null when they have no usual days.</summary>
    private static string? PositionName(Roster roster, int? id)
        => id is null ? null : roster.Positions?.FirstOrDefault(position => position.Id == id)?.Name;

    private static RosterPatternDto? Pattern(RosterPerson person)
        => RosterRules.PatternDto(person) is { kind: not "none" } pattern ? pattern : null;

    /// <summary>
    /// A cell that holds somebody's words: the name of a shift, a note. Guarded
    /// first and wrapped after, so the apostrophe sits inside the quotes where
    /// a spreadsheet looks for it. The cells of figures beside it are written
    /// as they are: nothing in a number needs either.
    /// </summary>
    public static string TextCell(string value) => Quote(Csv.Guarded(value));

    // A carriage return on its own ends a row as surely as a line feed does,
    // for the spreadsheet and for this application reading the file back.
    private static string Quote(string value)
        => value.Contains(';') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
}
