using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Mail;
using Shifter.Infrastructure.Repositories.Interfaces;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Every surface that says what work came to says the calendar's figure: the income statement, the
/// accountant's CSV, the tax card on the earned basis, the monthly letter and the chronicle, month by month and over a
/// year, to the kopeck.</summary>
[Collection("api")]
public sealed class SurfacesAgreeOverHttpTests(Api api)
{
    /// <summary>The clock the example account is read on, as the money golden test reads it.</summary>
    private static readonly DateTime Noon = new(2026, 1, 20, 10, 0, 0, DateTimeKind.Utc);

    private static readonly DateOnly Today = DateOnly.FromDateTime(Noon);

    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    private sealed class Stopped(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private WebApplicationFactory<Program> Host() => api.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton(new AppClock(time: new Stopped(Noon)))));

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement> DaysAsync(HttpClient client, DateOnly from, DateOnly to)
        => await Read(await client.GetAsync($"/shifter/v1/days?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"));

    /// <summary>The CSV's "earned" per month, every currency of the month added: the account is in one.</summary>
    private static async Task<Dictionary<string, decimal>> SheetAsync(HttpClient client, DateOnly from, DateOnly to)
    {
        var response = await client.GetAsync($"/shifter/v1/papers/accountant.csv?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        var text = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, text);

        return text.TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(line => line.Split(';'))
            .GroupBy(row => row[0])
            .ToDictionary(group => group.Key, group => group.Sum(row => decimal.Parse(row[4], Ru)));
    }

    /// <summary>The statement's "earned in total", per currency.</summary>
    private static async Task<Dictionary<string, decimal>> StatementAsync(HttpClient client, DateOnly from, DateOnly to)
    {
        var response = await client.GetAsync($"/shifter/v1/papers/income.pdf?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = UglyToad.PdfPig.PdfDocument.Open(await response.Content.ReadAsByteArrayAsync());

        var text = Regex.Replace(
            string.Join(' ', document.GetPages().SelectMany(page => page.GetWords()).Select(word => word.Text))
                .Replace(' ', ' ')
                .Replace(' ', ' '),
            @"\s+",
            " ");

        return Regex.Matches(text, @"Итого начислено: ([\d ]+,\d\d) ([A-Z]{3})")
            .ToDictionary(match => match.Groups[2].Value, match => decimal.Parse(match.Groups[1].Value.Replace(" ", ""), Ru));
    }

    private static async Task<decimal> TaxIncomeAsync(HttpClient client, int year)
    {
        (await client.PutAsJsonAsync("/shifter/v1/tax", new
        {
            name = "ФОП",
            year,
            percent = 5m,
            fixed_monthly = (decimal?)null,
            social_monthly = (decimal?)null,
            annual_limit = (decimal?)null,
            basis = "earned",
        })).EnsureSuccessStatusCode();

        var card = await Read(await client.GetAsync($"/shifter/v1/tax/{year}?today={Today:yyyy-MM-dd}"));

        return card.GetProperty("income").GetDecimal();
    }

    private async Task<MonthlyLetter.Facts> LetterAsync(WebApplicationFactory<Program> host, int userId, DateOnly month)
    {
        using var scope = host.Services.CreateScope();

        return await MonthlyLetterService.FactsAsync(
            scope.ServiceProvider.GetRequiredService<IShifterQuery>(),
            userId,
            month,
            month.AddMonths(1).AddDays(-1),
            Today,
            CancellationToken.None);
    }

    /// <summary>Holds every surface against the calendar for the months of the range, the range whole, and the record.</summary>
    private async Task AgreeAsync(WebApplicationFactory<Program> host, HttpClient client, DateOnly from, DateOnly to)
    {
        var userId = (await Read(await client.GetAsync("/shifter/v1/account"))).GetProperty("id").GetInt32();

        var sheet = await SheetAsync(client, from, to);

        // Month by month: the CSV and the letter say what the calendar says.
        for (var month = from; month <= to; month = month.AddMonths(1))
        {
            var last = month.AddMonths(1).AddDays(-1);
            var calendar = await DaysAsync(client, month, last);
            var earned = calendar.GetProperty("total_earned").GetDecimal();

            Assert.Equal(earned, sheet.GetValueOrDefault(month.ToString("yyyy-MM")));

            var letter = await LetterAsync(host, userId, month);

            Assert.Equal(earned, letter.Earned);
            Assert.Equal(calendar.GetProperty("tips_earned").GetDecimal(), letter.Tips);
        }

        // The range whole: the statement's total is the calendar's, and the
        // sum of the months is too.
        var whole = await DaysAsync(client, from, to);
        var total = whole.GetProperty("total_earned").GetDecimal();

        Assert.Equal(total, sheet.Values.Sum());
        Assert.Equal(total, (await StatementAsync(client, from, to)).Values.Sum());

        // Each calendar year the range touches: the tax card on the earned
        // basis counts what the calendar says the year came to.
        foreach (var year in Enumerable.Range(from.Year, to.Year - from.Year + 1))
        {
            var calendarYear = await DaysAsync(client, new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));

            Assert.Equal(calendarYear.GetProperty("total_earned").GetDecimal(), await TaxIncomeAsync(client, year));
        }

        // The chronicle: every place over the whole record, as the calendar
        // adds that place up over the same days.
        var chapters = (await Read(await client.GetAsync("/shifter/v1/papers/chronicle"))).EnumerateArray().ToArray();

        Assert.NotEmpty(chapters);

        var first = chapters.Min(chapter => DateOnly.Parse(chapter.GetProperty("first_day").GetString()!));
        var lastDay = chapters.Max(chapter => DateOnly.Parse(chapter.GetProperty("last_day").GetString()!));
        var record = await DaysAsync(client, first, lastDay);

        foreach (var chapter in chapters)
        {
            var place = record.GetProperty("by_location").EnumerateArray()
                .Single(total => total.GetProperty("location_id").GetInt32() == chapter.GetProperty("location_id").GetInt32());

            Assert.Equal(place.GetProperty("earned").GetDecimal(), chapter.GetProperty("earned").GetDecimal());
        }

        Assert.Equal(
            record.GetProperty("total_earned").GetDecimal(),
            chapters.Sum(chapter => chapter.GetProperty("earned").GetDecimal()));
    }

    [Fact]
    public async Task The_example_account_reads_the_same_on_every_surface()
    {
        using var host = Host();

        var client = host.CreateClient();

        // An address of its own: the example is rationed by address.
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.31.9.2");

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        // Nights at a premium, tips and fines are in the example; a figure
        // without them would agree for the wrong reason.
        var december = await DaysAsync(client, new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 31));

        Assert.True(december.GetProperty("premium_earned").GetDecimal() > 0m);
        Assert.True(december.GetProperty("deductions").GetDecimal() > 0m);

        await AgreeAsync(host, client, new DateOnly(2025, 7, 1), new DateOnly(2026, 1, 31));
    }

    // ==== A world with every kind of money in it ====

    private static async Task<int> IdOf(HttpResponseMessage response) => (await Read(response)).GetProperty("id").GetInt32();

    private static async Task<int> PlaceAsync(
        HttpClient client, string name, decimal night = 1m, decimal tipOut = 0m, decimal salesTipOut = 0m, decimal meal = 0m)
        => await IdOf(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 1,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = night,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = tipOut,
            tip_out_of_sales_percent = salesTipOut,
            meal_deduction = meal,
            tax_percent = 0m,
            tax_tips = false,
            holiday_percent = 0m,
            currency = "UAH",
        }));

    private static async Task<int> ShiftAsync(HttpClient client, int place, string name, string period, decimal amount, string start, string end)
        => await IdOf(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name,
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = period,
            salary_amount = amount,
            break_minutes = 0,
            auto_clock = false,
        }));

    [Fact]
    public async Task A_night_a_salary_a_weekly_wage_sales_tip_out_and_fines_read_the_same_on_every_surface()
    {
        using var host = Host();

        var (client, _) = await api.SignInAsync("surfaces", host);

        var bar = await PlaceAsync(client, "Бар", night: 1.5m, tipOut: 10m, salesTipOut: 2m, meal: 45m);
        var office = await PlaceAsync(client, "Офис");
        var cafe = await PlaceAsync(client, "Кафе");

        // 22:00–06:00 at 100 an hour, every hour at night at half again.
        var night = await ShiftAsync(client, bar, "Ночь", "hour", 100m, "22:00", "06:00");
        var salary = await ShiftAsync(client, office, "Оклад", "month", 30_000m, "09:00", "17:00");
        var week = await ShiftAsync(client, cafe, "Неделя", "week", 7_000m, "10:00", "16:00");

        var wine = await IdOf(await client.PostAsJsonAsync("/shifter/v1/sales", new { name = "Вино", price = 300m, percentage = 10m }));

        for (var date = new DateOnly(2025, 10, 1); date <= new DateOnly(2025, 11, 30); date = date.AddDays(1))
        {
            List<int> shifts = [];

            // Nights at the bar Friday to Sunday, and every night of one week
            // in October, which goes past forty hours.
            if (date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday
                || (date >= new DateOnly(2025, 10, 20) && date <= new DateOnly(2025, 10, 24)))
                shifts.Add(night);

            if (date.DayOfWeek == DayOfWeek.Monday) shifts.Add(salary);

            // The café Wednesday to Friday: the week of 29 October crosses
            // into November, and a third of 7 000 is no whole kopeck.
            if (date.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday or DayOfWeek.Friday) shifts.Add(week);

            if (shifts.Count == 0) continue;

            var atTheBar = shifts.Contains(night);

            (await client.PutAsJsonAsync($"/shifter/v1/days/{date:yyyy-MM-dd}", new
            {
                shifts = shifts.Select(shift => new { shift_id = shift, worked = true, needs_cover = false }).ToArray(),
                sales = atTheBar && date.DayOfWeek == DayOfWeek.Saturday
                    ? new[] { new { sales_id = wine, quantity = 3 } }
                    : [],
                tips = atTheBar ? 400m + date.Day : (decimal?)null,
                deductions = date == new DateOnly(2025, 11, 15) ? 150m : 0m,
            })).EnsureSuccessStatusCode();
        }

        // The night alone, on a day with nothing else: twelve hundred, on the
        // day and in the calendar's premium.
        var lone = await DaysAsync(client, new DateOnly(2025, 10, 5), new DateOnly(2025, 10, 5));
        var sunday = lone.GetProperty("days").EnumerateArray().Single();

        Assert.Equal(400m, sunday.GetProperty("premium").GetDecimal());
        Assert.Equal(
            1_200m + 405m - 40.5m - 45m,
            sunday.GetProperty("earned").GetDecimal());

        var october = await DaysAsync(client, new DateOnly(2025, 10, 1), new DateOnly(2025, 10, 31));

        foreach (var name in new[] { "premium_earned", "overtime_earned", "period_earned", "sales_earned", "tip_out", "deductions" })
            Assert.True(october.GetProperty(name).GetDecimal() > 0m, name);

        await AgreeAsync(host, client, new DateOnly(2025, 10, 1), new DateOnly(2025, 11, 30));
    }
}
