using System.Net.Http.Json;

using Shifter.Api.Middlewares;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The SQL counter, and the budgets it exists to hold.</summary>
[Collection("api")]
public sealed class QueryBudgetTests(Api api)
{
    /// <summary>Asks the middleware to measure one request, returns the count.</summary>
    private static async Task<int> CountAsync(HttpClient client, string url, object? post = null)
    {
        using var request = post is null
            ? new HttpRequestMessage(HttpMethod.Get, url)
            : new HttpRequestMessage(HttpMethod.Post, url) { Content = System.Net.Http.Json.JsonContent.Create(post) };

        request.Headers.Add(QueryCountMiddleware.Ask, "1");

        var response = await client.SendAsync(request);

        response.EnsureSuccessStatusCode();

        return int.Parse(response.Headers.GetValues(QueryCountMiddleware.Answer).Single());
    }

    /// <summary>Measures one save, returns the count and the version it left the day on.</summary>
    private static async Task<(int Queries, int Version)> CountSaveAsync(
        HttpClient client, string date, int shift, int sale, decimal tips, int? version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/shifter/v1/days/{date}")
        {
            Content = JsonContent.Create(new
            {
                shifts = new[] { new { shift_id = shift, worked = true } },
                sales = new[] { new { sales_id = sale, quantity = 2 } },
                tips,
                tips_cash = (decimal?)null,
                deductions = 0m,
                deduction_reason = (string?)null,
                note = (string?)null,
                version,
            }),
        };

        request.Headers.Add(QueryCountMiddleware.Ask, "1");

        var response = await client.SendAsync(request);

        response.EnsureSuccessStatusCode();

        var saved = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return (
            int.Parse(response.Headers.GetValues(QueryCountMiddleware.Answer).Single()),
            saved.RootElement.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task The_counter_counts_itself_before_counting_anything_else()
    {
        var (client, _) = await api.SignInAsync("counter");

        var counted = await CountAsync(client, "/shifter/v1/days?from=2026-06-01&to=2026-06-30");

        // Not a budget — an existence proof. Zero here means the interceptor
        // fell out of the options, and every budget below is vacuously green.
        Assert.True(counted > 0, "The query counter reported zero for a request that certainly queried.");
    }

    [Fact]
    public async Task A_month_view_stays_inside_its_query_budget()
    {
        var (client, _) = await api.SignInAsync("budget");

        var shift = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Смена",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "10:00",
            end_time = "18:00",
            salary_period = "hour",
            salary_amount = 150m,
            break_minutes = 0,
        });

        shift.EnsureSuccessStatusCode();

        var shiftId = System.Text.Json.JsonDocument.Parse(
            await shift.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        // Twenty worked days: a busy month, not a toy one.
        for (var day = 1; day <= 20; day++)
        {
            (await client.PutAsJsonAsync($"/shifter/v1/days/2026-06-{day:00}", new
            {
                shifts = new[]
                {
                    new
                    {
                        shift_id = shiftId,
                        worked = true,
                        needs_cover = false,
                        actual_start = (string?)null,
                        actual_end = (string?)null,
                        break_minutes = (int?)null,
                        revenue = (decimal?)null,
                    },
                },
                sales = Array.Empty<object>(),
                tips = 200m,
                tips_cash = (decimal?)null,
                deductions = 0m,
                deduction_reason = (string?)null,
                note = (string?)null,
            })).EnsureSuccessStatusCode();
        }

        var month = await CountAsync(client, "/shifter/v1/days?from=2026-06-01&to=2026-06-30");
        var everything = await CountAsync(client, "/shifter/v1/days?from=2020-01-01&to=2029-12-31");

        // Exact, so a read that comes back is seen: the days with the weeks
        // around them, read once; where their owner is, for the hours of the
        // shifts on them and for their today, asked once between the two;
        // payouts, events, places and what the work cost. «Всё время» is the same shape as a month.
        Assert.Equal(6, month);
        Assert.Equal(month, everything);

        // Statistics: a run of months, and the badges over all of time. The
        // days and their places once, whatever the length of the run.
        var quarter = await CountAsync(client, "/shifter/v1/days/monthly?from=2026-04-01&to=2026-06-30");
        var fourYears = await CountAsync(client, "/shifter/v1/days/monthly?from=2023-01-01&to=2026-12-31");
        var badges = await CountAsync(client, "/shifter/v1/badges");

        Assert.Equal(3, quarter);
        Assert.Equal(quarter, fourYears);
        Assert.Equal(quarter, badges);
    }

    [Fact]
    public async Task The_day_page_under_the_calendar_stays_inside_its_budget()
    {
        // The example account: a busy month, last month behind it, a plan and
        // payouts ahead, a goal. What the calendar opens on, nearly always.
        var client = api.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        var started = System.Text.Json.JsonDocument.Parse(
            await (await client.PostAsync("/shifter/v1/demo", null)).Content.ReadAsStringAsync()).RootElement;

        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        var today = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");

        // The first request of a session also proves the session is alive,
        // which every page pays once and none of these owes.
        (await client.GetAsync("/shifter/v1/account")).EnsureSuccessStatusCode();

        var page = await CountAsync(client, $"/shifter/v1/brief/blocks?date={today}&lang=ru&with=facts");
        var blocks = await CountAsync(client, $"/shifter/v1/brief/blocks?date={today}&lang=ru");
        var facts = await CountAsync(client, $"/shifter/v1/brief/facts?date={today}");

        // The blocks and the facts the chart draws, in one request: the month
        // is read once, with last month and the days ahead in the same read of
        // the days, and the reconciliation once. It was 35, and 13 more for the
        // facts, when each part read its own month. A ceiling rather than an exact count, because what
        // the example holds moves with the real date: a month with nothing
        // left to plan, or nothing due, skips a read.
        Assert.InRange(page, 1, 14);

        // The facts ride along for nothing.
        Assert.Equal(page, blocks);

        // The facts alone, for the builds that still ask for them apart.
        Assert.InRange(facts, 1, 12);
    }

    [Fact]
    public async Task A_save_costs_the_same_however_many_goals_are_watching()
    {
        var (client, _) = await api.SignInAsync("savebudget");

        var shift = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Смена",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "10:00",
            end_time = "18:00",
            salary_period = "hour",
            salary_amount = 150m,
            break_minutes = 0,
        });

        shift.EnsureSuccessStatusCode();

        var shiftId = System.Text.Json.JsonDocument.Parse(
            await shift.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        var sale = await client.PostAsJsonAsync(
            "/shifter/v1/sales", new { name = "Вино", price = 300m, percentage = 10m });

        sale.EnsureSuccessStatusCode();

        var saleId = System.Text.Json.JsonDocument.Parse(
            await sale.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        // A busy month around the day being typed into, so that a goal priced
        // inside the request would have all of it to read.
        for (var day = 1; day <= 20; day++)
            await CountSaveAsync(client, $"2026-06-{day:00}", shiftId, saleId, 200m, null);

        var (first, version) = await CountSaveAsync(client, "2026-06-25", shiftId, saleId, 200m, null);
        var (plain, unwatched) = await CountSaveAsync(client, "2026-06-25", shiftId, saleId, 210m, version);

        foreach (var period in new[] { "day", "week", "month" })
        {
            (await client.PutAsJsonAsync("/shifter/v1/goals", new
            {
                period,
                amount = 9_999_999m,
                anchor = (DateOnly?)null,
                note = (string?)null,
            })).EnsureSuccessStatusCode();
        }

        var (watched, _) = await CountSaveAsync(client, "2026-06-25", shiftId, saleId, 220m, unwatched);

        // Tight on purpose, unlike the ceilings around it. The version, the
        // templates, the positions, the day, the write and its audit line: a
        // tip is typed with somebody waiting, and the check this guards against
        // coming back cost twenty more. A day's first save pays one more, for
        // asking whether there is a fresh audit line to fold into. And a save
        // with shifts in it asks once where its owner is, so the night the
        // clocks change on comes back with the hours it really lasted.
        Assert.InRange(first, 1, 8);
        Assert.InRange(plain, 1, 7);
        Assert.Equal(plain, watched);
    }

    [Fact]
    public async Task The_heavy_pages_stay_inside_their_budgets_too()
    {
        var (client, login) = await api.SignInAsync("heavy");

        var place = await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = "Бар",
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 10,
            pay_anchor = (DateOnly?)null,
            overtime_weekly_hours = 60d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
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
        });

        place.EnsureSuccessStatusCode();

        var placeId = System.Text.Json.JsonDocument.Parse(
            await place.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        var shift = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Смена",
            symbol = (string?)null,
            location_id = placeId,
            start_time = "10:00",
            end_time = "18:00",
            salary_period = "hour",
            salary_amount = 150m,
            break_minutes = 0,
        });

        shift.EnsureSuccessStatusCode();

        var shiftId = System.Text.Json.JsonDocument.Parse(
            await shift.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        for (var day = 1; day <= 20; day++)
        {
            (await client.PutAsJsonAsync($"/shifter/v1/days/2026-06-{day:00}", new
            {
                shifts = new[]
                {
                    new
                    {
                        shift_id = shiftId,
                        worked = true,
                        needs_cover = false,
                        actual_start = (string?)null,
                        actual_end = (string?)null,
                        break_minutes = (int?)null,
                        revenue = (decimal?)null,
                    },
                },
                sales = Array.Empty<object>(),
                tips = 200m,
                tips_cash = (decimal?)null,
                deductions = 0m,
                deduction_reason = (string?)null,
                note = (string?)null,
            })).EnsureSuccessStatusCode();
        }

        // A team with a rota to read.
        var team = await client.PostAsJsonAsync("/shifter/v1/teams", new { name = "Команда" });

        team.EnsureSuccessStatusCode();

        var teamId = System.Text.Json.JsonDocument.Parse(
            await team.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetInt32();

        var schedule = await CountAsync(client, "/shifter/v1/payouts/schedule?from=2026-06-01&to=2026-06-30");
        var history = await CountAsync(client, "/shifter/v1/history?money=true");
        var rota = await CountAsync(client, $"/shifter/v1/teams/{teamId}/rota?from=2026-06-01&to=2026-06-30");

        // Deliberately loose ceilings: the failure these hunt is O(days) or
        // O(members×days), which lands in the hundreds. A tightened budget
        // is a follow-up once the shape is guaranteed.
        Assert.InRange(schedule, 1, 25);
        Assert.InRange(history, 1, 15);
        Assert.InRange(rota, 1, 20);

        // A chat question now reads the payout reconciliation too (wave 69);
        // this is the ceiling that notices if that read ever goes O(days).
        var ask = await CountAsync(client, "/shifter/v1/assistant/ask", new
        {
            text = "сколько я заработал в июне?",
            from = "2026-06-01",
            to = "2026-06-30",
            today = "2026-06-30",
        });

        Assert.InRange(ask, 1, 30);
    }
}

