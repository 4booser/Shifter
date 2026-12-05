using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

public class NightHoursTests
{
    [Theory]
    // An evening shift ending before the window starts earns nothing.
    [InlineData("11:00", "19:00", 0)]
    // The classic close: 20:00–04:00 is six night hours (22:00→04:00).
    [InlineData("20:00", "04:00", 6)]
    // A shift entirely inside the window.
    [InlineData("23:00", "05:00", 6)]
    // The morning end of the window still counts.
    [InlineData("04:00", "12:00", 2)]
    // A shift that starts before the window and runs to its close.
    [InlineData("18:00", "23:30", 1.5)]
    // Around the clock: the whole window, once.
    [InlineData("12:00", "11:00", 8)]
    public void Counts_only_the_hours_inside_the_window(string start, string end, double expected)
        => Assert.Equal(
            expected,
            PremiumCalculator.NightHours(
                TimeOnly.Parse(start),
                TimeOnly.Parse(end),
                new TimeOnly(22, 0),
                new TimeOnly(6, 0)),
            3);

    [Fact]
    public void A_window_that_does_not_wrap_still_works()
        => Assert.Equal(
            2,
            PremiumCalculator.NightHours(
                new TimeOnly(10, 0),
                new TimeOnly(14, 0),
                new TimeOnly(12, 0),
                new TimeOnly(18, 0)),
            3);
}

public class PremiumExtraTests
{
    [Fact]
    public void Nothing_is_added_when_the_place_pays_no_premium()
        => Assert.Equal(0m, PremiumCalculator.Extra(6, 0, 0, 200m, nightMultiplier: 1m, holidayMultiplier: 1m));

    [Fact]
    public void Night_hours_earn_only_the_difference()
        => Assert.Equal(240m, PremiumCalculator.Extra(6, 0, 0, 200m, nightMultiplier: 1.2m, holidayMultiplier: 1m));

    [Fact]
    public void A_place_that_replaces_pays_the_holiday_on_its_hours_and_no_night_where_they_meet()
    {
        // The rule every place made before the choice keeps until its owner
        // switches it.
        // All eight hours on the holiday, six of them at night: ×2 on eight,
        // not ×2 on eight plus ×1.2 on six.
        Assert.Equal(1600m, PremiumCalculator.Extra(6, 8, 6, 200m, nightMultiplier: 1.2m, holidayMultiplier: 2m));

        // Two hours on the holiday, six night hours on an ordinary day: each
        // rule pays its own hours.
        Assert.Equal(200m + 120m, PremiumCalculator.Extra(8, 2, 2, 100m, nightMultiplier: 1.2m, holidayMultiplier: 2m));
    }

    [Fact]
    public void A_place_that_stacks_pays_the_night_on_top_of_the_holiday()
    {
        // 22:00–06:00 wholly on a holiday at ×2, nights at ×1.2, 100 an hour:
        // ×2 on all eight hours and the night premium on all eight as well,
        // both on the base rate, as the Labour Code pays it.
        Assert.Equal(960m, PremiumCalculator.Extra(8, 8, 8, 100m, nightMultiplier: 1.2m, holidayMultiplier: 2m, stack: true));

        // Two hours on the holiday, eight at night: each rule pays all its own.
        Assert.Equal(200m + 160m, PremiumCalculator.Extra(8, 2, 2, 100m, nightMultiplier: 1.2m, holidayMultiplier: 2m, stack: true));
    }

    [Fact]
    public void The_night_hours_paid_are_all_of_them_where_the_place_stacks()
    {
        Assert.Equal(8, PremiumCalculator.NightPaid(8, 8, 8, 2m, stack: true));
        Assert.Equal(0, PremiumCalculator.NightPaid(8, 8, 8, 2m, stack: false));
        Assert.Equal(6, PremiumCalculator.NightPaid(8, 2, 2, 2m, stack: false));

        // A holiday at the plain rate replaces nothing.
        Assert.Equal(8, PremiumCalculator.NightPaid(8, 8, 8, 1m, stack: false));
    }

    [Fact]
    public void A_holiday_paid_at_the_plain_rate_leaves_the_night_rule_alone()
        => Assert.Equal(160m, PremiumCalculator.Extra(8, 8, 8, 100m, nightMultiplier: 1.2m, holidayMultiplier: 1m));

    [Fact]
    public void A_shift_with_no_hourly_rate_earns_no_premium()
        => Assert.Equal(0m, PremiumCalculator.Extra(6, 8, 6, 0m, 1.5m, 2m));
}

public class HolidayHoursTests
{
    [Theory]
    // Ending at midnight before a holiday: not a minute on it.
    [InlineData("10:00", "00:00", false, true, 0)]
    // Running into a holiday at two in the morning.
    [InlineData("18:00", "02:00", false, true, 2)]
    // Running out of a holiday at six in the morning.
    [InlineData("22:00", "06:00", true, false, 2)]
    // A shift on the holiday that stays on it.
    [InlineData("10:00", "18:00", true, false, 8)]
    // Both days holidays: every hour.
    [InlineData("22:00", "06:00", true, true, 8)]
    // Around the clock, starting on the holiday.
    [InlineData("12:00", "12:00", true, false, 12)]
    public void Counts_only_the_hours_on_the_holiday(
        string start, string end, bool today, bool tomorrow, double expected)
        => Assert.Equal(
            expected,
            PremiumCalculator.HolidayHours(TimeOnly.Parse(start), TimeOnly.Parse(end), today, tomorrow),
            3);

    [Theory]
    [InlineData("18:00", "02:00", false, true, 2)]
    [InlineData("22:00", "06:00", true, false, 2)]
    [InlineData("10:00", "00:00", false, true, 0)]
    public void Night_on_the_holiday_is_where_the_window_and_the_holiday_meet(
        string start, string end, bool today, bool tomorrow, double expected)
        => Assert.Equal(
            expected,
            PremiumCalculator.NightHoursOnHoliday(
                TimeOnly.Parse(start), TimeOnly.Parse(end), new TimeOnly(22, 0), new TimeOnly(6, 0), today, tomorrow),
            3);
}

public class HolidayTests
{
    [Theory]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    public void Western_Easter_matches_the_almanac(int year, int month, int day)
        => Assert.Equal(new DateOnly(year, month, day), Holidays.GregorianEaster(year));

    [Theory]
    [InlineData(2024, 5, 5)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 12)]
    public void Orthodox_Easter_matches_the_almanac(int year, int month, int day)
        => Assert.Equal(new DateOnly(year, month, day), Holidays.JulianEaster(year));

    [Fact]
    public void Ukrainian_dates_a_bartender_would_recognise()
    {
        Assert.True(Holidays.IsPublicHoliday("UA", new DateOnly(2026, 8, 24)));  // Independence Day
        Assert.True(Holidays.IsPublicHoliday("UA", new DateOnly(2026, 12, 25))); // Christmas
        Assert.True(Holidays.IsPublicHoliday("UA", new DateOnly(2026, 4, 12)));  // Orthodox Easter
        Assert.False(Holidays.IsPublicHoliday("UA", new DateOnly(2026, 8, 25)));
    }

    [Fact]
    public void No_calendar_means_no_holidays_at_all()
    {
        Assert.False(Holidays.IsPublicHoliday("", new DateOnly(2026, 1, 1)));
        Assert.False(Holidays.IsPublicHoliday(null, new DateOnly(2026, 1, 1)));
    }

    [Fact]
    public void Every_advertised_country_actually_has_rules()
    {
        foreach (var country in Holidays.Countries)
            Assert.NotEmpty(Holidays.ForYear(country, 2026));
    }
}

public class OvertimeWatchTests
{
    [Theory]
    [InlineData(0, OvertimeWatch.Verdict.Quiet)]
    [InlineData(31.9, OvertimeWatch.Verdict.Quiet)]
    // The last fifth of the threshold is where a warning can still be acted on.
    [InlineData(32, OvertimeWatch.Verdict.Approaching)]
    [InlineData(39.5, OvertimeWatch.Verdict.Approaching)]
    // Past the line the news is no longer actionable, only arguable.
    [InlineData(40, OvertimeWatch.Verdict.Crossed)]
    [InlineData(52, OvertimeWatch.Verdict.Crossed)]
    public void The_guard_speaks_only_while_the_week_can_change(double worked, OvertimeWatch.Verdict expected)
        => Assert.Equal(expected, OvertimeWatch.Judge(worked, 40));

    [Fact]
    public void A_place_without_a_threshold_is_never_guarded()
        => Assert.Equal(OvertimeWatch.Verdict.Quiet, OvertimeWatch.Judge(80, 0));
}

