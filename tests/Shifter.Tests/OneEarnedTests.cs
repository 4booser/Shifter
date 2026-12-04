using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

using Xunit;

namespace Shifter.Tests;

/// <summary>"Earned" is one figure: a day's own money with its premium in it, the days' parts of overtime and the
/// period wages beside it, and every range — a week, a month, a year — the sum of its days.</summary>
public class OneEarnedTests
{
    private readonly FakeShifterQuery _query = new();

    private static AppClock ClockOn(string date)
        => new(time: new FixedTime(new DateTimeOffset(DateOnly.Parse(date).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)));

    private DayHandler Handler(string today = "2026-07-15")
        => new(new FakeShifterCommand(), _query, clock: ClockOn(today));

    private Task<DaysDto> Range(string from, string to, string today = "2026-07-15")
        => Handler(today).ListAsync(Build.UserId, DateOnly.Parse(from), DateOnly.Parse(to), CancellationToken.None);

    private static void AddsUp(DaysDto range)
    {
        Assert.Equal(
            range.total_earned,
            range.days.Sum(day => day.earned) + range.overtime_earned + range.period_earned);
        Assert.Equal(
            range.total_earned,
            range.days.Sum(day => day.earned + (day.overtime ?? 0m) + (day.salary ?? 0m)));
        Assert.Equal(range.premium_earned, range.days.Sum(day => day.premium));
        Assert.Equal(range.overtime_earned, range.days.Sum(day => day.overtime ?? 0m));
        Assert.Equal(range.period_earned, range.days.Sum(day => day.salary ?? 0m));
    }

    [Fact]
    public async Task ANightShiftAtHalfAgainIsTwelveHundredOnItsDayAndInTheMonth()
    {
        Location bar = Build.Place(1);

        bar.NightMultiplier = 1.5m;

        _query.Locations.Add(bar);

        // 22:00–06:00 at 100 an hour, every hour of it at night.
        Shift night = Build.Template(1, location: bar, name: "Ночь", amount: 100m, start: "22:00", end: "06:00");

        _query.Days.Add(Build.WorkedDay("2026-06-01", night));

        DaysDto month = await Range("2026-06-01", "2026-06-30");
        DayDto day = month.days.Single();

        Assert.Equal(1_200m, day.earned);
        Assert.Equal(400m, day.premium);
        Assert.Equal(1_200m, month.total_earned);
        AddsUp(month);
    }

    [Fact]
    public async Task APlannedNightShiftIsPlannedWithItsPremium()
    {
        Location bar = Build.Place(1);

        bar.NightMultiplier = 1.5m;

        _query.Locations.Add(bar);

        Shift night = Build.Template(1, location: bar, amount: 100m, start: "22:00", end: "06:00");

        _query.Days.Add(Build.WorkedDay("2026-07-20", night, worked: false));

        DaysDto month = await Range("2026-07-01", "2026-07-31");

        Assert.Equal(1_200m, month.days.Single().planned);
        Assert.Equal(1_200m, month.planned_earned);
    }

    /// <summary>A bar paid by the hour with nights at 1.3, Polish holidays at double, overtime past forty hours, sales,
    /// tips, tip-out and a meal; an office on a monthly salary; and a café on a weekly wage whose weeks straddle the
    /// months.</summary>
    private void World()
    {
        Location bar = Build.Place(1, "Бар", tipOutOfTips: 10m, tipOutOfSales: 2m, meal: 45m);

        bar.NightMultiplier = 1.3m;
        bar.PublicHolidayMultiplier = 2m;
        bar.HolidayCountry = "PL";

        Location office = Build.Place(2, "Офис");
        Location cafe = Build.Place(3, "Кафе");

        _query.Locations.AddRange([bar, office, cafe]);

        Shift evening = Build.Template(1, location: bar, name: "Вечер", amount: 137.5m, start: "18:00", end: "02:30");
        Shift salary = Build.Template(2, location: office, name: "Оклад", period: SalaryPeriod.Month, amount: 30_000m);
        Shift week = Build.Template(3, location: cafe, name: "Неделя", period: SalaryPeriod.Week, amount: 7_000m);

        for (DateOnly date = new(2026, 4, 1); date <= new DateOnly(2026, 6, 30); date = date.AddDays(1))
        {
            List<DayShift> shifts = [];

            // The bar five evenings a week in the first week of May, so the
            // week goes past forty hours, and Fridays and Saturdays otherwise.
            bool busyWeek = date >= new DateOnly(2026, 4, 27) && date <= new DateOnly(2026, 5, 3);

            if (date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday || busyWeek)
                shifts.Add(DayShift.From(evening, true));

            if (date.DayOfWeek == DayOfWeek.Monday)
                shifts.Add(DayShift.From(salary, true));

            // Three days a week at the café: thirds of 7 000 do not come out
            // in whole kopecks, and its weeks cross from one month into the next.
            if (date.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday or DayOfWeek.Friday)
                shifts.Add(DayShift.From(week, true));

            if (shifts.Count == 0) continue;

            bool atTheBar = shifts.Any(entry => entry.ShiftId == evening.Id);

            _query.Days.Add(new Day
            {
                UserId = Build.UserId,
                Date = date,
                Shifts = shifts,
                Tips = atTheBar ? 333.33m + date.Day : null,
                Sales = atTheBar && date.DayOfWeek == DayOfWeek.Saturday ? [Build.Sale(1, 3, 180m, 7.5m)] : null,
                Deductions = date == new DateOnly(2026, 5, 16) ? 150m : null,
            });
        }
    }

    [Fact]
    public async Task EveryPartOfAMonthIsOnItsDaysAndTheDaysAddUpToTheMonth()
    {
        World();

        foreach (var (from, to) in new[] { ("2026-04-01", "2026-04-30"), ("2026-05-01", "2026-05-31"), ("2026-06-01", "2026-06-30") })
        {
            DaysDto month = await Range(from, to);

            // Every kind of money is in the world, so the sums below are
            // sums of something.
            Assert.True(month.premium_earned > 0m);
            Assert.True(month.period_earned > 0m);
            Assert.True(month.tip_out > 0m);
            Assert.True(month.deductions > 0m);

            AddsUp(month);
        }

        DaysDto may = await Range("2026-05-01", "2026-05-31");

        Assert.True(may.overtime_earned > 0m);
        Assert.True(may.sales_earned > 0m);

        // A holiday in it: 1 May and 3 May in Poland.
        Assert.Contains(may.days, day => day.date == new DateOnly(2026, 5, 1) && day.premium > 0m);
    }

    [Fact]
    public async Task AWeekAnyWhereInTheMonthIsWhatItsDaysAddUpTo()
    {
        World();

        DaysDto may = await Range("2026-05-01", "2026-05-31");

        foreach (var (from, to) in new[] { ("2026-05-04", "2026-05-10"), ("2026-05-25", "2026-05-31"), ("2026-05-01", "2026-05-03") })
        {
            DaysDto week = await Range(from, to);

            AddsUp(week);

            var inside = may.days.Where(day => day.date >= DateOnly.Parse(from) && day.date <= DateOnly.Parse(to)).ToArray();

            // The month's own days, read for a month, say what the week says
            // read on its own: a day's parts do not depend on the range asked.
            Assert.Equal(
                week.total_earned,
                inside.Sum(day => day.earned + (day.overtime ?? 0m) + (day.salary ?? 0m)));
        }
    }

    [Fact]
    public async Task AQuarterIsItsThreeMonthsToTheKopeck()
    {
        World();

        decimal months = 0m;

        foreach (var (from, to) in new[] { ("2026-04-01", "2026-04-30"), ("2026-05-01", "2026-05-31"), ("2026-06-01", "2026-06-30") })
            months += (await Range(from, to)).total_earned;

        DaysDto quarter = await Range("2026-04-01", "2026-06-30");

        Assert.Equal(months, quarter.total_earned);
        AddsUp(quarter);
    }

    [Fact]
    public async Task ThePapersMonthsAreTheCalendarsMonths()
    {
        World();

        Day[] days = [.. _query.Days];
        Dictionary<int, Location> places = _query.Locations.ToDictionary(place => place.Id);
        DateOnly today = DateOnly.Parse("2026-07-15");

        MonthEarnings[] lines = Earnings.ByMonth(days, places, new DateOnly(2026, 4, 1), new DateOnly(2026, 6, 30), today);

        foreach (var (from, to) in new[] { ("2026-04-01", "2026-04-30"), ("2026-05-01", "2026-05-31"), ("2026-06-01", "2026-06-30") })
        {
            DaysDto month = await Range(from, to);

            Assert.Equal(month.total_earned, lines.Where(line => line.Month == from[..7]).Sum(line => line.Earned));
            Assert.Equal(month.tips_earned, lines.Where(line => line.Month == from[..7]).Sum(line => line.Tips));
        }

        // A statement opening mid-month says what the calendar says for that
        // part of the month.
        DaysDto part = await Range("2026-05-13", "2026-06-30");

        Assert.Equal(
            part.total_earned,
            Earnings.ByMonth(days, places, new DateOnly(2026, 5, 13), new DateOnly(2026, 6, 30), today).Sum(line => line.Earned));
    }

    [Fact]
    public void AWeeklyWageInThirdsIsSharedInWholeKopecksThatAddUpToIt()
    {
        Shift week = Build.Template(3, period: SalaryPeriod.Week, amount: 7_000m);

        // Thursday 30 April to Saturday 2 May 2026: one ISO week, two months.
        Day[] days = [
            Build.WorkedDay("2026-04-30", week),
            Build.WorkedDay("2026-05-01", week),
            Build.WorkedDay("2026-05-02", week),
        ];

        var shares = PeriodSalary.ByDay(days, workedOnly: true);

        Assert.All(shares.Values, share => Assert.Equal(share, Kopecks.Round(share)));
        Assert.Equal(7_000m, shares.Values.Sum());

        // April's day is its third, rounded; May's two are the rest.
        Assert.Equal(2_333.33m, PeriodSalary.Total(days[..1], workedOnly: true, days));
        Assert.Equal(4_666.67m, PeriodSalary.Total(days[1..], workedOnly: true, days));
    }
}
