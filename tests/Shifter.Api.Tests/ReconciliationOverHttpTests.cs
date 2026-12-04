using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>What each pay period is expected to bring, asked of the running server and held against the calendar's own totals for the same days.</summary>
[Collection("api")]
public sealed class ReconciliationOverHttpTests(Api api)
{
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static async Task<int> PlaceAsync(
        HttpClient client,
        string name,
        int payDay,
        string payPeriod = "monthly",
        DateOnly? payAnchor = null,
        decimal tax = 0m,
        decimal tipOut = 0m,
        decimal meal = 0m,
        string? salesPayPeriod = null)
    {
        var place = await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = payPeriod,
            pay_day = payDay,
            pay_anchor = payAnchor,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = tipOut,
            tip_out_of_sales_percent = 0m,
            meal_deduction = meal,
            tax_percent = tax,
            tax_tips = false,
            holiday_percent = 0m,
            currency = (string?)null,
            sales_pay_period = salesPayPeriod,
            sales_pay_day = 1,
        }));

        return place.GetProperty("id").GetInt32();
    }

    private static async Task<int> ShiftAsync(
        HttpClient client,
        int place,
        string period,
        decimal amount,
        string start = "10:00",
        string end = "18:00")
    {
        var made = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = period == "hour" ? "Смена" : "Оклад",
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = period,
            salary_amount = amount,
            break_minutes = 0,
            // The close job is not part of this; the days are written as worked.
            auto_clock = false,
        }));

        return made.GetProperty("id").GetInt32();
    }

    private static Task WorkAsync(HttpClient client, int shift, DateOnly date, decimal? tips = null)
        => WorkAsync(client, [shift], date, tips);

    private static async Task WorkAsync(HttpClient client, int[] shifts, DateOnly date, decimal? tips = null)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = shifts
                .Select(shift => new
                {
                    shift_id = shift,
                    worked = true,
                    needs_cover = false,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                })
                .ToArray(),
            sales = Array.Empty<object>(),
            tips,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

    private static async Task PaidAsync(HttpClient client, int place, string from, string to, decimal amount)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            location_id = place,
            period_from = from,
            period_to = to,
            amount,
            received_on = to,
            note = (string?)null,
        }));

    private static IEnumerable<DateOnly> Weekdays(DateOnly from, DateOnly to)
    {
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) yield return date;
        }
    }

    private static async Task<JsonElement[]> ScheduleAsync(HttpClient client, string from, string to, int place)
        => (await Read(await client.GetAsync($"/shifter/v1/payouts/schedule?from={from}&to={to}")))
            .GetProperty("periods")
            .EnumerateArray()
            .Where(row => row.GetProperty("location_id").GetInt32() == place)
            .OrderBy(row => row.GetProperty("period_from").GetString())
            .ToArray();

    private static async Task<JsonElement> RowAsync(
        HttpClient client, string from, string to, int place, string periodFrom)
        => (await ScheduleAsync(client, from, to, place))
            .Single(row => row.GetProperty("period_from").GetString() == periodFrom);

    /// <summary>The place's take-home on the calendar for exactly these days: the figure a period's row has to agree with.</summary>
    private static async Task<decimal> CalendarNetAsync(HttpClient client, string from, string to, int place)
        => (await Read(await client.GetAsync($"/shifter/v1/days?from={from}&to={to}")))
            .GetProperty("by_location")
            .EnumerateArray()
            .Single(total => total.GetProperty("location_id").GetInt32() == place)
            .GetProperty("net")
            .GetDecimal();

    private static async Task<decimal> PayslipNetAsync(HttpClient client, int place, string on)
        => (await Read(await client.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on={on}")))
            .GetProperty("net")
            .GetDecimal();

    // ==== Periods that are calendar months: the figures the fix must leave where they are ====

    [Fact]
    public async Task A_salary_paid_by_the_calendar_month_is_expected_once_a_month()
    {
        var (client, _) = await api.SignInAsync("recmonth");
        var place = await PlaceAsync(client, "Ресторан", payDay: 1, tax: 10m, meal: 50m);
        var salary = await ShiftAsync(client, place, "month", 30_000m);

        // Four days in March and two in April: one wage each month, however
        // many days it was spread over.
        foreach (var day in new[] { 3, 4, 5, 6 })
            await WorkAsync(client, salary, new DateOnly(2025, 3, day));

        foreach (var day in new[] { 8, 9 })
            await WorkAsync(client, salary, new DateOnly(2025, 4, day));

        var rows = await ScheduleAsync(client, "2025-03-01", "2025-04-30", place);

        Assert.Equal(2, rows.Length);

        // 30 000 less four meals, and a tenth of the wage withheld.
        Assert.Equal("2025-03-01", rows[0].GetProperty("period_from").GetString());
        Assert.Equal("2025-03-31", rows[0].GetProperty("period_to").GetString());
        Assert.Equal(26_800m, rows[0].GetProperty("expected").GetDecimal());
        Assert.Equal(32d, rows[0].GetProperty("hours").GetDouble());

        Assert.Equal("2025-04-01", rows[1].GetProperty("period_from").GetString());
        Assert.Equal(26_900m, rows[1].GetProperty("expected").GetDecimal());

        Assert.Equal(26_800m, await CalendarNetAsync(client, "2025-03-01", "2025-03-31", place));
        Assert.Equal(26_900m, await CalendarNetAsync(client, "2025-04-01", "2025-04-30", place));
        Assert.Equal(26_800m, await PayslipNetAsync(client, place, "2025-03-15"));
    }

    [Fact]
    public async Task An_hourly_month_with_overtime_inside_it_is_expected_to_the_kopeck()
    {
        var (client, _) = await api.SignInAsync("rechourly");
        var place = await PlaceAsync(client, "Бар", payDay: 1, tax: 20m, tipOut: 10m, meal: 30m);
        var shift = await ShiftAsync(client, place, "hour", 200m, "10:00", "20:00");

        // Monday to Friday, ten hours a day, in a week that sits wholly inside
        // March: fifty hours, ten of them past the threshold.
        for (var day = 10; day <= 14; day += 1)
            await WorkAsync(client, shift, new DateOnly(2025, 3, day), tips: day == 10 ? 500m : null);

        var row = Assert.Single(await ScheduleAsync(client, "2025-03-01", "2025-03-31", place));

        // 10 000 of hours and 1 000 of overtime premium; 500 of tips less the
        // 50 handed on; five meals at 30. A fifth of the 11 000 wage withheld.
        Assert.Equal(9_100m, row.GetProperty("expected").GetDecimal());
        Assert.Equal(50d, row.GetProperty("hours").GetDouble());
        Assert.Equal(9_100m, await CalendarNetAsync(client, "2025-03-01", "2025-03-31", place));
        Assert.Equal(9_100m, await PayslipNetAsync(client, place, "2025-03-20"));
    }

    [Fact]
    public async Task A_weekly_wage_on_a_weekly_cycle_is_expected_once_a_week()
    {
        var (client, _) = await api.SignInAsync("recweekly");

        // Anchored on a Monday, so each pay period is one ISO week.
        var place = await PlaceAsync(
            client, "Кафе", payDay: 1, payPeriod: "weekly", payAnchor: new DateOnly(2025, 3, 3));
        var wage = await ShiftAsync(client, place, "week", 7_000m);

        foreach (var day in new[] { 3, 5, 7, 11, 12 })
            await WorkAsync(client, wage, new DateOnly(2025, 3, day));

        var rows = await ScheduleAsync(client, "2025-03-03", "2025-03-16", place);

        Assert.Equal(2, rows.Length);
        Assert.Equal("2025-03-03", rows[0].GetProperty("period_from").GetString());
        Assert.Equal("2025-03-09", rows[0].GetProperty("period_to").GetString());
        Assert.Equal(7_000m, Math.Round(rows[0].GetProperty("expected").GetDecimal(), 2));
        Assert.Equal(7_000m, rows[1].GetProperty("expected").GetDecimal());

        Assert.Equal(
            rows[0].GetProperty("expected").GetDecimal(),
            await CalendarNetAsync(client, "2025-03-03", "2025-03-09", place));
    }

    // ==== Periods that are not calendar months ====

    [Fact]
    public async Task A_monthly_salary_is_expected_once_a_month_whatever_day_the_place_pays_on()
    {
        var (client, _) = await api.SignInAsync("recsalary");
        var place = await PlaceAsync(client, "Ресторан", payDay: 10);
        var salary = await ShiftAsync(client, place, "month", 30_000m);

        // Every weekday of October and November: two months, two wages.
        foreach (var date in Weekdays(new DateOnly(2025, 10, 1), new DateOnly(2025, 11, 30)))
            await WorkAsync(client, salary, date);

        var rows = await ScheduleAsync(client, "2025-09-15", "2025-12-31", place);

        Assert.Equal(
            new[] { "2025-09-10", "2025-10-10", "2025-11-10" },
            rows.Select(row => row.GetProperty("period_from").GetString()).ToArray());

        Assert.Equal(60_000m, Math.Round(rows.Sum(row => row.GetProperty("expected").GetDecimal()), 2));

        // Each period is worth what the calendar says the same days were worth.
        foreach (var row in rows)
        {
            Assert.Equal(
                await CalendarNetAsync(
                    client,
                    row.GetProperty("period_from").GetString()!,
                    row.GetProperty("period_to").GetString()!,
                    place),
                row.GetProperty("expected").GetDecimal());
        }

        // The period from the tenth of October: sixteen of October's twenty
        // three working days and five of November's twenty.
        Assert.Equal(28_369.57m, Math.Round(rows[1].GetProperty("expected").GetDecimal(), 2));

        // And the payslip check for a date inside that period reads the same.
        Assert.Equal(28_369.57m, await PayslipNetAsync(client, place, "2025-10-20"));
    }

    [Fact]
    public async Task Overtime_in_a_week_that_straddles_two_periods_is_expected_in_both()
    {
        var (client, _) = await api.SignInAsync("recovertime");
        var place = await PlaceAsync(client, "Киев", payDay: 10);
        var shift = await ShiftAsync(client, place, "hour", 100m, "08:00", "22:00");

        // Monday the 7th to Thursday the 10th of April, fourteen hours a day.
        // The week passes forty hours on the Wednesday; the Thursday opens the
        // next pay period and every hour of it is overtime.
        for (var day = 7; day <= 10; day += 1)
            await WorkAsync(client, shift, new DateOnly(2025, 4, day));

        var rows = await ScheduleAsync(client, "2025-03-10", "2025-05-09", place);

        Assert.Equal(2, rows.Length);

        // 42 hours and the two past the line; then 14 hours, all past it.
        Assert.Equal(4_300m, rows[0].GetProperty("expected").GetDecimal());
        Assert.Equal(2_100m, rows[1].GetProperty("expected").GetDecimal());

        Assert.Equal(
            await CalendarNetAsync(client, "2025-04-10", "2025-05-09", place),
            rows[1].GetProperty("expected").GetDecimal());

        Assert.Equal(2_100m, await PayslipNetAsync(client, place, "2025-04-15"));
    }

    [Fact]
    public async Task A_period_reads_the_same_however_narrow_the_range_that_asked_for_it()
    {
        var (client, _) = await api.SignInAsync("recrange");

        // Paid on the 28th: the period that ends on the 27th of November began
        // in October, and October's wage is shared with days at its very start.
        var late = await PlaceAsync(client, "Поздний", payDay: 28);
        var lateSalary = await ShiftAsync(client, late, "month", 30_000m);

        foreach (var date in new[] { "2025-10-01", "2025-10-02", "2025-10-03", "2025-10-29", "2025-10-30", "2025-11-03", "2025-11-27", "2025-11-28" })
            await WorkAsync(client, lateSalary, DateOnly.Parse(date));

        await PaidAsync(client, late, "2025-10-28", "2025-11-27", 32_000m);

        // Asked for by its last day alone, and as part of a wide range.
        var narrow = await RowAsync(client, "2025-11-27", "2025-11-27", late, "2025-10-28");
        var wide = await RowAsync(client, "2025-09-01", "2025-12-31", late, "2025-10-28");

        // Two of October's five days and two of November's three, and the
        // payment that covered exactly that.
        Assert.Equal(32_000m, wide.GetProperty("expected").GetDecimal());
        Assert.Equal("paid", wide.GetProperty("status").GetString());
        Assert.Equal(wide.GetRawText(), narrow.GetRawText());
        Assert.Equal(32_000m, await CalendarNetAsync(client, "2025-10-28", "2025-11-27", late));

        // Paid on the 2nd: the period that opens on the 2nd of November runs
        // into December, whose wage is shared with days at its very end.
        var early = await PlaceAsync(client, "Ранний", payDay: 2);
        var earlySalary = await ShiftAsync(client, early, "month", 30_000m);

        foreach (var date in new[] { "2025-11-03", "2025-11-04", "2025-12-01", "2025-12-20", "2025-12-22" })
            await WorkAsync(client, earlySalary, DateOnly.Parse(date));

        await PaidAsync(client, early, "2025-11-02", "2025-12-01", 40_000m);

        // Asked for by its first day alone, and as part of a wide range.
        var opening = await RowAsync(client, "2025-11-02", "2025-11-02", early, "2025-11-02");
        var whole = await RowAsync(client, "2025-09-01", "2026-01-31", early, "2025-11-02");

        // All of November's two days and one of December's three.
        Assert.Equal(40_000m, whole.GetProperty("expected").GetDecimal());
        Assert.Equal("paid", whole.GetProperty("status").GetString());
        Assert.Equal(whole.GetRawText(), opening.GetRawText());
        Assert.Equal(40_000m, await CalendarNetAsync(client, "2025-11-02", "2025-12-01", early));
    }

    private sealed class Stopped(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private static async Task PlanAsync(HttpClient client, int shift, DateOnly date)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = new[] { new { shift_id = shift, worked = false, needs_cover = false } },
            sales = Array.Empty<object>(),
            deductions = 0m,
        }));

    [Fact]
    public async Task A_period_reaching_into_the_running_month_takes_only_its_share_of_that_month()
    {
        // The 10th of December, the day the place pays: November is finished,
        // December has seven shifts worked and sixteen still planned.
        using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new AppClock(time: new Stopped(new DateTime(2025, 12, 10, 10, 0, 0, DateTimeKind.Utc))))));

        var (client, _) = await api.SignInAsync("running", host);

        var place = await PlaceAsync(client, "Десятое", payDay: 10);
        var salary = await ShiftAsync(client, place, "month", 30_000m);

        foreach (var date in Weekdays(new DateOnly(2025, 11, 1), new DateOnly(2025, 12, 9)))
            await WorkAsync(client, salary, date);

        foreach (var date in Weekdays(new DateOnly(2025, 12, 10), new DateOnly(2025, 12, 31)))
            await PlanAsync(client, salary, date);

        var wide = await RowAsync(client, "2025-11-01", "2025-12-31", place, "2025-11-10");
        var narrow = await RowAsync(client, "2025-12-09", "2025-12-09", place, "2025-11-10");

        // Fifteen of November's twenty days, and seven of December's
        // twenty-three by the plan: 22 500 + 9 130,43. Shared over the seven
        // worked alone, December's whole wage landed in this row: 52 500.
        Assert.Equal(31_630.43m, wide.GetProperty("expected").GetDecimal());
        Assert.Equal(wide.GetRawText(), narrow.GetRawText());
        Assert.Equal(31_630.43m, await CalendarNetAsync(client, "2025-11-10", "2025-12-09", place));

        // November, finished, is still its whole wage.
        Assert.Equal(30_000m, await CalendarNetAsync(client, "2025-11-01", "2025-11-30", place));
    }

    // ==== The same reckoning behind the board's three months ====

    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private static (int Year, int Week) WeekOf(DateOnly date)
    {
        var moment = date.ToDateTime(TimeOnly.MinValue);

        return (ISOWeek.GetYear(moment), ISOWeek.GetWeekOfYear(moment));
    }

    [Fact]
    public async Task What_a_readers_hour_is_worth_does_not_depend_on_where_the_three_months_open()
    {
        var (reader, _) = await api.SignInAsync("worthreader");
        var (venue, _) = await api.SignInAsync("worthvenue");

        var place = await PlaceAsync(reader, "Ресторан", payDay: 1);
        var monthly = await ShiftAsync(reader, place, "month", 30_000m, "08:00", "13:00");
        var weekly = await ShiftAsync(reader, place, "week", 7_000m, "14:00", "19:00");

        // The board weighs a listing against the reader's last three months,
        // counted back from today as the server's clock has it. Ten days are
        // worked either side of the day that window opens; the day itself is
        // left alone, so a run that crosses midnight still means the same.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var opens = today.AddMonths(-3);

        var before = Enumerable.Range(1, 10).Select(step => opens.AddDays(-step)).ToArray();
        var inside = Enumerable.Range(1, 10).Select(step => opens.AddDays(step)).ToArray();
        var all = before.Concat(inside).ToArray();

        foreach (var date in all)
            await WorkAsync(reader, [monthly, weekly], date);

        var listing = (await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен",
            details = (string?)null,
            date = Iso(today.AddDays(7)),
            start = "18:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city = "Одеса",
            slots = 1,
            urgent = false,
        }))).GetProperty("id").GetInt32();

        var board = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs?from={Iso(today)}&to={Iso(today.AddDays(30))}"));

        // The board is everybody's, and other suites post to it as well.
        var worth = board.EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == listing)
            .GetProperty("worth");

        // A day inside the window is worth its share of the month's wage and
        // of the week's, shared with every day worked in that month and that
        // week — the ones before the window opened as much as the ones after.
        var earned = inside.Sum(date =>
            (30_000m / all.Count(other => other.Year == date.Year && other.Month == date.Month))
            + (7_000m / all.Count(other => WeekOf(other) == WeekOf(date))));

        Assert.Equal(
            Math.Round(earned / (10m * inside.Length), 2),
            worth.GetProperty("your_per_hour").GetDecimal());
    }

    [Fact]
    public async Task Past_midnight_in_Kyiv_yesterdays_unworked_shift_is_not_counted_as_still_planned()
    {
        // Half past ten in the evening by UTC is half past midnight in Kyiv:
        // the app's date has moved on and UTC's has not. A day well inside a
        // month, three weeks ahead, so the window and the listing stay clear
        // of month ends and of the real today.
        var utcDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(21);
        while (utcDay.Day is < 6 or > 24) utcDay = utcDay.AddDays(1);

        using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton(new AppClock(time: new Stopped(utcDay.ToDateTime(new TimeOnly(22, 30), DateTimeKind.Utc))))));

        var (reader, _) = await api.SignInAsync("midnightread", host);
        var (venue, _) = await api.SignInAsync("midnightvenue", host);

        var place = await PlaceAsync(reader, "Офис", payDay: 1);
        var monthly = await ShiftAsync(reader, place, "month", 30_000m, "08:00", "13:00");

        // Five days worked this month — the board wants twenty hours behind
        // it before it says anything — and a shift on the UTC date, the Kyiv
        // yesterday, that was never worked.
        foreach (var step in Enumerable.Range(1, 5))
            await WorkAsync(reader, monthly, utcDay.AddDays(-step));

        await PlanAsync(reader, monthly, utcDay);

        var listing = (await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен",
            details = (string?)null,
            date = Iso(utcDay.AddDays(5)),
            start = "18:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            // Not Одеса: the market band of another suite counts every
            // listing there, and one more would push it over its threshold.
            city = "Ізмаїл",
            slots = 1,
            urgent = false,
        }))).GetProperty("id").GetInt32();

        var board = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs?from={Iso(utcDay)}&to={Iso(utcDay.AddDays(30))}"));

        var worth = board.EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == listing)
            .GetProperty("worth");

        // The unworked shift is in the past by the app's date, so the month's
        // wage is the five worked days' alone: 30 000 over 25 hours. Counted
        // as still planned, it would take a sixth of it: 1 000 an hour.
        Assert.Equal(1_200m, worth.GetProperty("your_per_hour").GetDecimal());
    }

    // ==== The payslip check ====

    [Fact]
    public async Task The_payslip_check_takes_a_period_apart_and_keeps_to_its_owner()
    {
        var (client, _) = await api.SignInAsync("payslip");
        var (stranger, _) = await api.SignInAsync("payslipother");

        var place = await PlaceAsync(client, "Бар", payDay: 1, tax: 10m, tipOut: 10m, meal: 30m);
        var shift = await ShiftAsync(client, place, "hour", 200m);

        await WorkAsync(client, shift, new DateOnly(2025, 5, 5), tips: 400m);
        await WorkAsync(client, shift, new DateOnly(2025, 5, 6));

        var check = await Read(await client.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on=2025-05-20"));

        Assert.Equal("2025-05-01", check.GetProperty("period_from").GetString());
        Assert.Equal("2025-05-31", check.GetProperty("period_to").GetString());

        var lines = check.GetProperty("lines").EnumerateArray()
            .ToDictionary(line => line.GetProperty("kind").GetString()!, line => line.GetProperty("amount").GetDecimal());

        // Sixteen hours at 200; 400 of tips less the 40 handed on; two meals;
        // a tenth of the 3 200 wage withheld.
        Assert.Equal(3_200m, lines["base"]);
        Assert.Equal(400m, lines["tips"]);
        Assert.Equal(40m, lines["tip_out"]);
        Assert.Equal(60m, lines["meals"]);
        Assert.Equal(320m, lines["tax"]);
        Assert.Equal(3_180m, check.GetProperty("net").GetDecimal());

        // Somebody else's place is not there to be checked.
        var foreign = await stranger.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on=2025-05-20");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, foreign.StatusCode);
    }

    // ==== Half a kopeck, added up the same way everywhere ====

    [Fact]
    public async Task A_payslip_band_of_shifts_on_half_a_kopeck_matches_the_place()
    {
        var (client, _) = await api.SignInAsync("payslipband");

        var place = await PlaceAsync(client, "Бар", payDay: 1);
        var shift = await ShiftAsync(client, place, "hour", 100.35m, "09:00", "09:30");

        // Half an hour at 100.35 is 50.175: a shift of 50.18 each day.
        await WorkAsync(client, shift, new DateOnly(2025, 5, 5));
        await WorkAsync(client, shift, new DateOnly(2025, 5, 6));

        var check = await Read(await client.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on=2025-05-20"));
        var range = await Read(await client.GetAsync("/shifter/v1/days?from=2025-05-01&to=2025-05-31"));

        var band = Assert.Single(check.GetProperty("lines").EnumerateArray(), line => line.GetProperty("kind").GetString() == "base");

        Assert.Equal(100.36m, band.GetProperty("amount").GetDecimal());
        Assert.Equal(100.36m, check.GetProperty("gross").GetDecimal());
        Assert.Equal(100.36m, check.GetProperty("net").GetDecimal());
        Assert.Equal(100.36m, range.GetProperty("by_location")[0].GetProperty("earned").GetDecimal());
    }

    [Fact]
    public async Task Tips_too_small_to_share_leave_no_place_below_nothing()
    {
        var (client, _) = await api.SignInAsync("tipsfour");

        int[] shifts = new int[4];

        for (int index = 0; index < 4; index++)
        {
            var place = await PlaceAsync(client, $"Место {index + 1}", payDay: 1);

            shifts[index] = await ShiftAsync(
                client, place, "hour", 100m, $"{8 + index * 2:00}:00", $"{10 + index * 2:00}:00");
        }

        // Two hours at each of four places: half a kopeck of the tips apiece.
        await WorkAsync(client, shifts, new DateOnly(2025, 5, 5), tips: 0.02m);

        var range = await Read(await client.GetAsync("/shifter/v1/days?from=2025-05-01&to=2025-05-31"));
        var tips = range.GetProperty("by_location").EnumerateArray()
            .Select(total => total.GetProperty("tips").GetDecimal())
            .ToArray();

        Assert.Equal(4, tips.Length);
        Assert.All(tips, share => Assert.True(share >= 0m, string.Join(", ", tips)));
        Assert.Equal(0.02m, tips.Sum());
        Assert.Equal(0.02m, range.GetProperty("tips_earned").GetDecimal());
    }

    [Fact]
    public async Task A_range_tips_out_the_sum_of_what_its_days_tip_out()
    {
        var (client, _) = await api.SignInAsync("tipoutdays");

        var place = await PlaceAsync(client, "Бар", payDay: 1, tipOut: 5m);
        var shift = await ShiftAsync(client, place, "hour", 100m);

        // Five percent of ten kopecks: half a kopeck, a kopeck on each day.
        await WorkAsync(client, shift, new DateOnly(2025, 5, 5), tips: 0.10m);
        await WorkAsync(client, shift, new DateOnly(2025, 5, 6), tips: 0.10m);

        var range = await Read(await client.GetAsync("/shifter/v1/days?from=2025-05-01&to=2025-05-31"));
        var days = range.GetProperty("days").EnumerateArray().ToArray();

        Assert.Equal([0.01m, 0.01m], days.Select(day => day.GetProperty("tip_out").GetDecimal()));
        Assert.Equal(0.02m, range.GetProperty("tip_out").GetDecimal());
        Assert.Equal(0.02m, range.GetProperty("by_location")[0].GetProperty("tip_out").GetDecimal());
        Assert.Equal(
            days.Sum(day => day.GetProperty("earned").GetDecimal()),
            range.GetProperty("total_earned").GetDecimal());
    }

    // ==== A commission paid on its own cycle, and a payment recorded for a quarter ====

    private static async Task SellAsync(HttpClient client, int shift, DateOnly date, int position, int quantity)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = shift,
                    worked = true,
                    needs_cover = false,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                },
            },
            sales = new[] { new { sales_id = position, quantity } },
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

    private static async Task<JsonElement> CheckAsync(HttpClient client, int place, string on, string? stream = null)
        => await Read(await client.GetAsync(
            $"/shifter/v1/payouts/check?location_id={place}&on={on}" + (stream is null ? "" : $"&stream={stream}")));

    [Fact]
    public async Task The_payslip_check_opened_from_a_row_comes_to_that_rows_sum_when_the_commission_is_paid_apart()
    {
        var (client, _) = await api.SignInAsync("payslipsplit");

        // The wage by the calendar month, the commission twice a month.
        var place = await PlaceAsync(client, "Салон", payDay: 1, tax: 10m, salesPayPeriod: "semimonthly");
        var shift = await ShiftAsync(client, place, "hour", 200m);
        var position = (await Read(await client.PostAsJsonAsync(
                "/shifter/v1/sales", new { name = "Абонемент", price = 1000m, percentage = 5m })))
            .GetProperty("id").GetInt32();

        // Sixteen hours at 200, and three sales at 50 of commission each:
        // 3 200 of wage, 150 of commission, a tenth of both withheld.
        await SellAsync(client, shift, new DateOnly(2025, 5, 5), position, 2);
        await SellAsync(client, shift, new DateOnly(2025, 5, 20), position, 1);

        var rows = await ScheduleAsync(client, "2025-05-01", "2025-05-31", place);
        var wage = rows.Single(row => row.GetProperty("stream").GetString() == "wage");
        var commission = rows.Single(row => row.GetProperty("stream").GetString() == "commission"
            && row.GetProperty("period_from").GetString() == "2025-05-16");

        Assert.Equal(2_880m, wage.GetProperty("expected").GetDecimal());
        Assert.Equal(45m, commission.GetProperty("expected").GetDecimal());

        // Opened from the wage row: the wage and its own withholding, and not
        // a line of the commission paid on the other cycle.
        var wageCheck = await CheckAsync(client, place, "2025-05-01", "wage");
        var wageLines = wageCheck.GetProperty("lines").EnumerateArray()
            .ToDictionary(line => line.GetProperty("kind").GetString()!, line => line.GetProperty("amount").GetDecimal());

        Assert.Equal("wage", wageCheck.GetProperty("stream").GetString());
        Assert.Equal("2025-05-01", wageCheck.GetProperty("period_from").GetString());
        Assert.Equal("2025-05-31", wageCheck.GetProperty("period_to").GetString());
        Assert.False(wageLines.ContainsKey("revenue"));
        Assert.Equal(3_200m, wageLines["base"]);
        Assert.Equal(320m, wageLines["tax"]);
        Assert.Equal(3_200m, wageCheck.GetProperty("gross").GetDecimal());
        Assert.Equal(wage.GetProperty("expected").GetDecimal(), wageCheck.GetProperty("net").GetDecimal());

        // Opened from the commission row: the commission of its own half of
        // the month and what is withheld from it, and nothing else.
        var commissionCheck = await CheckAsync(client, place, "2025-05-16", "commission");
        var commissionLines = commissionCheck.GetProperty("lines").EnumerateArray()
            .ToDictionary(line => line.GetProperty("kind").GetString()!, line => line.GetProperty("amount").GetDecimal());

        Assert.Equal("2025-05-16", commissionCheck.GetProperty("period_from").GetString());
        Assert.Equal("2025-05-31", commissionCheck.GetProperty("period_to").GetString());
        Assert.Equal(["revenue", "tax"], commissionLines.Keys.Order());
        Assert.Equal(50m, commissionLines["revenue"]);
        Assert.Equal(5m, commissionLines["tax"]);
        Assert.Equal(commission.GetProperty("expected").GetDecimal(), commissionCheck.GetProperty("net").GetDecimal());

        // Asked without a row, as an older client does: the whole month.
        Assert.Equal(3_015m, (await CheckAsync(client, place, "2025-05-01")).GetProperty("net").GetDecimal());

        var wrong = await client.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on=2025-05-01&stream=bonus");

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task A_payment_recorded_for_a_quarter_settles_the_month_however_wide_the_range_that_asks()
    {
        var (client, _) = await api.SignInAsync("quarterpaid");

        var place = await PlaceAsync(client, "Бар", payDay: 1);
        var shift = await ShiftAsync(client, place, "hour", 200m);

        await WorkAsync(client, shift, new DateOnly(2025, 1, 6));
        await WorkAsync(client, shift, new DateOnly(2025, 1, 7));

        // Paid once for the whole first quarter; the only work in it was January.
        await PaidAsync(client, place, "2025-01-01", "2025-03-31", 3_200m);

        var month = await RowAsync(client, "2025-01-01", "2025-01-31", place, "2025-01-01");
        var year = await RowAsync(client, "2025-01-01", "2025-12-31", place, "2025-01-01");

        Assert.Equal(3_200m, month.GetProperty("expected").GetDecimal());
        Assert.Equal(3_200m, month.GetProperty("paid").GetDecimal());
        Assert.Equal("paid", month.GetProperty("status").GetString());
        Assert.Equal(month.GetProperty("paid").GetDecimal(), year.GetProperty("paid").GetDecimal());
        Assert.Equal(month.GetProperty("status").GetString(), year.GetProperty("status").GetString());
    }
}
