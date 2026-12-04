using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Money;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>What a currency was worth on a day: remembered in the database, asked of the bank only when it is not.</summary>
[Collection("api")]
public sealed class RatesOverDatabaseTests(Api api)
{
    /// <summary>A bank that publishes what the test says, on the days it says, and remembers every day it was asked about.</summary>
    private sealed class Bank : IHttpClientFactory
    {
        public readonly Dictionary<DateOnly, Dictionary<string, decimal>> Published = [];
        public readonly ConcurrentQueue<DateOnly> Asked = new();

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Bank bank) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var query = request.RequestUri!.Query;
                var at = query.IndexOf("date=", StringComparison.Ordinal) + "date=".Length;
                var date = DateOnly.ParseExact(query.Substring(at, 8), "yyyyMMdd", CultureInfo.InvariantCulture);

                bank.Asked.Enqueue(date);

                var rates = bank.Published.GetValueOrDefault(date) ?? [];
                var body = "[" + string.Join(',', rates.Select(pair =>
                    $"{{\"cc\":\"{pair.Key}\",\"rate\":{pair.Value.ToString(CultureInfo.InvariantCulture)}}}")) + "]";

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                });
            }
        }
    }

    private WebApplicationFactory<Program> Host(Bank bank) => api.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services => services.AddSingleton<IHttpClientFactory>(bank)));

    /// <summary>Each test owns one code and clears it first, so what another run stored cannot answer for this one.</summary>
    private static async Task ForgetAsync(WebApplicationFactory<Program> host, string code)
    {
        using var scope = host.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<ShifterDbContext>()
            .ExchangeRates.Where(rate => rate.Code == code).ExecuteDeleteAsync();
    }

    private static async Task RememberAsync(WebApplicationFactory<Program> host, string code, DateOnly on, decimal rate)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        db.ExchangeRates.Add(new ExchangeRate { Code = code, Date = on, Rate = rate });

        await db.SaveChangesAsync();
    }

    private static async Task<Dictionary<string, (decimal Rate, DateOnly On)>> OnAsync(
        WebApplicationFactory<Program> host, string[] codes, DateOnly date)
    {
        using var scope = host.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<RateService>()
            .OnAsync(codes, date, CancellationToken.None);
    }

    [Fact]
    public async Task A_rate_remembered_within_the_week_is_used_without_asking_the_bank()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "ILS");
        await RememberAsync(host, "ILS", new DateOnly(2019, 3, 1), 7.25m);

        // Four days later, and the newest of two remembered days wins.
        await RememberAsync(host, "ILS", new DateOnly(2019, 2, 27), 7.1m);

        var found = await OnAsync(host, ["ils"], new DateOnly(2019, 3, 5));

        Assert.Equal((7.25m, new DateOnly(2019, 3, 1)), found["ILS"]);
        Assert.Empty(bank.Asked);
    }

    [Fact]
    public async Task Over_a_weekend_the_rate_is_walked_back_to_the_last_day_the_bank_published()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "NOK");

        // Published on the Friday; asked about on the Sunday.
        bank.Published[new DateOnly(2019, 4, 5)] = new() { ["NOK"] = 3.1415m };

        var found = await OnAsync(host, ["NOK"], new DateOnly(2019, 4, 7));

        Assert.Equal((3.1415m, new DateOnly(2019, 4, 5)), found["NOK"]);
        Assert.Equal(
            [new DateOnly(2019, 4, 7), new DateOnly(2019, 4, 6), new DateOnly(2019, 4, 5)],
            bank.Asked.ToArray());

        // Remembered under the day it was published, so the next question
        // about that weekend is answered here.
        var again = await OnAsync(host, ["NOK"], new DateOnly(2019, 4, 6));

        Assert.Equal((3.1415m, new DateOnly(2019, 4, 5)), again["NOK"]);
        Assert.Equal(3, bank.Asked.Count);
    }

    [Fact]
    public async Task A_day_in_the_future_is_asked_about_as_today()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "SEK");

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        // Published on the eve too, so a run that crosses midnight between
        // this line and the service's own clock still has its answer.
        bank.Published[today] = new() { ["SEK"] = 3.9m };
        bank.Published[today.AddDays(1)] = new() { ["SEK"] = 3.9m };

        var found = await OnAsync(host, ["SEK"], today.AddDays(30));
        var asked = Assert.Single(bank.Asked);

        // Asked about the day it is, not the day it was asked for.
        Assert.True(asked == today || asked == today.AddDays(1), $"asked about {asked}");
        Assert.Equal((3.9m, asked), found["SEK"]);
    }

    [Fact]
    public async Task The_hryvnia_is_never_asked_for()
    {
        var bank = new Bank();
        using var host = Host(bank);

        // Codes nobody converts read as the hryvnia too.
        var found = await OnAsync(host, ["UAH", "uah", "XYZ"], new DateOnly(2019, 5, 6));

        Assert.Empty(found);
        Assert.Empty(bank.Asked);
    }

    [Fact]
    public async Task Eight_days_without_a_rate_is_no_rate_and_nothing_is_converted()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "HUF");

        // Something nine days back is out of reach, both remembered and published.
        await RememberAsync(host, "HUF", new DateOnly(2019, 6, 6), 0.0912m);
        bank.Published[new DateOnly(2019, 6, 6)] = new() { ["HUF"] = 0.0912m };

        var found = await OnAsync(host, ["HUF"], new DateOnly(2019, 6, 15));

        Assert.Empty(found);

        // Today and the seven days before it, and not a day further.
        Assert.Equal(8, bank.Asked.Count);
        Assert.Equal(new DateOnly(2019, 6, 8), bank.Asked.Min());

        Assert.Null(RateService.Convert(100m, "HUF", "UAH", found));
    }

    [Fact]
    public async Task Only_the_codes_with_nothing_remembered_are_asked_for()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "CHF");
        await ForgetAsync(host, "CAD");
        await RememberAsync(host, "CHF", new DateOnly(2019, 7, 10), 41.5m);

        bank.Published[new DateOnly(2019, 7, 10)] = new() { ["CHF"] = 99m, ["CAD"] = 30.25m };

        var found = await OnAsync(host, ["CHF", "CAD"], new DateOnly(2019, 7, 10));

        // The remembered franc is not overwritten by what the bank says now.
        Assert.Equal(41.5m, found["CHF"].Rate);
        Assert.Equal(30.25m, found["CAD"].Rate);
        Assert.Equal([new DateOnly(2019, 7, 10)], bank.Asked.ToArray());

        // Through the hryvnia, at both remembered rates.
        Assert.Equal(137.19m, RateService.Convert(100m, "CHF", "CAD", found));
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A place paying a hundred an hour in its own currency, one eight-hour shift worked there on a day.</summary>
    private static async Task<int> PaidInAsync(HttpClient client, string currency, string date)
    {
        var place = (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = $"В {currency}",
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 1,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            currency,
        }))).GetProperty("id").GetInt32();

        var shift = (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = currency,
            location_id = place,
            start_time = "10:00",
            end_time = "18:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = false,
        }))).GetProperty("id").GetInt32();

        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date}", new
        {
            shifts = new[] { new { shift_id = shift, worked = true, needs_cover = false } },
            sales = Array.Empty<object>(),
            deductions = 0m,
        }));

        return place;
    }

    [Fact]
    public async Task A_place_in_a_currency_the_bank_does_not_quote_is_left_unconverted_rather_than_read_as_hryvnia()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "KZT");
        await ForgetAsync(host, "MNT");

        bank.Published[new DateOnly(2019, 8, 31)] = new() { ["KZT"] = 0.066m, ["USD"] = 25.1m };

        var (client, _) = await api.SignInAsync("tenge", host);

        // Tenge the bank quotes; tugriks it does not.
        await PaidInAsync(client, "KZT", "2019-08-05");
        var tugrik = await PaidInAsync(client, "MNT", "2019-08-06");

        (await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            period_from = "2019-08-01",
            period_to = "2019-08-31",
            amount = 800m,
            received_on = "2019-08-31",
            location_id = tugrik,
        })).EnsureSuccessStatusCode();

        var conversion = (await Read(await client.GetAsync(
                "/shifter/v1/days?from=2019-08-01&to=2019-08-31&base=UAH")))
            .GetProperty("conversion");

        var places = conversion.GetProperty("by_location").EnumerateArray()
            .ToDictionary(place => place.GetProperty("currency").GetString()!);

        // 800 tenge at 0.066.
        Assert.Equal(52.8m, places["KZT"].GetProperty("converted").GetDecimal());

        // 800 tugriks have no rate: no figure, named as unconverted, and kept
        // out of the total rather than counted as 800 hryvnia.
        Assert.Equal(JsonValueKind.Null, places["MNT"].GetProperty("converted").ValueKind);
        Assert.Equal(["MNT"], conversion.GetProperty("unconverted").EnumerateArray().Select(code => code.GetString()));
        Assert.Equal(52.8m, conversion.GetProperty("total_earned").GetDecimal());

        // A payment in tugriks is not added up as hryvnia either.
        Assert.Equal(JsonValueKind.Null, conversion.GetProperty("paid").ValueKind);

        // The bank was never asked about a code it does not publish.
        Assert.All(bank.Asked, day => Assert.Equal(new DateOnly(2019, 8, 31), day));
    }

    [Fact]
    public async Task A_code_the_bank_leaves_out_of_its_list_is_not_walked_back_for()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "AMD");

        // The bank publishes a list for the day without the dram in it.
        bank.Published[new DateOnly(2019, 9, 10)] = new() { ["USD"] = 25.1m };

        var found = await OnAsync(host, ["AMD"], new DateOnly(2019, 9, 10));

        Assert.Empty(found);
        Assert.Equal([new DateOnly(2019, 9, 10)], bank.Asked.ToArray());
    }

    [Fact]
    public async Task A_place_takes_only_a_real_currency_code()
    {
        var (client, _) = await api.SignInAsync("isocode");

        var refused = await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = "Нигде",
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 1,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            currency = "XYZ",
        });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var taken = await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name = "Алматы",
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 1,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            currency = "kzt",
        });

        Assert.Equal("KZT", (await Read(taken)).GetProperty("currency").GetString());
    }
}
