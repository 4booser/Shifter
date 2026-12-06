using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Statistics reads a run of months once and the badges' figures over all of time, and both come to what the
/// calendar says: each month as <c>/days</c> answers for that month, all of time as <c>/days</c> adds it up.</summary>
[Collection("api")]
public sealed class MonthlyOverHttpTests(Api api)
{
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<int> PlaceAsync(HttpClient client, string name, double overtimeAfter, decimal night)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 10,
            pay_anchor = (DateOnly?)null,
            overtime_weekly_hours = overtimeAfter,
            overtime_multiplier = 1.5m,
            night_multiplier = night,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = 0m,
            tip_out_of_sales_percent = 0m,
            meal_deduction = 0m,
            tax_percent = 0m,
            tax_tips = false,
            holiday_percent = 0m,
            currency = (string?)null,
        }))).GetProperty("id").GetInt32();

    private static async Task<int> ShiftAsync(
        HttpClient client, int place, string start, string end, string period, decimal amount)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = $"{start}–{end}",
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = period,
            salary_amount = amount,
            break_minutes = 0,
        }))).GetProperty("id").GetInt32();

    private static async Task DayAsync(
        HttpClient client, string date, int shift, bool worked = true, decimal tips = 0m, string? start = null, string? end = null)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date}", new
        {
            shifts = new[]
            {
                new { shift_id = shift, worked, actual_start = start, actual_end = end, break_minutes = 0 },
            },
            sales = Array.Empty<object>(),
            tips,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
            version = (int?)null,
        }));

    /// <summary>Three months with everything that makes a month more than the sum of its days: a night on which the
    /// clocks go back, a night across the turn of the month, a week over the turn of the month that went past its
    /// overtime threshold, and a monthly wage.</summary>
    private static async Task SeedAsync(HttpClient client)
    {
        var bar = await PlaceAsync(client, "Бар", overtimeAfter: 40, night: 1.2m);
        var office = await PlaceAsync(client, "Офис", overtimeAfter: 60, night: 1m);

        var night = await ShiftAsync(client, bar, "22:00", "06:00", "hour", 100m);
        var long_ = await ShiftAsync(client, bar, "10:00", "20:00", "hour", 100m);
        var salaried = await ShiftAsync(client, office, "09:00", "17:00", "month", 30000m);

        // 25 October 2026 in Kyiv: 04:00 back to 03:00, so this night is nine hours.
        await DayAsync(client, "2026-10-24", night, tips: 120m, start: "22:00", end: "06:00");

        // Monday 26 October to Friday 30 October at ten hours, then the night
        // of the 31st into November and the Sunday after: the week is past
        // forty hours on both sides of the turn of the month.
        for (var day = 26; day <= 30; day += 1)
            await DayAsync(client, $"2026-10-{day}", long_, tips: 80m);

        await DayAsync(client, "2026-10-31", night, tips: 200m);
        await DayAsync(client, "2026-11-01", long_, tips: 60m);
        await DayAsync(client, "2026-11-18", long_, worked: false);

        foreach (var date in new[] { "2026-09-07", "2026-09-21", "2026-10-05", "2026-10-12" })
            await DayAsync(client, date, salaried);
    }

    private static readonly string[] Figures =
    [
        "hours", "planned_hours", "shifts_earned", "sales_earned", "tips_earned", "period_earned",
        "overtime_earned", "premium_earned", "total_earned", "planned_earned", "days_worked",
    ];

    [Fact]
    public async Task Each_month_of_the_run_is_what_days_says_of_that_month()
    {
        var (client, _) = await api.SignInAsync("monthly");

        await SeedAsync(client);

        var run = await Read(await client.GetAsync("/shifter/v1/days/monthly?from=2026-09-01&to=2026-11-30"));
        var months = run.GetProperty("months").EnumerateArray().ToArray();

        Assert.Equal(["2026-09", "2026-10", "2026-11"], months.Select(month => month.GetProperty("month").GetString()));

        foreach (var month in months)
        {
            var from = month.GetProperty("from").GetString();
            var to = month.GetProperty("to").GetString();
            var alone = await Read(await client.GetAsync($"/shifter/v1/days?from={from}&to={to}"));

            foreach (var figure in Figures)
                Assert.True(
                    alone.GetProperty(figure).GetDecimal() == month.GetProperty(figure).GetDecimal(),
                    $"{month.GetProperty("month")} {figure}: /days {alone.GetProperty(figure)}, monthly {month.GetProperty(figure)}");
        }

        // What makes the comparison worth making: the week over the turn of
        // the month left overtime on both sides of it, and the wage is there.
        Assert.True(months[1].GetProperty("overtime_earned").GetDecimal() > 0m);
        Assert.True(months[2].GetProperty("overtime_earned").GetDecimal() > 0m);
        Assert.True(months[1].GetProperty("premium_earned").GetDecimal() > 0m);
        Assert.Equal(30000m, months[1].GetProperty("period_earned").GetDecimal());

        // The days in brief are the days /days gives over the same run.
        var whole = await Read(await client.GetAsync("/shifter/v1/days?from=2026-09-01&to=2026-11-30"));

        Assert.Equal(
            whole.GetProperty("days").EnumerateArray().Select(day => (
                day.GetProperty("date").GetString(),
                day.GetProperty("earned").GetDecimal(),
                day.GetProperty("overtime").GetDecimal(),
                day.GetProperty("salary").GetDecimal())),
            run.GetProperty("days").EnumerateArray().Select(day => (
                day.GetProperty("date").GetString(),
                day.GetProperty("earned").GetDecimal(),
                day.GetProperty("overtime").GetDecimal(),
                day.GetProperty("salary").GetDecimal())));

        // The night the clocks went back is nine hours in both.
        var autumn = whole.GetProperty("days").EnumerateArray()
            .Single(day => day.GetProperty("date").GetString() == "2026-10-24");

        Assert.Equal(9, autumn.GetProperty("hours").GetDouble());
    }

    [Fact]
    public async Task The_badges_count_what_all_of_time_adds_up_to()
    {
        var (client, _) = await api.SignInAsync("badges");

        await SeedAsync(client);

        var figures = await Read(await client.GetAsync("/shifter/v1/badges"));
        var all = await Read(await client.GetAsync("/shifter/v1/days?from=2000-01-01&to=2099-12-31"));

        Assert.Equal(all.GetProperty("total_earned").GetDecimal(), figures.GetProperty("earned").GetDecimal());
        Assert.Equal(12, figures.GetProperty("shifts").GetInt32());
        Assert.Equal(7, figures.GetProperty("longest_streak").GetInt32());
        Assert.Equal(7, figures.GetProperty("fullest_week").GetInt32());
        Assert.Equal(2, figures.GetProperty("night_shifts").GetInt32());
        Assert.Equal(10, figures.GetProperty("longest_day").GetDouble());
        Assert.Equal(780m, figures.GetProperty("tips").GetDecimal());
    }

    [Theory]
    [InlineData("/shifter/v1/days/monthly?from=2026-09-01&to=2026-11-30")]
    [InlineData("/shifter/v1/badges")]
    public async Task Nobody_signed_out_is_answered(string url)
    {
        var response = await api.CreateClient().GetAsync(url);

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_run_that_runs_backwards_is_turned_down()
    {
        var (client, _) = await api.SignInAsync("monthlyback");

        var response = await client.GetAsync("/shifter/v1/days/monthly?from=2026-10-01&to=2026-09-01");

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }
}
