using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services;
using Shifter.Domain.Entities;

using Xunit;

namespace Shifter.Tests;

/// <summary>A pay period taken apart into the lines a payslip has, the way the «check the payslip» screen reads it.</summary>
public class PayslipCheckTests
{
    private readonly FakeShifterQuery _query = new();
    private readonly ReconciliationHandler _handler;

    public PayslipCheckTests()
    {
        _handler = new ReconciliationHandler(_query);
    }

    private Location Place(
        int id = 1,
        string name = "Bar",
        decimal tipOutOfTips = 0m,
        decimal tipOutOfSales = 0m,
        decimal meal = 0m,
        decimal tax = 0m)
    {
        Location place = Build.Place(id, name, tipOutOfTips, tipOutOfSales, meal);

        place.PayPeriod = PayPeriod.Monthly;
        place.PayDay = 1;
        place.TaxPercent = tax;

        _query.Locations.Add(place);

        return place;
    }

    private static Shift Template(
        int id,
        Location place,
        SalaryPeriod period = SalaryPeriod.Hour,
        decimal amount = 100m,
        string start = "09:00",
        string end = "17:00",
        int breakMinutes = 0)
    {
        Shift shift = Build.Template(id, location: place, period: period, amount: amount, start: start, end: end);

        if (breakMinutes > 0)
            shift.Breaks = [new Break { Duration = TimeSpan.FromMinutes(breakMinutes) }];

        return shift;
    }

    private void Worked(
        string date,
        Shift[] shifts,
        decimal? tips = null,
        decimal? fine = null,
        List<DaySale>? sales = null)
    {
        _query.Days.Add(new Day
        {
            UserId = Build.UserId,
            Date = DateOnly.Parse(date),
            Shifts = shifts.Select(shift => DayShift.From(shift, worked: true)).ToList(),
            Tips = tips,
            Deductions = fine,
            Sales = sales,
        });
    }

    private Task<PayslipCheckDto> Check(Location place, string on)
        => _handler.CheckAsync(Build.UserId, place.Id, DateOnly.Parse(on), CancellationToken.None);

    private static PayslipLineDto Line(PayslipCheckDto check, string kind)
        => Assert.Single(check.lines, line => line.kind == kind);

    [Fact]
    public async Task Two_hourly_rates_in_one_period_are_two_lines_dearest_first()
    {
        var place = Place();
        var day = Template(1, place, amount: 100m);
        var evening = Template(2, place, amount: 150m, start: "18:00", end: "22:00");

        Worked("2025-03-03", [day]);
        Worked("2025-03-04", [day]);
        Worked("2025-03-05", [evening]);

        var check = await Check(place, "2025-03-15");

        Assert.Equal(new DateOnly(2025, 3, 1), check.period_from);
        Assert.Equal(new DateOnly(2025, 3, 31), check.period_to);

        var bases = check.lines.Where(line => line.kind == "base").ToArray();

        Assert.Equal(2, bases.Length);
        Assert.Equal((600m, "4 ч × 150", 4d), (bases[0].amount, bases[0].formula, bases[0].hours));
        Assert.Equal((1_600m, "16 ч × 100", 16d), (bases[1].amount, bases[1].formula, bases[1].hours));
        Assert.DoesNotContain(check.lines, line => line.kind == "extras");
        Assert.Equal(2_200m, check.gross);
        Assert.Equal(2_200m, check.net);
        Assert.Equal(20d, check.hours);
        Assert.Equal(3, check.days_worked);
    }

    [Fact]
    public async Task Shifts_priced_by_the_day_are_one_line_of_days_times_the_rate()
    {
        var place = Place();
        var daily = Template(1, place, SalaryPeriod.Day, 1_200m);

        Worked("2025-03-03", [daily]);
        Worked("2025-03-04", [daily]);

        var check = await Check(place, "2025-03-15");
        var line = Line(check, "base");

        Assert.Equal((2_400m, "2 × 1200", 16d), (line.amount, line.formula, line.hours));
        Assert.Equal(2_400m, check.net);
    }

    [Fact]
    public async Task A_salary_and_the_overtime_beside_it_are_the_extras_line()
    {
        var place = Place();
        var salary = Template(1, place, SalaryPeriod.Month, 30_000m);
        var long_ = Template(2, place, amount: 200m, start: "08:00", end: "22:00");

        // Eight hours of salary on the Monday count towards the week; four
        // fourteen-hour days at 200 cross forty on the Thursday: ten hours
        // there and fourteen on the Friday, half the rate again on each.
        Worked("2025-03-03", [salary]);

        foreach (var date in new[] { "2025-03-04", "2025-03-05", "2025-03-06", "2025-03-07" })
            Worked(date, [long_]);

        var check = await Check(place, "2025-03-15");

        Assert.Equal(11_200m, Line(check, "base").amount);

        var extras = Line(check, "extras");

        Assert.Equal(32_400m, extras.amount);
        Assert.Equal("оклад, переработки и надбавки", extras.formula);
        Assert.Equal(43_600m, check.gross);
        Assert.Equal(43_600m, check.net);
    }

    [Fact]
    public async Task A_fine_without_meals_is_a_fine_and_nothing_else()
    {
        var place = Place();
        var shift = Template(1, place);

        Worked("2025-03-03", [shift], fine: 300m);

        var check = await Check(place, "2025-03-15");

        Assert.Equal(300m, Line(check, "fines").amount);
        Assert.True(Line(check, "fines").deducted);
        Assert.DoesNotContain(check.lines, line => line.kind == "meals");
        Assert.Equal(500m, check.net);
    }

    [Fact]
    public async Task Meals_and_a_fine_split_by_the_hours_between_two_places_in_one_day()
    {
        var bar = Place(1, "Bar", meal: 50m);
        var terrace = Place(2, "Terrace");

        // Six hours at the bar and two on the terrace. The fine of 80 follows
        // the hours, so the bar carries 60 of it; the meal is the bar's own.
        Worked(
            "2025-03-10",
            [Template(1, bar, start: "09:00", end: "15:00"), Template(2, terrace, start: "16:00", end: "18:00")],
            fine: 80m);

        var check = await Check(bar, "2025-03-15");

        var meals = Line(check, "meals");

        Assert.Equal((50m, "1 × 50", true), (meals.amount, meals.formula, meals.deducted));
        Assert.Equal(60m, Line(check, "fines").amount);
        Assert.Equal(600m, Line(check, "base").amount);
        Assert.Equal(490m, check.net);

        var other = await Check(terrace, "2025-03-15");

        Assert.Equal(20m, Line(other, "fines").amount);
        Assert.DoesNotContain(other.lines, line => line.kind == "meals");
        Assert.Equal(180m, other.net);
    }

    [Fact]
    public async Task Tip_out_on_tips_and_on_takings_is_one_line_naming_both_rules()
    {
        var place = Place(tipOutOfTips: 10m, tipOutOfSales: 2m);
        var shift = Template(1, place);

        // Two bottles at 1 000 with 5% to the seller: 100 earned on 2 000 of
        // takings. Tip-out is 10% of 500 and 2% of the 2 000.
        Worked("2025-03-03", [shift], tips: 500m, sales: [Build.Sale(1, 2, 1_000m, 5m)]);

        var check = await Check(place, "2025-03-15");
        var tipOut = Line(check, "tip_out");

        Assert.Equal((90m, "10% с чаевых + 2% с выручки", true), (tipOut.amount, tipOut.formula, tipOut.deducted));
        Assert.Equal(100m, Line(check, "revenue").amount);
        Assert.Equal(500m, Line(check, "tips").amount);
        Assert.DoesNotContain(check.lines, line => line.kind == "extras");
        Assert.Equal(1_400m, check.gross);
        Assert.Equal(1_310m, check.net);
    }

    [Fact]
    public async Task A_tail_under_a_kopeck_is_not_reported_as_extras()
    {
        var place = Place();

        // Nine hours twenty two at 210. The band says 1 967.00; the hours as a
        // floating-point number leave a tail far below a kopeck behind it.
        Worked("2025-03-07", [Template(1, place, amount: 210m, start: "18:00", end: "03:52", breakMinutes: 30)]);

        var check = await Check(place, "2025-03-15");

        var line = Line(check, "base");

        Assert.Equal((1_967m, "9.37 ч × 210"), (line.amount, line.formula));
        Assert.DoesNotContain(check.lines, entry => entry.kind == "extras");
        Assert.Equal(1_967m, check.net);
    }

    [Fact]
    public async Task A_line_on_half_a_kopeck_is_rounded_up_as_the_payslip_rounds_it()
    {
        var place = Place();

        // Seven and a half hours at 100.35 is 752.625. A payslip says 752.63,
        // and so does this one, or the screen would report a kopeck short.
        Worked("2025-03-03", [Template(1, place, amount: 100.35m, start: "12:00", end: "19:30")]);

        var check = await Check(place, "2025-03-15");
        var line = Line(check, "base");

        Assert.Equal((752.63m, "7.5 ч × 100.35"), (line.amount, line.formula));
        Assert.DoesNotContain(check.lines, entry => entry.kind == "extras");
        Assert.Equal(752.63m, check.gross);
        Assert.Equal(752.63m, check.net);
    }

    [Fact]
    public async Task A_band_of_shifts_on_half_a_kopeck_is_the_shifts_rounded_and_added_up()
    {
        var place = Place();
        var half = Template(1, place, amount: 100.35m, start: "09:00", end: "09:30");

        // Half an hour at 100.35 is 50.175, a shift of 50.18 on each day and
        // 100.36 at the place. The band's own sum, 100.35, rounded would leave
        // gross a kopeck short of net.
        Worked("2025-03-03", [half]);
        Worked("2025-03-04", [half]);

        var check = await Check(place, "2025-03-15");

        Assert.Equal((100.36m, "1 ч × 100.35"), (Line(check, "base").amount, Line(check, "base").formula));
        Assert.DoesNotContain(check.lines, entry => entry.kind == "extras");
        Assert.Equal(100.36m, check.gross);
        Assert.Equal(100.36m, check.net);
    }

    [Fact]
    public async Task Days_priced_with_a_tail_are_the_days_rounded_and_added_up()
    {
        var place = Place();
        var daily = Template(1, place, SalaryPeriod.Day, 100.005m);

        // A rate stored with a tail is 100.01 on each day the place counts.
        Worked("2025-03-03", [daily]);
        Worked("2025-03-04", [daily]);

        var check = await Check(place, "2025-03-15");

        Assert.Equal(200.02m, Line(check, "base").amount);
        Assert.Equal(200.02m, check.gross);
        Assert.Equal(200.02m, check.net);
    }

    [Fact]
    public async Task The_tax_line_names_its_rate()
    {
        var place = Place(tax: 5m);

        Worked("2025-03-03", [Template(1, place)]);

        var check = await Check(place, "2025-03-15");
        var tax = Line(check, "tax");

        Assert.Equal((40m, "5% удержания", true), (tax.amount, tax.formula, tax.deducted));
        Assert.Equal(760m, check.net);
    }

    [Fact]
    public async Task The_lines_add_up_to_the_take_home_within_a_kopeck_a_line()
    {
        var place = Place(tipOutOfTips: 7.5m, tipOutOfSales: 1.25m, meal: 37.5m, tax: 4.5m);
        var other = Place(2, "Terrace", meal: 12m);

        var odd = Template(1, place, amount: 100.35m, start: "11:07", end: "19:41", breakMinutes: 17);
        var night = Template(2, place, amount: 133.33m, start: "21:13", end: "04:02", breakMinutes: 23);
        var salary = Template(3, place, SalaryPeriod.Month, 17_777.77m);
        var away = Template(4, other, amount: 99.99m, start: "07:00", end: "10:29");

        Worked("2025-03-03", [salary, away], tips: 333.33m, fine: 41.17m);
        Worked("2025-03-04", [odd], tips: 271.07m, sales: [Build.Sale(1, 3, 333.33m, 7.77m)]);
        Worked("2025-03-05", [night, away], tips: 1_000.01m, fine: 13.13m);
        Worked("2025-03-06", [odd, night], tips: 555.55m, sales: [Build.Sale(2, 7, 99.99m, 3.33m)]);
        Worked("2025-03-07", [salary]);

        var check = await Check(place, "2025-03-15");

        decimal earned = check.lines.Where(line => !line.deducted).Sum(line => line.amount);
        decimal withheld = check.lines.Where(line => line.deducted).Sum(line => line.amount);

        // Each line is rounded to the kopeck on its own, so the sum of the
        // lines may stand off the take-home by at most half a kopeck a line.
        decimal tolerance = 0.005m * check.lines.Length + 0.005m;

        Assert.Equal(check.gross, earned);
        Assert.True(
            Math.Abs(earned - withheld - check.net) <= tolerance,
            $"lines come to {earned - withheld}, the take-home is {check.net}");

        // And every amount on the paper is written to the kopeck.
        Assert.All(check.lines, line => Assert.Equal(line.amount, Math.Round(line.amount, 2)));
    }

    [Fact]
    public async Task A_period_with_no_work_is_an_empty_payslip_rather_than_an_error()
    {
        var place = Place();

        var check = await Check(place, "2025-03-15");

        Assert.Empty(check.lines);
        Assert.Equal(0m, check.net);
        Assert.Equal(0, check.days_worked);
    }
}
