using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>A run of months read once comes to what the calendar says of each month read on its own.</summary>
public class MonthlyTotalsTests
{
    private readonly FakeShifterQuery _query = new();
    private readonly DayHandler _handler;

    public MonthlyTotalsTests()
    {
        _handler = new DayHandler(new FakeShifterCommand(), _query);
    }

    /// <summary>Ten-hour days Monday to Saturday in the week of 26 October, which ends on 1 November, at a place where
    /// the week turns to overtime after forty; and a monthly wage at another place in September and October.</summary>
    private void Seed()
    {
        Location bar = Build.Place(1, overtimeAfter: 40);
        Location office = Build.Place(2, name: "Office");
        Shift long_ = Build.Template(1, location: bar, start: "10:00", end: "20:00");
        Shift salaried = Build.Template(2, location: office, period: SalaryPeriod.Month, amount: 30000m);
        Shift weekly = Build.Template(3, location: office, period: SalaryPeriod.Week, amount: 7000m);

        _query.Locations.AddRange([bar, office]);

        for (DateOnly date = new(2026, 10, 26); date <= new DateOnly(2026, 10, 31); date = date.AddDays(1))
            _query.Days.Add(Build.WorkedDay(date.ToString("yyyy-MM-dd"), long_, tips: 150m));

        _query.Days.Add(Build.WorkedDay("2026-11-01", long_, tips: 90m));
        _query.Days.Add(Build.WorkedDay("2026-11-20", long_, worked: false));

        foreach (string date in new[] { "2026-09-07", "2026-09-14", "2026-10-05", "2026-10-12" })
            _query.Days.Add(Build.WorkedDay(date, salaried, sales: [Build.Sale(1, 2, 300m, 10m)]));

        // A weekly wage for the week of Monday 28 September, which ends in October.
        foreach (string date in new[] { "2026-09-29", "2026-10-02" })
            _query.Days.Add(Build.WorkedDay(date, weekly));
    }

    private static void SameAs(DaysDto alone, MonthTotalDto month)
    {
        Assert.Equal(alone.hours, month.hours);
        Assert.Equal(alone.planned_hours, month.planned_hours);
        Assert.Equal(alone.shifts_earned, month.shifts_earned);
        Assert.Equal(alone.sales_earned, month.sales_earned);
        Assert.Equal(alone.tips_earned, month.tips_earned);
        Assert.Equal(alone.period_earned, month.period_earned);
        Assert.Equal(alone.overtime_earned, month.overtime_earned);
        Assert.Equal(alone.premium_earned, month.premium_earned);
        Assert.Equal(alone.total_earned, month.total_earned);
        Assert.Equal(alone.planned_earned, month.planned_earned);
        Assert.Equal(alone.days_worked, month.days_worked);
    }

    [Fact]
    public async Task EachMonthComesToWhatTheCalendarSaysOfThatMonth()
    {
        Seed();

        MonthlyDto run = await _handler.MonthlyAsync(
            Build.UserId, new DateOnly(2026, 9, 1), new DateOnly(2026, 11, 30), CancellationToken.None);

        Assert.Equal(["2026-09", "2026-10", "2026-11"], run.months.Select(month => month.month));

        foreach (MonthTotalDto month in run.months)
        {
            SameAs(await _handler.ListAsync(Build.UserId, month.from, month.to, CancellationToken.None), month);
        }

        // The week over the turn of the month went past its threshold, and
        // each month kept its own part of the overtime rather than neither.
        Assert.True(run.months[1].overtime_earned > 0m);
        Assert.True(run.months[2].overtime_earned > 0m);
        // The monthly wage, and the weekly one for a week over the turn of
        // September counted in both months as the calendar counts it.
        Assert.True(run.months[0].period_earned > 30000m);
        Assert.True(run.months[1].period_earned > 30000m);
    }

    [Fact]
    public async Task TheDaysInBriefAreTheDaysOfTheRunAsTheCalendarReadsIt()
    {
        Seed();

        DateOnly from = new(2026, 9, 1);
        DateOnly to = new(2026, 11, 30);

        MonthlyDto run = await _handler.MonthlyAsync(Build.UserId, from, to, CancellationToken.None);
        DaysDto whole = await _handler.ListAsync(Build.UserId, from, to, CancellationToken.None);

        Assert.Equal(
            whole.days.Select(day => (day.date, day.earned, day.overtime ?? 0m, day.salary ?? 0m)),
            run.days.Select(day => (day.date, day.earned, day.overtime, day.salary)));
    }

    [Fact]
    public async Task FourYearsAreReadOnce()
    {
        Seed();

        MonthlyDto run = await _handler.MonthlyAsync(
            Build.UserId, new DateOnly(2023, 1, 1), new DateOnly(2026, 12, 31), CancellationToken.None);

        Assert.Equal(48, run.months.Length);
        Assert.Equal(1, _query.DayReads);
    }

    [Fact]
    public async Task AMonthCutByTheRunIsThatPartOfIt()
    {
        Seed();

        MonthlyDto run = await _handler.MonthlyAsync(
            Build.UserId, new DateOnly(2026, 10, 28), new DateOnly(2026, 11, 1), CancellationToken.None);

        Assert.Equal(new DateOnly(2026, 10, 28), run.months[0].from);
        Assert.Equal(new DateOnly(2026, 10, 31), run.months[0].to);
        Assert.Equal(new DateOnly(2026, 11, 1), run.months[1].from);
        Assert.Equal(new DateOnly(2026, 11, 1), run.months[1].to);

        foreach (MonthTotalDto month in run.months)
            SameAs(await _handler.ListAsync(Build.UserId, month.from, month.to, CancellationToken.None), month);
    }

    [Theory]
    [InlineData("2026-10-01", "2026-09-30")]
    [InlineData("2016-01-01", "2026-01-01")]
    [InlineData("0001-01-01", "0001-02-01")]
    [InlineData("9999-12-01", "9999-12-31")]
    public async Task ABackwardsOrRunawayRunIsTurnedDown(string from, string to)
    {
        await Assert.ThrowsAsync<Shifter.Application.Common.Exceptions.ValidationException>(() =>
            _handler.MonthlyAsync(Build.UserId, DateOnly.Parse(from), DateOnly.Parse(to), CancellationToken.None));
    }
}

/// <summary>The figures the badges are measured against.</summary>
public class BadgeFiguresTests
{
    private static readonly Shift Bar = Build.Template(1, start: "10:00", end: "18:00");

    private static Shift StartingAt(string start) => Build.Template(2, start: start, end: start == "21:00" ? "05:00" : "14:00");

    [Theory]
    [InlineData("03:59", 1, 0)]
    [InlineData("04:00", 0, 1)]
    [InlineData("06:59", 0, 1)]
    [InlineData("07:00", 0, 0)]
    [InlineData("19:59", 0, 0)]
    [InlineData("20:00", 1, 0)]
    public void NightAndEarlyAreTheHoursAShiftStartsIn(string start, int night, int early)
    {
        var figures = Of(Build.WorkedDay("2026-03-02", Build.Template(3, start: start, end: "23:00")));

        Assert.Equal(night, figures.night_shifts);
        Assert.Equal(early, figures.early_shifts);
    }

    [Fact]
    public void TipsCountTheCashPartAgainAsTheBadgeAlwaysHas()
    {
        Day day = Build.WorkedDay("2026-03-02", Bar, tips: 100m);

        day.TipsCash = 40m;

        Assert.Equal(140m, Of(day).tips);
    }

    private static BadgeFiguresDto Of(params Day[] days) => BadgeFigures.Of(days, [], []);

    [Fact]
    public void AStreakRunsAcrossConsecutiveDatesOnly()
    {
        var figures = Of(
            Build.WorkedDay("2026-03-02", Bar),
            Build.WorkedDay("2026-03-03", Bar),
            Build.WorkedDay("2026-03-04", Bar),
            // The gap resets the run.
            Build.WorkedDay("2026-03-06", Bar));

        Assert.Equal(3, figures.longest_streak);
        Assert.Equal(4, figures.shifts);
    }

    [Fact]
    public void PlannedShiftsAreNotCountedWhereShiftsAre()
    {
        var figures = Of(Build.WorkedDay("2026-03-02", Bar, worked: false));

        Assert.Equal(0, figures.shifts);
        Assert.Equal(0, figures.longest_streak);
        Assert.Equal(0, figures.weekdays_covered);
    }

    [Fact]
    public void ATwentyOneOClockStartIsNightAndASixOClockOneEarly()
    {
        var figures = Of(
            Build.WorkedDay("2026-03-02", StartingAt("21:00")),
            Build.WorkedDay("2026-03-03", StartingAt("06:00")));

        Assert.Equal(1, figures.night_shifts);
        Assert.Equal(1, figures.early_shifts);
    }

    [Fact]
    public void TheFullestWeekRunsMondayToSunday()
    {
        // 2026-03-02 is a Monday: five days that week, and the Sunday before
        // belongs to the week before.
        var figures = Of(
            new[] { "2026-03-01", "2026-03-02", "2026-03-03", "2026-03-04", "2026-03-05", "2026-03-06" }
                .Select(date => Build.WorkedDay(date, Bar))
                .ToArray());

        Assert.Equal(5, figures.fullest_week);
        Assert.Equal(6, figures.weekdays_covered);
    }

    [Fact]
    public void MoneyHoursTipsAndSalesAreTheDaysAsTheCalendarShowsThem()
    {
        var figures = BadgeFigures.Of(
            [
                Build.WorkedDay("2026-03-02", Bar, tips: 100m, sales: [Build.Sale(1, 3, 200m, 10m)]),
                Build.WorkedDay("2026-03-03", Bar, tips: 50m),
                Build.WorkedDay("2026-04-01", Bar),
            ],
            [],
            new() { [new DateOnly(2026, 3, 3)] = new(Overtime: 20m, Salary: 5m) });

        // Three eight-hour days at 100, 60 of sales, 150 of tips, and the
        // parts of the period beside the second day's own money.
        Assert.Equal(2400m + 60m + 150m + 25m, figures.earned);
        Assert.Equal(150m, figures.tips);
        Assert.Equal(3, figures.sales_units);
        Assert.Equal(8, figures.longest_day);
        Assert.Equal(16, figures.heaviest_month);
    }
}
