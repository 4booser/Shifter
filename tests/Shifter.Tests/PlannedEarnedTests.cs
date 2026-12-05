using Microsoft.Extensions.Time.Testing;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>What is still ahead in a range is never less than nothing, however the range cuts a running month.</summary>
public class PlannedEarnedTests
{
    private readonly FakeShifterQuery _query = new();
    private readonly DayHandler _handler;

    public PlannedEarnedTests()
    {
        // The 16th of March, the month half gone.
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 16, 9, 0, 0, TimeSpan.Zero));

        _handler = new DayHandler(new FakeShifterCommand(_query), _query, clock: new AppClock("UTC", time));

        Shift salaried = Build.Template(1, period: SalaryPeriod.Month, amount: 30_000m);

        // Ten shifts worked in the first half, two planned on days already
        // past and never ticked, ten still planned from today on.
        for (int day = 2; day <= 11; day++) _query.Days.Add(Build.WorkedDay($"2026-03-{day:00}", salaried));
        for (int day = 12; day <= 13; day++) _query.Days.Add(Build.WorkedDay($"2026-03-{day:00}", salaried, worked: false));
        for (int day = 16; day <= 25; day++) _query.Days.Add(Build.WorkedDay($"2026-03-{day:00}", salaried, worked: false));
    }

    private Task<DaysDto> Range(string from, string to)
        => _handler.ListAsync(Build.UserId, DateOnly.Parse(from), DateOnly.Parse(to), CancellationToken.None);

    [Theory]
    [InlineData("2026-03-01", "2026-03-10")]
    [InlineData("2026-03-01", "2026-03-15")]
    [InlineData("2026-03-05", "2026-03-20")]
    [InlineData("2026-03-12", "2026-03-13")]
    [InlineData("2026-03-16", "2026-03-31")]
    [InlineData("2026-03-01", "2026-03-31")]
    public async Task Nothing_ahead_is_below_zero(string from, string to)
        => Assert.True((await Range(from, to)).planned_earned >= 0m);

    [Fact]
    public async Task A_slice_of_worked_days_has_nothing_ahead()
    {
        // The wage over the twenty shifts worked or still to come: 1 500 each.
        DaysDto first = await Range("2026-03-01", "2026-03-10");

        Assert.Equal(13_500m, first.period_earned);
        Assert.Equal(0m, first.planned_earned);
    }

    [Fact]
    public async Task The_shifts_ahead_take_the_shares_the_earned_ones_are_divided_beside()
    {
        DaysDto month = await Range("2026-03-01", "2026-03-31");

        Assert.Equal(15_000m, month.period_earned);
        Assert.Equal(15_000m, month.planned_earned);

        // And two slices of the days ahead add up to it.
        Assert.Equal(7_500m, (await Range("2026-03-16", "2026-03-20")).planned_earned);
        Assert.Equal(7_500m, (await Range("2026-03-21", "2026-03-31")).planned_earned);
    }

    [Fact]
    public async Task A_past_month_never_worked_still_has_its_whole_wage_ahead()
    {
        _query.Days.Add(Build.WorkedDay("2026-02-10", Build.Template(1, period: SalaryPeriod.Month, amount: 30_000m), worked: false));

        DaysDto february = await Range("2026-02-01", "2026-02-28");

        Assert.Equal(0m, february.period_earned);
        Assert.Equal(30_000m, february.planned_earned);
    }
}
