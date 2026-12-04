using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;
using Shifter.Domain.Payroll;

using Xunit;

namespace Shifter.Tests;

/// <summary>A monthly wage in a month still being worked: shared over the shifts worked and the shifts still ahead.</summary>
public class RunningMonthSalaryTests
{
    private readonly FakeShifterQuery _query = new();

    private static AppClock ClockOn(string date)
        => new(time: new FixedTime(new DateTimeOffset(DateOnly.Parse(date).ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero)));

    private static Shift Monthly(Location? place = null, decimal wage = 20_000m)
        => Build.Template(1, location: place, period: SalaryPeriod.Month, amount: wage);

    /// <summary>March 2026: five shifts worked on the 2nd–6th, three planned on the 9th–11th and never worked, fifteen planned on the 16th–30th.</summary>
    private static Day[] March(Shift template)
    {
        List<Day> days = [];

        foreach (int day in new[] { 2, 3, 4, 5, 6 })
            days.Add(Build.WorkedDay($"2026-03-{day:00}", template));

        foreach (int day in new[] { 9, 10, 11 })
            days.Add(Build.WorkedDay($"2026-03-{day:00}", template, worked: false));

        for (int day = 16; day <= 30; day++)
            days.Add(Build.WorkedDay($"2026-03-{day:00}", template, worked: false));

        return [.. days];
    }

    [Fact]
    public void InARunningMonthAWorkedDayIsWorthItsShareOfEveryShiftStillInTheMonth()
    {
        Day[] march = March(Monthly());

        // On the 14th: five worked and fifteen still ahead. The three missed
        // on the 9th–11th are part of nobody's month any more.
        decimal earned = PeriodSalary.Total(march, workedOnly: true, today: DateOnly.Parse("2026-03-14"));

        Assert.Equal(5 * 20_000m / 20, earned);

        // The planned reading, over every shift, is the whole wage still, so
        // the whole wage less what is earned is what is still ahead.
        decimal all = PeriodSalary.Total(march, workedOnly: false, today: DateOnly.Parse("2026-03-14"));

        Assert.Equal(20_000m, Kopecks.Round(all));
    }

    [Fact]
    public void AFinishedMonthIsSharedBetweenItsWorkedDaysAsBefore()
    {
        Day[] march = March(Monthly());

        decimal closed = PeriodSalary.Total(march, workedOnly: true, today: DateOnly.Parse("2026-04-10"));
        decimal unchanged = PeriodSalary.Total(march, workedOnly: true);

        Assert.Equal(20_000m, closed);
        Assert.Equal(unchanged, closed);
    }

    [Fact]
    public void TheShareOfOneDayDoesNotDependOnTheRangeAsked()
    {
        Day[] march = March(Monthly());
        DateOnly today = DateOnly.Parse("2026-03-14");

        decimal firstTwo = PeriodSalary.Total(march[..2], workedOnly: true, march, today);

        Assert.Equal(2 * 20_000m / 20, firstTwo);
    }

    [Fact]
    public async Task TheCalendarOnTheFourteenthShowsFiveTwentiethsEarnedAndTheRestPlanned()
    {
        foreach (Day day in March(Monthly()))
            _query.Days.Add(day);

        DayHandler handler = new(new FakeShifterCommand(), _query, clock: ClockOn("2026-03-14"));

        DaysDto month = await handler.ListAsync(
            Build.UserId, DateOnly.Parse("2026-03-01"), DateOnly.Parse("2026-03-31"), CancellationToken.None);

        Assert.Equal(5_000m, month.period_earned);
        Assert.Equal(5_000m, month.total_earned);
        Assert.Equal(15_000m, month.planned_earned);
    }

    [Fact]
    public async Task APayPeriodReachingIntoTheRunningMonthTakesOnlyItsShareOfIt()
    {
        // Paid on the 10th for the 10th to the 9th, thirty thousand a month,
        // and asked on the 10th of December: November is finished, December
        // has seven shifts worked and sixteen still ahead.
        Location place = Build.Place(1);

        place.PayPeriod = PayPeriod.Monthly;
        place.PayDay = 10;

        _query.Locations.Add(place);

        Shift wage = Monthly(place, 30_000m);
        int novemberWorked = 0;
        int novemberInPeriod = 0;

        for (DateOnly date = new(2025, 11, 1); date <= new DateOnly(2025, 12, 31); date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            bool worked = date < new DateOnly(2025, 12, 10);

            _query.Days.Add(Build.WorkedDay(date.ToString("yyyy-MM-dd"), wage, worked: worked));

            if (date.Month == 11)
            {
                novemberWorked += 1;

                if (date.Day >= 10) novemberInPeriod += 1;
            }
        }

        ReconciliationHandler handler = new(_query, ClockOn("2025-12-10"));

        ReconciliationDto wide = await handler.BuildAsync(
            Build.UserId, new DateOnly(2025, 11, 1), new DateOnly(2025, 12, 31), CancellationToken.None);
        ReconciliationDto narrow = await handler.BuildAsync(
            Build.UserId, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 9), CancellationToken.None);

        PayPeriodDto row = wide.periods.Single(period => period.period_from == new DateOnly(2025, 11, 10));

        Assert.Equal(new DateOnly(2025, 12, 9), row.period_to);

        // November's share for its days in the period, and December's seven
        // worked of twenty-three planned — not December's whole wage spread
        // over the seven.
        decimal planned = 30_000m * novemberInPeriod / novemberWorked + 30_000m * 7 / 23;

        Assert.Equal(Kopecks.Round(planned), row.expected);

        Assert.Equal(row.expected, narrow.periods.Single(period => period.period_from == row.period_from).expected);
    }
}
