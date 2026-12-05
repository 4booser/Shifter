using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>A shift is paid for the hours it really lasted where its owner is: nine on the night the clocks go back,
/// seven on the night they go forward. The wall hours are only what is shown.</summary>
public class ClockChangeTests
{
    private static readonly TimeZoneInfo Kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    /// <summary>25 October 2026, 04:00 back to 03:00.</summary>
    private const string Autumn = "2026-10-24";

    /// <summary>28 March 2027, 03:00 on to 04:00.</summary>
    private const string Spring = "2027-03-27";

    private const string Ordinary = "2026-10-17";

    private static TimeSpan Between(string date, string start, string end, TimeZoneInfo? zone = null)
        => new ShiftClock(DateOnly.Parse(date), zone ?? Kyiv).Between(TimeOnly.Parse(start), TimeOnly.Parse(end));

    [Theory]
    [InlineData(Autumn, 9)]
    [InlineData(Spring, 7)]
    [InlineData(Ordinary, 8)]
    public void A_night_shift_lasts_the_hours_that_passed(string date, double hours)
        => Assert.Equal(TimeSpan.FromHours(hours), Between(date, "22:00", "06:00"));

    [Fact]
    public void Without_a_zone_the_clock_is_the_wall()
        => Assert.Equal(
            TimeSpan.FromHours(8),
            new ShiftClock(DateOnly.Parse(Autumn), null).Between(new TimeOnly(22, 0), new TimeOnly(6, 0)));

    [Fact]
    public void A_zone_with_no_change_of_the_clocks_counts_the_wall()
        => Assert.Equal(
            TimeSpan.FromHours(8),
            Between(Autumn, "22:00", "06:00", TimeZoneInfo.FindSystemTimeZoneById("Asia/Almaty")));

    [Fact]
    public void Equal_edges_are_no_time_at_all()
        => Assert.Equal(TimeSpan.Zero, Between(Autumn, "03:30", "03:30"));

    [Fact]
    public void An_edge_in_the_repeated_hour_is_its_second_pass()
    {
        // 03:30 on the autumn night happens twice; the later one is meant, so
        // a shift ending then has worked the repeated hour.
        Assert.Equal(TimeSpan.FromHours(6.5), Between(Autumn, "22:00", "03:30"));

        // And one starting then starts after it.
        Assert.Equal(TimeSpan.FromHours(4.5), Between("2026-10-25", "03:30", "08:00"));
    }

    [Fact]
    public void An_edge_in_the_skipped_hour_is_read_on_the_clock_from_before_the_jump()
    {
        // 03:30 never happens on the spring night; read as if the clock had
        // not been moved yet, it is 04:30 by the new one.
        Assert.Equal(TimeSpan.FromHours(5.5), Between(Spring, "22:00", "03:30"));
        Assert.Equal(TimeSpan.FromHours(3.5), Between("2027-03-28", "03:30", "08:00"));

        // A stretch wholly inside the skipped hour is nothing, never less.
        Assert.Equal(TimeSpan.Zero, Between("2027-03-28", "03:30", "04:00"));
    }

    [Fact]
    public void The_automatic_close_reads_an_edge_the_way_the_pay_does()
    {
        var wall = new DateTime(2026, 10, 25, 3, 30, 0);

        Assert.Equal(ShiftClock.Instant(wall, Kyiv), AppClock.ToUtc(wall, Kyiv));
    }

    [Theory]
    [InlineData(Autumn, 900)]
    [InlineData(Spring, 700)]
    [InlineData(Ordinary, 800)]
    public void The_pay_and_the_paid_hours_follow(string date, decimal pay)
    {
        var entry = new DayShift
        {
            SalaryPeriod = SalaryPeriod.Hour,
            SalaryAmount = 100m,
            StartTime = new TimeOnly(22, 0),
            EndTime = new TimeOnly(6, 0),
        }.On(DateOnly.Parse(date), Kyiv);

        Assert.Equal(pay, entry.BasePay);
        Assert.Equal((double)pay / 100, entry.PaidDuration.TotalHours);

        // What the wall says is kept for drawing the shift.
        Assert.Equal(TimeSpan.FromHours(8), entry.WallDuration);
    }

    [Theory]
    [InlineData(Autumn, 9)]
    [InlineData(Spring, 7)]
    [InlineData(Ordinary, 8)]
    public void The_night_hours_are_measured_on_the_same_clock(string date, double hours)
        => Assert.Equal(
            hours,
            PremiumCalculator.NightHours(
                new TimeOnly(22, 0), new TimeOnly(6, 0), new TimeOnly(22, 0), new TimeOnly(6, 0),
                new ShiftClock(DateOnly.Parse(date), Kyiv)));

    // ==== Through the calendar ====

    private readonly FakeShifterQuery _query = new() { Zone = Kyiv };
    private readonly FakeShifterCommand _command;
    private readonly DayHandler _handler;

    public ClockChangeTests()
    {
        _command = new FakeShifterCommand(_query);
        _handler = new DayHandler(_command, _query);
    }

    private Location Bar(decimal night = 1m)
    {
        Location bar = Build.Place(1, "Bar");

        bar.NightMultiplier = night;
        _query.Locations.Add(bar);

        return bar;
    }

    private Shift Night(Location bar)
    {
        Shift template = Build.Template(1, location: bar, amount: 100m, start: "22:00", end: "06:00");

        _query.Shifts.Add(template);

        return template;
    }

    [Theory]
    [InlineData(Autumn, 9, 900)]
    [InlineData(Spring, 7, 700)]
    [InlineData(Ordinary, 8, 800)]
    public async Task A_saved_night_comes_back_with_its_real_hours(string date, double hours, decimal earned)
    {
        Night(Bar());

        DayDto day = await _handler.SaveAsync(
            new DaySaveDto([new DayShiftSaveDto(1, true, actual_start: "22:00", actual_end: "06:00", break_minutes: 0)],
                null, null, null, null, null, null),
            Build.UserId,
            DateOnly.Parse(date),
            CancellationToken.None);

        Assert.Equal(hours, day.hours);
        Assert.Equal(earned, day.earned);
        Assert.Equal(hours, Assert.Single(day.shifts).hours);
        Assert.Equal("22:00", day.shifts[0].start_time);
        Assert.Equal("06:00", day.shifts[0].end_time);
    }

    [Theory]
    [InlineData(Autumn, 9, 900, 180)]
    [InlineData(Spring, 7, 700, 140)]
    [InlineData(Ordinary, 8, 800, 160)]
    public async Task A_range_counts_the_real_hours_and_the_night_on_them(
        string date, double hours, decimal shifts, decimal premium)
    {
        _query.Days.Add(Build.WorkedDay(date, Night(Bar(night: 1.2m))));

        DateOnly on = DateOnly.Parse(date);
        DaysDto month = await _handler.ListAsync(
            Build.UserId, new DateOnly(on.Year, on.Month, 1), on, CancellationToken.None);

        Assert.Equal(hours, month.hours);
        Assert.Equal(shifts, month.shifts_earned);
        Assert.Equal(hours, month.night_hours);
        Assert.Equal(premium, month.premium_earned);
        Assert.Equal(shifts + premium, month.total_earned);
    }

    [Fact]
    public async Task The_week_s_overtime_is_counted_on_the_real_hours()
    {
        // Five nights of eight hours to the Sunday the clocks go back: forty on
        // the wall, forty-one worked, and the hour past forty is overtime.
        Shift night = Night(Bar());

        foreach (var date in new[] { "2026-10-20", "2026-10-21", "2026-10-22", "2026-10-23", Autumn })
            _query.Days.Add(Build.WorkedDay(date, night));

        DaysDto week = await _handler.ListAsync(
            Build.UserId, DateOnly.Parse("2026-10-19"), DateOnly.Parse("2026-10-25"), CancellationToken.None);

        Assert.Equal(41, week.hours);
        Assert.Equal(1, week.overtime_hours);
        Assert.Equal(50m, week.overtime_earned);
    }
}
