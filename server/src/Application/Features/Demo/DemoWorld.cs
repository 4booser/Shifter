using Shifter.Application.Features.Rosters;
using Shifter.Domain.Entities;
using Shifter.Domain.Entities.Enums;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Demo;

/// <summary>Half a year of somebody's work, invented.</summary>
public static class DemoWorld
{
    /// <summary>How long a demonstration account is allowed to exist.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(2);

    /// <summary>Months of history behind today. Enough for a year view to have a shape.</summary>
    private const int Months = 7;

    /// <summary>A small seeded generator: Math.Random would redraw the demo every visit.</summary>
    private sealed class Dice
    {
        private uint _state;

        public Dice(uint seed) => _state = seed == 0 ? 1 : seed;

        public double Next()
        {
            _state = unchecked(_state * 1664525 + 1013904223);

            return _state / 4294967296d;
        }

        public int Between(int low, int high) => low + (int)(Next() * (high - low + 1));
    }

    public static async Task SeedAsync(ShifterDbContext db, User user, DateOnly today, CancellationToken ct)
    {
        // Одно и то же зерно для всех: посев от идентификатора аккаунта
        // давал каждому посетителю свой год, и снимок «Твоего года» в воротах
        // расходился с эталоном на каждом прогоне.
        var dice = new Dice(20260101);

        // Two places, because one place teaches nothing about a screen whose
        // whole job is telling two apart. A café that pays by the hour twice a
        // month, and a bar that pays monthly, pools its tips and takes a meal
        // out of every shift.
        var cafe = new Location
        {
            UserId = user.Id,
            Name = "Кофейня на Прорезной",
            City = "Киев",
            Colour = "#4C6EF5",
            PayPeriod = PayPeriod.SemiMonthly,
            PayDay = 5,
            OvertimeWeeklyHours = 40,
            OvertimeMultiplier = 1.5m,
            NightMultiplier = 1m,
            HolidayCountry = "UA",
            Currency = "UAH",
            MinimumHourly = 150m,
        };

        var bar = new Location
        {
            UserId = user.Id,
            Name = "Бар «Дым»",
            City = "Киев",
            Colour = "#7048E8",
            PayPeriod = PayPeriod.Monthly,
            PayDay = 10,
            OvertimeWeeklyHours = 40,
            OvertimeMultiplier = 1.5m,
            // A bar's evening is most of the night, so the night rate is the
            // one figure on this place that actually moves the money.
            NightMultiplier = 1.3m,
            NightFrom = new TimeOnly(22, 0),
            NightTo = new TimeOnly(6, 0),
            MealDeduction = 80m,
            TipOutOfTipsPercent = 10m,
            HolidayCountry = "UA",
            Currency = "UAH",
            MinimumHourly = 150m,
            TaxPercent = 5m,
        };

        db.Locations.AddRange(cafe, bar);
        await db.SaveChangesAsync(ct);

        var morning = new Shift
        {
            UserId = user.Id,
            Name = "Утро",
            Symbol = "☕",
            Colour = "#4C6EF5",
            LocationId = cafe.Id,
            SalaryPeriod = SalaryPeriod.Hour,
            SalaryAmount = 180m,
            TipSource = TipSource.Personal,
            StartTime = new TimeOnly(8, 0),
            EndTime = new TimeOnly(16, 0),
            Breaks = [new Break { Duration = TimeSpan.FromMinutes(30) }],
        };

        var evening = new Shift
        {
            UserId = user.Id,
            Name = "Вечер",
            Symbol = "🌙",
            Colour = "#7048E8",
            PaintsDay = true,
            LocationId = bar.Id,
            SalaryPeriod = SalaryPeriod.Hour,
            SalaryAmount = 210m,
            TipSource = TipSource.Pool,
            TipPoolPercent = 35m,
            StartTime = new TimeOnly(16, 0),
            EndTime = new TimeOnly(0, 0),
            Breaks = [new Break { Duration = TimeSpan.FromMinutes(30) }],
        };

        var friday = new Shift
        {
            UserId = user.Id,
            Name = "Пятница",
            Symbol = "🔥",
            Colour = "#F76707",
            LocationId = bar.Id,
            SalaryPeriod = SalaryPeriod.Hour,
            SalaryAmount = 210m,
            TipSource = TipSource.Pool,
            TipPoolPercent = 35m,
            StartTime = new TimeOnly(18, 0),
            EndTime = new TimeOnly(3, 0),
            Breaks = [new Break { Duration = TimeSpan.FromMinutes(30) }],
        };

        db.Shifts.AddRange(morning, evening, friday);
        await db.SaveChangesAsync(ct);

        var from = today.AddMonths(-Months);
        var days = new List<Day>();

        for (var date = from; date <= today.AddDays(14); date = date.AddDays(1))
        {
            // Four or five shifts a week, and never seven: an invented week
            // that never rests reads as invented.
            var weekday = (int)date.DayOfWeek;
            var rest = weekday == 1 || (weekday == 2 && dice.Next() < 0.6);

            if (rest) continue;

            Shift shift = weekday switch
            {
                5 => friday,
                0 or 6 => evening,
                _ => dice.Next() < 0.55 ? morning : evening,
            };

            // Ahead of today is a plan, not a record. The calendar draws the
            // two differently and the difference is half of what it is for.
            bool worked = date <= today;

            decimal? tips = worked && shift.TipSource == TipSource.Personal
                ? dice.Between(120, 480)
                : null;

            // Part of the total, never beside it and never more than it. The
            // application refuses to save a day whose cash exceeds its total,
            // and this was seeding exactly that — cash on a pooled evening,
            // where the total is null. Opening the example was met by a red
            // «Cash tips cannot exceed the total.» before the visitor had
            // touched anything, which is a poor first sentence.
            decimal? cash = tips is not null && dice.Next() < 0.4
                ? Math.Round(tips.Value * (decimal)(0.2 + dice.Next() * 0.4))
                : null;

            // One roll, not two. Separate rolls gave days a reason with
            // nothing withheld and days withholding with no reason given,
            // and the second is precisely the state the app's own «без
            // причины» line exists to shame.
            bool fined = worked && dice.Next() < 0.06;

            var day = new Day
            {
                UserId = user.Id,
                Date = date,
                Tips = tips,
                TipPool = worked && shift.TipSource == TipSource.Pool ? dice.Between(900, 3_400) : null,
                TipsCash = cash,
                // A meal is the place's own rule and does not belong here.
                Deductions = fined ? 200 : null,
                DeductionReason = fined ? "late" : null,
                Shifts =
                [
                    new DayShift
                    {
                        ShiftId = shift.Id,
                        Worked = worked,
                        SalaryPeriod = shift.SalaryPeriod,
                        SalaryAmount = shift.SalaryAmount,
                        TipSource = shift.TipSource,
                        TipPoolPercent = shift.TipPoolPercent,
                        StartTime = shift.StartTime,
                        EndTime = shift.EndTime,
                        BreakMinutes = 30,
                        Zone = shift.Id == morning.Id ? ShiftZone.Hall : ShiftZone.Bar,
                        // The bar counts covers and the morning does not, so
                        // the example shows both what a counted room looks
                        // like and what «nobody counted» looks like — which
                        // is the honest pair, and the second half of it is a
                        // «·» rather than a zero.
                        Guests = worked && shift.Id != morning.Id ? dice.Between(40, 120) : null,
                        // Somebody who stays late most Fridays is the kind of
                        // fact this application exists to make visible.
                        ActualEnd = worked && shift.Id == friday.Id && dice.Next() < 0.5
                            ? shift.EndTime.AddMinutes(dice.Between(20, 70))
                            : null,
                        ActualStart = worked && shift.Id == friday.Id && dice.Next() < 0.5
                            ? shift.StartTime
                            : null,
                    },
                ],
            };

            days.Add(day);
        }

        db.Days.AddRange(days);
        await db.SaveChangesAsync(ct);

        // Payments that actually landed, up to last month. The current month
        // stays unpaid on purpose: «сколько мне должны» is the question the
        // payday screen answers, and it cannot answer it if everything is
        // settled.
        var payouts = new List<Payout>();

        for (int back = Months; back >= 1; back--)
        {
            var month = new DateOnly(today.Year, today.Month, 1).AddMonths(-back);
            var end = month.AddMonths(1).AddDays(-1);

            payouts.Add(new Payout
            {
                UserId = user.Id,
                LocationId = bar.Id,
                PeriodFrom = month,
                PeriodTo = end,
                Amount = dice.Between(14_000, 21_000),
                ReceivedOn = month.AddMonths(1).AddDays(9),
                Currency = "UAH",
            });

            payouts.Add(new Payout
            {
                UserId = user.Id,
                LocationId = cafe.Id,
                PeriodFrom = month,
                PeriodTo = month.AddDays(14),
                Amount = dice.Between(5_000, 8_000),
                ReceivedOn = month.AddDays(19),
                Currency = "UAH",
            });
        }

        db.Payouts.AddRange(payouts);

        db.Goals.Add(new Goal
        {
            UserId = user.Id,
            Period = GoalPeriod.Month,
            Amount = 32_000m,
            Note = "Аренда и курс",
        });

        await db.SaveChangesAsync(ct);

        await SeedRosterAsync(db, user, today, ct);
        await SeedGigsAsync(db, user, today, ct);
    }

    /// <summary>
    /// The bar's month for its whole crew, filled the way «Заполнить месяц»
    /// fills one, with its link on. Without it the schedule tab of the example
    /// was an empty state, and the one feature written for the person who runs
    /// the crew had nothing to show them.
    /// </summary>
    private static async Task SeedRosterAsync(ShifterDbContext db, User user, DateOnly today, CancellationToken ct)
    {
        // Tuesday to Sunday, late on the weekend; Monday the bar is shut, which
        // is the day the fill skips and the page shows as closed.
        List<WeekdayHours> venue =
        [
            .. Enumerable.Range(2, 4).Select(weekday => new WeekdayHours
            {
                Weekday = weekday, StartTime = new TimeOnly(16, 0), EndTime = new TimeOnly(2, 0),
            }),
            .. Enumerable.Range(6, 2).Select(weekday => new WeekdayHours
            {
                Weekday = weekday, StartTime = new TimeOnly(16, 0), EndTime = new TimeOnly(4, 0),
            }),
        ];

        // One of each source of hours: a position with its own, one that
        // follows the venue, and a kitchen that runs other hours on Fridays.
        var bar = new RosterPosition
        {
            Name = "Бармен",
            HoursMode = RosterHoursMode.Own,
            StartTime = new TimeOnly(17, 0),
            EndTime = new TimeOnly(2, 0),
        };

        var floor = new RosterPosition { Name = "Официант", HoursMode = RosterHoursMode.Venue };

        var kitchen = new RosterPosition
        {
            Name = "Повар",
            HoursMode = RosterHoursMode.Own,
            StartTime = new TimeOnly(15, 0),
            EndTime = new TimeOnly(23, 0),
            WeekHours = [new WeekdayHours { Weekday = 5, StartTime = new TimeOnly(15, 0), EndTime = new TimeOnly(1, 0) }],
        };

        var roster = new Roster
        {
            UserId = user.Id,
            Title = "Бар «Дым»",
            ShareSlug = GigListing.NewSlug(),
            VenueHours = venue,
            Positions = [bar, floor, kitchen],
        };

        db.Rosters.Add(roster);
        await db.SaveChangesAsync(ct);

        DateOnly first = new(today.Year, today.Month, 1);

        // Both kinds of usual days: weekdays, and cycles of days on and off in
        // step with the first of the month.
        RosterPerson Person(string name, string colour, RosterPosition position, int[]? weekdays = null, int on = 0, int off = 0)
            => new()
            {
                RosterId = roster.Id,
                Name = name,
                Colour = colour,
                RosterPositionId = position.Id,
                Position = position.Name,
                PatternWeekdays = weekdays,
                CycleOn = weekdays is null ? on : null,
                CycleOff = weekdays is null ? off : null,
                CycleFrom = weekdays is null ? first : null,
            };

        RosterPerson[] people =
        [
            Person("Аня", "#7048e8", bar, weekdays: [3, 4, 5, 6]),
            Person("Олег", "#1c7ed6", bar, on: 2, off: 2),
            Person("Марина", "#e8590c", floor, weekdays: [2, 3, 5, 6]),
            Person("Дима", "#2b8a3e", floor, on: 3, off: 2),
            Person("Света", "#c2255c", kitchen, weekdays: [2, 4, 5, 7]),
            Person("Ира", "#5f3dc4", kitchen, weekdays: [3, 6, 7]),
        ];

        db.RosterPeople.AddRange(people);
        await db.SaveChangesAsync(ct);

        // Somebody with two jobs: Олег tends the bar and waits tables too.
        RosterPerson both = people[1];

        both.MorePositions = [new RosterPersonPosition { RosterPersonId = both.Id, RosterPositionId = floor.Id, Rank = 1 }];
        await db.SaveChangesAsync(ct);

        // The whole month, the days already behind today too: the example is
        // a month somebody kept, not one started this morning.
        RosterFillPlan plan = RosterRules.PlanFill(people, [bar, floor, kitchen], venue, first, first, new HashSet<(int, DateOnly)>());

        foreach (RosterShift shift in plan.Add)
        {
            shift.RosterId = roster.Id;

            // His Wednesdays are on the floor, at the floor's hours.
            if (shift.RosterPersonId == both.Id && shift.Date.DayOfWeek == DayOfWeek.Wednesday)
            {
                var hours = RosterRules.DefaultOnWeekday(both, floor.Id, [bar, floor, kitchen], venue, RosterRules.Weekday(shift.Date));

                (shift.StartTime, shift.EndTime, shift.RosterPositionId) = (hours?.Start, hours?.End, floor.Id);
            }
        }

        db.RosterShifts.AddRange(plan.Add);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The bar looking for people of its own, so «Мои вакансии» has something in it. The board shows them to nobody but this account.</summary>
    private static async Task SeedGigsAsync(ShifterDbContext db, User user, DateOnly today, CancellationToken ct)
    {
        GigListing Gig(GigCategory category, string title, int daysAhead, int slots, decimal pay, string? details)
            => new()
            {
                OwnerUserId = user.Id,
                Venue = "Бар «Дым»",
                City = "Киев",
                Category = category,
                Title = title,
                Details = details,
                Date = today.AddDays(daysAhead),
                StartTime = new TimeOnly(18, 0),
                EndTime = new TimeOnly(2, 0),
                PayAmount = pay,
                PayPeriod = "hour",
                Slots = slots,
            };

        var permanent = Gig(GigCategory.Waiter, "Официант в постоянный состав", 0, 1, 180m, "Смены 2/2, чаевые общие.");

        permanent.Employment = GigEmployment.Permanent;
        permanent.Schedule = "2/2";

        db.GigListings.AddRange(
            Gig(GigCategory.Bartender, "Бармен на вечер", 3, 1, 230m, "Коктейльная карта, поток с 22:00."),
            Gig(GigCategory.Barback, "Помощники бармена на смену", 5, 2, 170m, null),
            permanent);

        await db.SaveChangesAsync(ct);
    }
}
