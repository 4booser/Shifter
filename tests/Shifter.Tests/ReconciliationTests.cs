using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>The payout calendar and the underpayment detector.</summary>
public class ReconciliationTests
{
    private readonly FakeShifterQuery _query = new();
    private readonly ReconciliationHandler _handler;

    public ReconciliationTests()
    {
        _handler = new ReconciliationHandler(_query);
    }

    private Task<ReconciliationDto> Reconcile(string from, string to)
        => _handler.BuildAsync(
            Build.UserId, DateOnly.Parse(from), DateOnly.Parse(to), CancellationToken.None);

    private Location Monthly(int id = 1, string name = "Bar", decimal tax = 0m)
    {
        Location place = Build.Place(id, name);

        place.PayPeriod = PayPeriod.Monthly;
        place.PayDay = 1;
        place.TaxPercent = tax;

        _query.Locations.Add(place);

        return place;
    }

    private void Worked(Location place, string date, decimal rate = 100m)
    {
        _query.Days.Add(Build.WorkedDay(
            date, Build.Template(place.Id, location: place, amount: rate)));
    }

    private void Received(
        Location? place, string from, string to, decimal amount, string kind = "settlement")
    {
        _query.Payouts.Add(new Payout
        {
            UserId = Build.UserId,
            LocationId = place?.Id,
            PeriodFrom = DateOnly.Parse(from),
            PeriodTo = DateOnly.Parse(to),
            Amount = amount,
            ReceivedOn = DateOnly.Parse(to),
            Kind = kind,
        });
    }

    [Fact]
    public async Task APeriodWithNoWorkIsNotAnUnpaidPeriod()
    {
        Monthly();

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-03-31");

        Assert.Empty(result.periods);
    }

    [Fact]
    public async Task AFinishedPeriodWithNothingPaidIsOverdue()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        Assert.Equal("overdue", period.status);
        Assert.Equal(800m, period.expected);
        Assert.Equal(0m, period.paid);
        Assert.True(period.days_late > 0);
        Assert.Equal(800m, result.overdue);
    }

    [Fact]
    public async Task APaymentThatMatchesClearsThePeriod()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 800m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        Assert.Equal("paid", period.status);
        Assert.Equal(0m, period.difference);
        Assert.Equal(0m, result.overdue);
    }

    [Fact]
    public async Task ASmallDifferenceIsRoundingRatherThanAShortfall()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 799.5m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        Assert.Equal("paid", Assert.Single(result.periods).status);
        Assert.Empty(result.shortfalls);
    }

    [Fact]
    public async Task APaymentThatFallsShortIsFlagged()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 600m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        Assert.Equal("short", period.status);
        Assert.Equal(-200m, period.difference);
    }

    [Fact]
    public async Task PayingMoreThanCalculatedIsReportedToo()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 1000m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        Assert.Equal("over", Assert.Single(result.periods).status);
    }

    [Fact]
    public async Task TaxIsTakenOffBeforeComparingWithWhatArrived()
    {
        Location place = Monthly(tax: 20m);

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 640m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        // 800 gross, 160 withheld: 640 is the full payment, not a shortfall.
        Assert.Equal(640m, period.expected);
        Assert.Equal("paid", period.status);
    }

    /// <summary>One short month is an argument. Three is a pattern.</summary>
    [Fact]
    public async Task ARunOfShortMonthsAtOnePlaceIsRaised()
    {
        Location place = Monthly();

        foreach (string month in new[] { "01", "02", "03" })
        {
            Worked(place, $"2020-{month}-06");
            Received(place, $"2020-{month}-01", $"2020-{month}-28", 600m);
        }

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-03-31");

        ShortfallDto shortfall = Assert.Single(result.shortfalls);

        Assert.Equal("short", shortfall.kind);
        Assert.Equal(3, shortfall.periods);
        // Positive: the amount owed, not the direction it went.
        Assert.Equal(600m, shortfall.total_short);
        Assert.Equal(new DateOnly(2020, 1, 1), shortfall.since);
    }

    [Fact]
    public async Task MonthsWithNothingRecordedFromAPlaceThatWasNeverRecordedAreNotAShortfall()
    {
        // Somebody who simply does not write the payments down: two finished
        // months, not a single payment from the place, ever.
        Location place = Monthly(name: "Бар");

        Worked(place, "2020-01-06");
        Worked(place, "2020-02-06");

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-03-31");

        Assert.All(result.periods.Where(row => row.period_to < new DateOnly(2020, 3, 1)),
            row => Assert.Equal("overdue", row.status));
        Assert.Empty(result.shortfalls);

        // Asked to record, rather than told they were robbed.
        UnrecordedDto invite = Assert.Single(result.unrecorded);

        Assert.Equal(place.Id, invite.location_id);
        Assert.Equal("Бар", invite.location_name);
        Assert.Equal(2, invite.periods);
        Assert.Equal(new DateOnly(2020, 1, 1), invite.since);
    }

    [Fact]
    public async Task APlaceThatHasPaidBeforeAndStoppedIsNotPayingAtAll()
    {
        Location place = Monthly();

        // October was recorded in full; November and December nothing.
        Worked(place, "2019-10-07");
        Received(place, "2019-10-01", "2019-10-31", 800m);
        Worked(place, "2019-11-06");
        Worked(place, "2019-12-06");

        // Asked about the winter only: the October payment still counts as
        // the place having been recorded.
        ReconciliationDto result = await Reconcile("2019-12-01", "2020-01-31");
        ReconciliationDto wide = await Reconcile("2019-11-01", "2020-01-31");

        Assert.Empty(wide.unrecorded);

        ShortfallDto stopped = Assert.Single(wide.shortfalls);

        Assert.Equal("unpaid", stopped.kind);
        Assert.Equal(2, stopped.periods);
        Assert.Equal(1600m, stopped.total_short);

        // A single month in view is not a run either way.
        Assert.Empty(result.shortfalls);
        Assert.Empty(result.unrecorded);
    }

    [Fact]
    public async Task APaymentRecordedLongBeforeTheRangeStillCountsAsThePlacePaying()
    {
        Location place = Monthly();

        // Paid for last spring, months before anything this range reaches.
        Worked(place, "2019-03-06");
        Received(place, "2019-03-01", "2019-03-31", 800m);

        Worked(place, "2019-11-06");
        Worked(place, "2019-12-06");

        ReconciliationDto result = await Reconcile("2019-11-01", "2020-01-31");

        Assert.Empty(result.unrecorded);
        Assert.Equal("unpaid", Assert.Single(result.shortfalls).kind);
    }

    [Fact]
    public async Task AnAdvanceForALaterMonthIsNotAPlaceThatStoppedPaying()
    {
        Location place = Monthly();

        // October and November never written down; an advance for December,
        // which is still being worked. The place is paying.
        Worked(place, "2019-10-07");
        Worked(place, "2019-11-06");
        Worked(place, "2019-12-02");
        Received(place, "2019-12-01", "2019-12-31", 300m, kind: "advance");

        ReconciliationDto result = await Reconcile("2019-10-01", "2019-11-30");

        Assert.Empty(result.shortfalls);
        Assert.Equal(2, Assert.Single(result.unrecorded).periods);
    }

    [Fact]
    public async Task OneShortMonthAloneIsNotAPattern()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 600m);

        Worked(place, "2020-02-06");
        Received(place, "2020-02-01", "2020-02-29", 800m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-02-29");

        // February settled in full, so the run is broken.
        Assert.Empty(result.shortfalls);
    }

    [Fact]
    public async Task EachPlaceIsReconciledOnItsOwnCycle()
    {
        Location bar = Monthly(1, "Bar");
        Location cafe = Build.Place(2, "Cafe");

        cafe.PayPeriod = PayPeriod.Weekly;
        cafe.PayAnchor = new DateOnly(2020, 1, 6);
        _query.Locations.Add(cafe);

        Worked(bar, "2020-01-08");

        _query.Days.Add(Build.WorkedDay(
            "2020-01-09", Build.Template(2, location: cafe, amount: 100m)));

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        Assert.Contains(result.periods, row => row.location_name == "Bar");

        PayPeriodDto week = result.periods.First(row => row.location_name == "Cafe");

        // The weekly cycle anchored on the 6th covers the 6th to the 12th.
        Assert.Equal(new DateOnly(2020, 1, 6), week.period_from);
        Assert.Equal(new DateOnly(2020, 1, 12), week.period_to);
    }

    [Fact]
    public async Task APaymentWithNoPlaceOnItIsNotCreditedToOne()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(null, "2020-01-01", "2020-01-31", 800m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        // Recorded, but it cannot settle a place it was never attributed to.
        Assert.Equal(0m, Assert.Single(result.periods).paid);
    }

    [Fact]
    public async Task APeriodStillBeingWorkedIsNotChased()
    {
        // The handler answers «what is today» in Kyiv; asking UTC here made
        // this test disagree with it for the three hours before midnight —
        // exactly when this trade is at work, and when CI ran.
        DateOnly today = new AppClock().Today;

        // Payday deliberately after today, so the period around today is
        // unambiguously still running. Pinned at 1, this test asserted the
        // right thing on 364 days a year and the wrong thing on the first of
        // the month: there the period that ended yesterday really is due, and
        // saying so is the handler doing its job.
        Location place = Monthly();

        place.PayDay = today.Day == 28 ? 1 : today.Day + 1;

        Worked(place, today.ToString("yyyy-MM-dd"));

        ReconciliationDto result = await Reconcile(
            today.ToString("yyyy-MM-01"), today.ToString("yyyy-MM-dd"));

        Assert.Equal("open", Assert.Single(result.periods).status);
        Assert.Equal(0m, result.awaited);
    }

    // ==== Drawing a line under a shortfall ====

    private void Close(Location place, string periodFrom, string kind = "written-off")
        => _query.Settlements.Add(new PeriodSettlement
        {
            UserId = Build.UserId,
            LocationId = place.Id,
            PeriodFrom = DateOnly.Parse(periodFrom),
            Stream = "all",
            Kind = kind,
        });

    /// <summary>Two short months at one place: the shape a shortfall needs.</summary>
    private Location TwoShortMonths()
    {
        Location place = Monthly();

        foreach (var date in new[] { "2026-01-10", "2026-01-20", "2026-02-10", "2026-02-20" })
            Worked(place, date, rate: 100m);

        Received(place, "2026-01-01", "2026-01-31", 500m);
        Received(place, "2026-02-01", "2026-02-28", 500m);

        return place;
    }

    [Fact]
    public async Task TwoShortMonthsAreAPattern()
    {
        TwoShortMonths();

        ReconciliationDto result = await Reconcile("2026-01-01", "2026-03-31");

        Assert.Single(result.shortfalls);
        Assert.Equal(2, result.shortfalls[0].periods);
    }

    [Fact]
    public async Task AClosedMonthBreaksTheRun()
    {
        Location place = TwoShortMonths();

        // The line under February leaves one short month, which is a rounding
        // argument rather than a pattern.
        Close(place, "2026-02-01");

        ReconciliationDto result = await Reconcile("2026-01-01", "2026-03-31");

        Assert.Empty(result.shortfalls);
    }

    [Fact]
    public async Task TheArithmeticIsNotTouchedByTheLine()
    {
        Location place = TwoShortMonths();

        Close(place, "2026-02-01");

        ReconciliationDto result = await Reconcile("2026-01-01", "2026-03-31");
        PayPeriodDto february = result.periods.Single(row => row.period_from.Month == 2);

        // Still short, still says how short — it just stopped being chased.
        Assert.Equal("short", february.status);
        Assert.Equal("written-off", february.settled);
        Assert.True(february.difference < 0);
    }

    [Fact]
    public async Task AClosedPeriodStopsCountingAsOwed()
    {
        Location place = Monthly();

        Worked(place, "2026-01-10", rate: 100m);
        Close(place, "2026-01-01");

        ReconciliationDto result = await Reconcile("2026-01-01", "2026-03-31");

        Assert.Equal(0m, result.awaited);
        Assert.Equal(0m, result.overdue);
    }

    [Fact]
    public async Task AnUnclosedPeriodStillCountsAsOwed()
    {
        Location place = Monthly();

        Worked(place, "2026-01-10", rate: 100m);

        ReconciliationDto result = await Reconcile("2026-01-01", "2026-03-31");

        Assert.True(result.awaited > 0m);
    }

    // ==== Paid twice a month ====

    [Fact]
    public async Task AnAdvanceOnItsOwnIsNotAShortfall()
    {
        // Half the trade pays аванс then расчёт. On the day the month closes the
        // advance is all that has arrived, and calling that "they paid you
        // short" every month is how the word stops meaning anything.
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 300m, kind: "advance");

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        Assert.Equal("partial", period.status);
        Assert.Equal(300m, period.paid_advance);
        Assert.Equal(500m, result.awaited);
        Assert.Empty(result.shortfalls);
    }

    [Fact]
    public async Task AnAdvanceFollowedByTheSettlementClearsThePeriod()
    {
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 300m, kind: "advance");
        Received(place, "2020-01-01", "2020-01-31", 500m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        PayPeriodDto period = Assert.Single(result.periods);

        Assert.Equal("paid", period.status);
        Assert.Equal(800m, period.paid);
        Assert.Equal(300m, period.paid_advance);
        Assert.Equal(0m, result.awaited);
    }

    [Fact]
    public async Task ASettlementThatArrivesShortIsStillAShortfall()
    {
        // The advance excuses an unfinished month, not an underpaid one: once
        // the closing payment lands, the arithmetic speaks again.
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 300m, kind: "advance");
        Received(place, "2020-01-01", "2020-01-31", 200m);

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-01-31");

        Assert.Equal("short", Assert.Single(result.periods).status);
    }

    [Fact]
    public async Task AHalfPaidMonthDoesNotHideTheMonthsShortBehindIt()
    {
        // The run is read newest first and stops at the first period that came
        // out right. A half-paid current month is neither right nor wrong yet,
        // so it must step aside instead of breaking the run — otherwise every
        // pattern disappears for as long as somebody is owed a settlement.
        Location place = Monthly();

        Worked(place, "2020-01-06");
        Received(place, "2020-01-01", "2020-01-31", 700m);

        Worked(place, "2020-02-06");
        Received(place, "2020-02-01", "2020-02-29", 700m);

        Worked(place, "2020-03-06");
        Received(place, "2020-03-01", "2020-03-31", 300m, kind: "advance");

        ReconciliationDto result = await Reconcile("2020-01-01", "2020-03-31");

        ShortfallDto pattern = Assert.Single(result.shortfalls);

        Assert.Equal(2, pattern.periods);
        Assert.Equal(200m, pattern.total_short);
    }

    // ==== Periods that are not calendar months ====

    private Location PaidOn(int payDay)
    {
        Location place = Monthly();

        place.PayDay = payDay;

        return place;
    }

    private static Shift Wage(
        Location place, SalaryPeriod period = SalaryPeriod.Month, decimal amount = 30_000m)
        => Build.Template(place.Id, location: place, name: "Wage", period: period, amount: amount);

    private void Worked(Shift template, params string[] dates)
    {
        foreach (string date in dates)
            _query.Days.Add(Build.WorkedDay(date, template));
    }

    /// <summary>The place's take-home on the calendar for exactly these days, which is what a period's row has to say too.</summary>
    private async Task<decimal> OnTheCalendar(Location place, DateOnly from, DateOnly to)
    {
        var calendar = new DayHandler(new FakeShifterCommand(), _query);

        DaysDto days = await calendar.ListAsync(Build.UserId, from, to, CancellationToken.None);

        return days.by_location.Single(total => total.location_id == place.Id).net;
    }

    [Fact]
    public async Task AMonthlyWageIsExpectedOnceAMonthWhateverDayThePlacePaysOn()
    {
        // Paid on the 10th, so every period holds the end of one calendar
        // month and the start of the next. Each used to claim the whole wage
        // of both, and two months of work were expected to bring four wages.
        Location place = PaidOn(10);
        Shift wage = Wage(place);

        for (DateOnly date = new(2025, 10, 1); date <= new DateOnly(2025, 11, 30); date = date.AddDays(1))
        {
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            Worked(wage, date.ToString("yyyy-MM-dd"));
        }

        ReconciliationDto result = await Reconcile("2025-09-15", "2025-12-31");

        Assert.Equal(3, result.periods.Length);
        Assert.Equal(60_000m, Math.Round(result.periods.Sum(row => row.expected), 2));

        foreach (PayPeriodDto row in result.periods)
        {
            Assert.Equal(
                await OnTheCalendar(place, row.period_from, row.period_to),
                row.expected);
        }
    }

    [Fact]
    public async Task AWeeklyWageSplitByTheEndOfAMonthIsExpectedOnce()
    {
        // 2026-03-30 is a Monday: the week belongs to March for two days and
        // to April for the rest, and the wage for it is one wage.
        Location place = Monthly();

        Worked(Wage(place, SalaryPeriod.Week, 7_000m), "2026-03-31", "2026-04-01");

        ReconciliationDto result = await Reconcile("2026-03-01", "2026-04-30");

        Assert.Equal(2, result.periods.Length);
        Assert.All(result.periods, row => Assert.Equal(3_500m, row.expected));
    }

    [Fact]
    public async Task OvertimeInAWeekSplitBetweenTwoPeriodsIsExpectedAsTheCalendarCountsIt()
    {
        // 2025-04-07 is a Monday. Fourteen hours a day to the Thursday, and
        // the Thursday opens the next pay period: the week passed forty hours
        // the day before, so all of it is overtime, and a period that looked
        // only at its own days saw fourteen plain hours.
        Location place = PaidOn(10);

        Worked(
            Build.Template(place.Id, location: place, amount: 100m, start: "08:00", end: "22:00"),
            "2025-04-07", "2025-04-08", "2025-04-09", "2025-04-10");

        ReconciliationDto result = await Reconcile("2025-03-10", "2025-05-09");

        PayPeriodDto before = result.periods.Single(row => row.period_from == new DateOnly(2025, 3, 10));
        PayPeriodDto after = result.periods.Single(row => row.period_from == new DateOnly(2025, 4, 10));

        Assert.Equal(4_300m, before.expected);
        Assert.Equal(2_100m, after.expected);

        Assert.Equal(await OnTheCalendar(place, before.period_from, before.period_to), before.expected);
        Assert.Equal(await OnTheCalendar(place, after.period_from, after.period_to), after.expected);
    }

    [Fact]
    public async Task APeriodThatOpenedLongBeforeTheRangeReadsTheSameThroughANarrowOne()
    {
        // Paid on the 28th and asked about on the 27th of November: the period
        // began on the 28th of October, and October's wage is shared with days
        // at the very start of that month, eight weeks before the range.
        Location place = PaidOn(28);

        Worked(
            Wage(place),
            "2025-10-01", "2025-10-02", "2025-10-03", "2025-10-29", "2025-10-30",
            "2025-11-03", "2025-11-27", "2025-11-28");

        PayPeriodDto narrow = (await Reconcile("2025-11-27", "2025-11-27")).periods
            .Single(row => row.period_from == new DateOnly(2025, 10, 28));
        PayPeriodDto wide = (await Reconcile("2025-09-01", "2025-12-31")).periods
            .Single(row => row.period_from == new DateOnly(2025, 10, 28));

        // Two of October's five days and two of November's three.
        Assert.Equal(32_000m, wide.expected);
        Assert.Equal(wide, narrow);
    }

    [Fact]
    public async Task APeriodThatRunsLongPastTheRangeReadsTheSameThroughANarrowOne()
    {
        // Paid on the 2nd and asked about on the 2nd of November: the period
        // runs to the 1st of December, and December's wage is shared with
        // days at the very end of that month, eight weeks after the range.
        Location place = PaidOn(2);

        Worked(
            Wage(place),
            "2025-11-03", "2025-11-04", "2025-12-01", "2025-12-20", "2025-12-22");

        PayPeriodDto narrow = (await Reconcile("2025-11-02", "2025-11-02")).periods
            .Single(row => row.period_from == new DateOnly(2025, 11, 2));
        PayPeriodDto wide = (await Reconcile("2025-09-01", "2026-01-31")).periods
            .Single(row => row.period_from == new DateOnly(2025, 11, 2));

        // All of November's two days and one of December's three.
        Assert.Equal(40_000m, wide.expected);
        Assert.Equal(wide, narrow);
    }

    [Fact]
    public async Task ACommissionOnItsOwnCycleKeepsTheDaysLongBeforeTheRange()
    {
        // The wage is settled by the week and the commission by the month, on
        // the 2nd. Asked about on Monday the 1st of December, the wage's week
        // opens that day and needs nothing older than the week before it —
        // but the commission period opened on the 2nd of November, and the
        // days have to be read that far back for its sake.
        Location place = Monthly();

        place.PayPeriod = PayPeriod.Weekly;
        place.PayAnchor = new DateOnly(2025, 1, 6);
        place.SalesPayPeriod = PayPeriod.Monthly;
        place.SalesPayDay = 2;

        Shift hourly = Build.Template(place.Id, location: place, amount: 100m);

        _query.Days.Add(Build.WorkedDay(
            "2025-11-03", hourly, sales: [Build.Sale(1, quantity: 10, price: 100m, percentage: 10m)]));

        PayPeriodDto commission = (await Reconcile("2025-12-01", "2025-12-01")).periods
            .Single(row => row.stream == "commission");

        Assert.Equal(new DateOnly(2025, 11, 2), commission.period_from);
        Assert.Equal(100m, commission.expected);
    }

    [Fact]
    public async Task ThePayslipCheckNamesTheSameSumAsTheScheduleRow()
    {
        Location place = PaidOn(10);
        Shift wage = Wage(place);

        // A wage split across the boundary, and hours whose overtime depends
        // on the days before it: both figures the check used to get wrong.
        Worked(wage, "2025-10-01", "2025-10-13", "2025-10-14", "2025-11-03", "2025-11-20");

        Worked(
            Build.Template(place.Id + 1, location: place, amount: 100m, start: "08:00", end: "22:00"),
            "2025-10-06", "2025-10-07", "2025-10-08", "2025-10-10");

        PayPeriodDto row = (await Reconcile("2025-10-10", "2025-11-09")).periods
            .Single(row => row.period_from == new DateOnly(2025, 10, 10));

        PayslipCheckDto check = await _handler.CheckAsync(
            Build.UserId, place.Id, new DateOnly(2025, 10, 20), CancellationToken.None);

        // Two of October's three wage days and one of November's two, and
        // fourteen hours on the Friday, every one of them past forty.
        Assert.Equal(20_000m + 15_000m + 1_400m + 700m, row.expected);
        Assert.Equal(Math.Round(row.expected, 2), check.net);
        Assert.Equal(new DateOnly(2025, 10, 10), check.period_from);
        Assert.Equal(await OnTheCalendar(place, row.period_from, row.period_to), row.expected);
    }
}
