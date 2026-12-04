using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>What a month comes to, asked of the running server.</summary>
[Collection("api")]
public sealed class MoneyOverHttpTests(Api api)
{
    private static string Day(int day) => $"2026-03-{day:00}";

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<int> ShiftAsync(
        HttpClient client,
        string name,
        string period,
        decimal amount,
        string start = "10:00",
        string end = "18:00",
        int breakMinutes = 0)
    {
        var made = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/shifts",
            new
            {
                name,
                symbol = (string?)null,
                location_id = (int?)null,
                start_time = start,
                end_time = end,
                salary_period = period,
                salary_amount = amount,
                break_minutes = breakMinutes,
            }));

        return made.GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> SaveAsync(
        HttpClient client, string date, object body)
        => client.PutAsJsonAsync($"/shifter/v1/days/{date}", body);

    private static object Placed(int shiftId, bool worked = true) => new
    {
        shift_id = shiftId,
        worked,
        needs_cover = false,
        actual_start = (string?)null,
        actual_end = (string?)null,
        break_minutes = (int?)null,
        revenue = (decimal?)null,
    };

    private static async Task<JsonElement> RangeAsync(HttpClient client, string from, string to)
        => await Read(await client.GetAsync($"/shifter/v1/days?from={from}&to={to}"));

    [Fact]
    public async Task An_hourly_day_is_worth_its_hours_times_its_rate()
    {
        var (client, _) = await api.SignInAsync("hourly");
        var shift = await ShiftAsync(client, "День", "hour", 200m);

        (await SaveAsync(client, Day(2), new
        {
            shifts = new[] { Placed(shift) },
            sales = Array.Empty<object>(),
            tips = 500m,
            tips_cash = 200m,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        var range = await RangeAsync(client, Day(1), Day(31));

        // Eight hours at two hundred, plus five hundred in tips.
        Assert.Equal(2_100m, range.GetProperty("total_earned").GetDecimal());
        Assert.Equal(8d, range.GetProperty("hours").GetDouble());
    }

    [Fact]
    public async Task A_monthly_salary_reaches_the_total()
    {
        // The defect that hid in two places written the same evening: a
        // salaried shift's own pay is nothing, because the wage belongs to the
        // period. Anything that sums shift pay reports a month of tips alone.
        var (client, _) = await api.SignInAsync("salary");
        var shift = await ShiftAsync(client, "Оклад", "month", 30_000m);

        foreach (var day in new[] { 2, 3, 4, 5 })
        {
            (await SaveAsync(client, Day(day), new
            {
                shifts = new[] { Placed(shift) },
                sales = Array.Empty<object>(),
                tips = (decimal?)null,
                tips_cash = (decimal?)null,
                deductions = 0m,
                deduction_reason = (string?)null,
                note = (string?)null,
            })).EnsureSuccessStatusCode();
        }

        var range = await RangeAsync(client, Day(1), Day(31));

        Assert.Equal(30_000m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task A_salary_is_not_paid_once_per_day_it_was_worked()
    {
        // Four days of a monthly wage is one wage, not four. The share is per
        // day worked, so any range containing all of them adds to the salary
        // and no range containing none of them claims a penny.
        var (client, _) = await api.SignInAsync("salaryhalf");
        var shift = await ShiftAsync(client, "Оклад", "month", 30_000m);

        foreach (var day in new[] { 2, 3, 20, 21 })
        {
            (await SaveAsync(client, Day(day), new
            {
                shifts = new[] { Placed(shift) },
                sales = Array.Empty<object>(),
                tips = (decimal?)null,
                tips_cash = (decimal?)null,
                deductions = 0m,
                deduction_reason = (string?)null,
                note = (string?)null,
            })).EnsureSuccessStatusCode();
        }

        var half = await RangeAsync(client, Day(1), Day(10));

        Assert.Equal(15_000m, half.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task A_day_that_was_only_planned_earns_nothing()
    {
        // The meal deduction reached days nobody had worked, and a day with a
        // plan on it came back at minus eighty.
        var (client, _) = await api.SignInAsync("planned");
        var shift = await ShiftAsync(client, "План", "hour", 200m);

        (await SaveAsync(client, Day(9), new
        {
            shifts = new[] { Placed(shift, worked: false) },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        var range = await RangeAsync(client, Day(1), Day(31));

        Assert.Equal(0m, range.GetProperty("total_earned").GetDecimal());
        Assert.True(range.GetProperty("planned_earned").GetDecimal() > 0m);
    }

    [Fact]
    public async Task Saving_a_day_twice_does_not_reprice_it()
    {
        // A placement holds a snapshot of the terms. Re-saving the day used to
        // delete and rebuild it from the current template, so opening an old
        // day to add a note repriced the work.
        var (client, _) = await api.SignInAsync("reprice");
        var shift = await ShiftAsync(client, "Ставка", "hour", 100m);

        object body(string? note) => new
        {
            shifts = new[] { Placed(shift) },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note,
        };

        (await SaveAsync(client, Day(3), body(null))).EnsureSuccessStatusCode();

        // The template is repriced, as it would be by a rise.
        (await client.PutAsJsonAsync(
            $"/shifter/v1/shifts/{shift}",
            new
            {
                name = "Ставка",
                symbol = (string?)null,
                location_id = (int?)null,
                start_time = "10:00",
                end_time = "18:00",
                salary_period = "hour",
                salary_amount = 150m,
                break_minutes = 0,
            })).EnsureSuccessStatusCode();

        (await SaveAsync(client, Day(3), body("дописал заметку"))).EnsureSuccessStatusCode();

        var range = await RangeAsync(client, Day(1), Day(31));

        // Eight hours at the hundred that was agreed, not the hundred and fifty
        // agreed afterwards.
        Assert.Equal(800m, range.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task Nobody_can_read_anybody_else_s_month()
    {
        var (mine, _) = await api.SignInAsync("mine");
        var (theirs, _) = await api.SignInAsync("theirs");

        var shift = await ShiftAsync(mine, "Мой", "hour", 500m);

        (await SaveAsync(mine, Day(4), new
        {
            shifts = new[] { Placed(shift) },
            sales = Array.Empty<object>(),
            tips = 1_000m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        var seen = await RangeAsync(theirs, Day(1), Day(31));

        Assert.Equal(0m, seen.GetProperty("total_earned").GetDecimal());
        Assert.Empty(await Read(await theirs.GetAsync("/shifter/v1/shifts")).ContinueWith(
            task => task.Result.EnumerateArray().ToArray()));
    }

    [Fact]
    public async Task An_unsigned_request_is_refused()
    {
        var stranger = api.CreateClient();

        var response = await stranger.GetAsync($"/shifter/v1/days?from={Day(1)}&to={Day(31)}");

        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ==== To the kopeck ====

    [Fact]
    public async Task Money_typed_into_a_day_is_kept_to_the_kopeck()
    {
        var (client, _) = await api.SignInAsync("kopecks");
        var shift = await ShiftAsync(client, "День", "hour", 100m);

        var saved = await Read(await SaveAsync(client, Day(5), new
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
                    revenue = (decimal?)1_234.5678m,
                },
            },
            sales = Array.Empty<object>(),
            // Half a kopeck goes up; a floating-point tail goes.
            tips = 1.005m,
            tips_cash = 0.0000000001m,
            deductions = 12.345678901234m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        Assert.Equal(1.01m, saved.GetProperty("tips").GetDecimal());
        Assert.Equal(0m, saved.GetProperty("tips_cash").GetDecimal());
        Assert.Equal(12.35m, saved.GetProperty("fine").GetDecimal());
        Assert.Equal(1_234.57m, saved.GetProperty("shifts")[0].GetProperty("revenue").GetDecimal());

        // And it is what was stored, not only what was echoed.
        var day = (await RangeAsync(client, Day(5), Day(5))).GetProperty("days")[0];

        Assert.Equal("1.01", day.GetProperty("tips").GetRawText());
        Assert.Equal("12.35", day.GetProperty("fine").GetRawText());
    }

    [Fact]
    public async Task A_tiny_tip_is_not_kept_as_a_fraction_of_a_kopeck()
    {
        var (client, _) = await api.SignInAsync("dust");

        var saved = await Read(await SaveAsync(client, Day(6), new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = 0.0000000001m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        Assert.Equal(0m, saved.GetProperty("tips").GetDecimal());
        Assert.Equal(0m, saved.GetProperty("earned").GetDecimal());
    }

    [Fact]
    public async Task An_amount_nobody_earns_in_a_day_is_refused()
    {
        var (client, _) = await api.SignInAsync("toomuch");

        var response = await SaveAsync(client, Day(7), new
        {
            shifts = Array.Empty<object>(),
            sales = Array.Empty<object>(),
            tips = 1_000_000_000m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        });

        Assert.Equal(System.Net.HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task A_share_of_the_pool_on_half_a_kopeck_rounds_up()
    {
        var (client, _) = await api.SignInAsync("poolhalf");

        var pooled = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Общак",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "12:00",
            end_time = "20:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            tip_source = "pool",
            tip_pool_percent = 12.5m,
        }));

        // 12.5% of 1 001 is 125.125.
        var saved = await Read(await SaveAsync(client, Day(10), new
        {
            shifts = new[] { Placed(pooled.GetProperty("id").GetInt32()) },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            tip_pool = 1_001m,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        Assert.Equal(125.13m, saved.GetProperty("tips").GetDecimal());
    }

    [Fact]
    public async Task Nine_hours_twenty_two_at_210_is_1967_on_every_line()
    {
        var (client, _) = await api.SignInAsync("ninetwentytwo");
        var shift = await ShiftAsync(client, "Вечер", "hour", 210m, "18:00", "03:52", breakMinutes: 30);

        (await SaveAsync(client, Day(13), new
        {
            shifts = new[] { Placed(shift) },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        var range = await RangeAsync(client, Day(1), Day(31));
        var day = range.GetProperty("days")[0];

        Assert.Equal(1_967m, day.GetProperty("shifts")[0].GetProperty("earned").GetDecimal());
        Assert.Equal(1_967m, day.GetProperty("earned").GetDecimal());
        Assert.Equal(1_967m, range.GetProperty("total_earned").GetDecimal());
        Assert.DoesNotContain("1967.0000", range.GetRawText());
    }

    [Fact]
    public async Task Amounts_stored_with_a_tail_before_the_rule_leave_rounded()
    {
        var (client, login) = await api.SignInAsync("oldtails");
        var shift = await ShiftAsync(client, "День", "hour", 100m);

        (await SaveAsync(client, Day(20), new
        {
            shifts = new[] { Placed(shift) },
            sales = Array.Empty<object>(),
            tips = 1m,
            tips_cash = (decimal?)null,
            deductions = 1m,
            deduction_reason = (string?)null,
            note = (string?)null,
        })).EnsureSuccessStatusCode();

        // What an older build, or the import, could have left in the row.
        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var user = await db.Users.SingleAsync(entry => entry.Login == login);
            var day = await db.Days.Include(entry => entry.Shifts)
                .SingleAsync(entry => entry.UserId == user.Id && entry.Date == DateOnly.Parse(Day(20)));

            day.Tips = 1.6666666666666700m;
            day.TipsCash = 0.3333333333m;
            day.Deductions = 2.0049999m;
            day.Shifts![0].Revenue = 10.005m;

            await db.SaveChangesAsync();
        }

        var range = await RangeAsync(client, Day(20), Day(20));
        var read = range.GetProperty("days")[0];

        Assert.Equal("1.67", read.GetProperty("tips").GetRawText());
        Assert.Equal("0.33", read.GetProperty("tips_cash").GetRawText());
        Assert.Equal("2.00", read.GetProperty("fine").GetRawText());
        Assert.Equal("10.01", read.GetProperty("shifts")[0].GetProperty("revenue").GetRawText());
        Assert.Equal(800m + 1.67m - 2m, read.GetProperty("earned").GetDecimal());
        Assert.Equal(799.67m, range.GetProperty("total_earned").GetDecimal());

        // The takeout's spreadsheet writes the tips to the kopeck too.
        var export = await client.GetAsync("/shifter/v1/account/export");

        export.EnsureSuccessStatusCode();

        using var zip = new System.IO.Compression.ZipArchive(
            new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        using var sheet = new StreamReader(zip.GetEntry("days.csv")!.Open());

        var row = (await sheet.ReadToEndAsync()).Split("\r\n")[1].Split(';');

        // The day's pay less the fine, as the calendar counts it; the tips
        // in a column of their own.
        Assert.Equal(798m, decimal.Parse(row[3], System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal("1.67", row[4]);
    }
}
