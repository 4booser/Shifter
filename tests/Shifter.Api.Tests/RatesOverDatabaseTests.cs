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

using Shifter.Application.Common.Time;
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

        /// <summary>Takes every request and never answers it, as a bank behind a broken link does; the second bank too.</summary>
        public volatile bool Hangs;

        /// <summary>How many times the second bank was asked.</summary>
        public int AskedMarket;

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(Bank bank) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                var market = request.RequestUri!.Host.Contains("monobank", StringComparison.Ordinal);

                if (market) Interlocked.Increment(ref bank.AskedMarket);

                if (bank.Hangs)
                {
                    if (!market) bank.Asked.Enqueue(DateOnly.MinValue);

                    await Task.Delay(Timeout.Infinite, ct);
                }

                if (market) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };

                var query = request.RequestUri!.Query;
                var at = query.IndexOf("date=", StringComparison.Ordinal) + "date=".Length;
                var date = DateOnly.ParseExact(query.Substring(at, 8), "yyyyMMdd", CultureInfo.InvariantCulture);

                bank.Asked.Enqueue(date);

                var rates = bank.Published.GetValueOrDefault(date) ?? [];
                var body = "[" + string.Join(',', rates.Select(pair =>
                    $"{{\"cc\":\"{pair.Key}\",\"rate\":{pair.Value.ToString(CultureInfo.InvariantCulture)}}}")) + "]";

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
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
    public async Task A_payment_dated_ahead_is_not_given_todays_rate_as_its_own()
    {
        var bank = new Bank();
        using var host = Host(bank);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        await ForgetAsync(host, "SEK");
        await RememberAsync(host, "SEK", today, 3.9m);

        var (client, _) = await api.SignInAsync("rateahead", host);
        var place = await PaidInAsync(client, "SEK", today.AddDays(-3).ToString("yyyy-MM-dd"));

        var saved = await Read(await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            period_from = today.AddDays(-3).ToString("yyyy-MM-dd"),
            period_to = today.ToString("yyyy-MM-dd"),
            amount = 1_000m,
            received_on = today.AddDays(10).ToString("yyyy-MM-dd"),
            location_id = place,
        }));

        // The rate of the day the money arrives is not known yet.
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("rate_to_base").ValueKind);
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("rate_on").ValueKind);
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
    public async Task Each_month_is_converted_at_its_own_rate_and_the_months_add_up_to_the_range()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "TRY");

        // A lira worth more at the end of July than at the end of June.
        await RememberAsync(host, "TRY", new DateOnly(2018, 6, 29), 4.25m);
        await RememberAsync(host, "TRY", new DateOnly(2018, 7, 31), 4.75m);

        var (client, _) = await api.SignInAsync("monthrates", host);

        // 800 lira worked in each month, at two places paying in lira.
        await PaidInAsync(client, "TRY", "2018-06-12");
        await PaidInAsync(client, "TRY", "2018-07-17");

        async Task<JsonElement> ConversionAsync(string from, string to) => (await Read(await client.GetAsync(
                $"/shifter/v1/days?from={from}&to={to}&base=UAH")))
            .GetProperty("conversion");

        var june = await ConversionAsync("2018-06-01", "2018-06-30");
        var july = await ConversionAsync("2018-07-01", "2018-07-31");
        var both = await ConversionAsync("2018-06-01", "2018-07-31");

        // June at June's rate, whether it is asked about alone or with July:
        // 800 × 4.25 + 800 × 4.75, not 1 600 × 4.75.
        Assert.Equal(3_400m, june.GetProperty("total_earned").GetDecimal());
        Assert.Equal(3_800m, july.GetProperty("total_earned").GetDecimal());
        Assert.Equal(7_200m, both.GetProperty("total_earned").GetDecimal());
        Assert.Equal(
            [3_400m, 3_800m],
            both.GetProperty("by_location").EnumerateArray()
                .Select(place => place.GetProperty("converted").GetDecimal())
                .Order());

        // Both rates the range went through are shown, each with its day.
        Assert.Equal(
            ["TRY 4.25 2018-06-29", "TRY 4.75 2018-07-31"],
            both.GetProperty("rates").EnumerateArray().Select(rate =>
                $"{rate.GetProperty("code").GetString()} {rate.GetProperty("rate").GetString()} {rate.GetProperty("on").GetString()}"));

        // A month that is over is not asked about at today's rate.
        Assert.DoesNotContain(bank.Asked, day => day > new DateOnly(2018, 7, 31));
    }

    [Fact]
    public async Task The_base_currency_s_own_rate_is_shown_beside_the_places()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "DKK");
        await RememberAsync(host, "DKK", new DateOnly(2018, 8, 31), 4.4m);

        var (client, _) = await api.SignInAsync("baserate", host);

        // A place in hryvnia, read in kroner: the krone's rate is the whole
        // conversion, and the answer used to list no rate at all.
        await PaidInAsync(client, "UAH", "2018-08-14");

        var conversion = (await Read(await client.GetAsync(
                "/shifter/v1/days?from=2018-08-01&to=2018-08-31&base=DKK")))
            .GetProperty("conversion");

        var rate = Assert.Single(conversion.GetProperty("rates").EnumerateArray());

        Assert.Equal("DKK", rate.GetProperty("code").GetString());
        Assert.Equal("2018-08-31", rate.GetProperty("on").GetString());
        Assert.Equal(181.82m, conversion.GetProperty("total_earned").GetDecimal());
    }

    [Fact]
    public async Task A_payment_kept_without_a_rate_is_converted_at_the_bank_s_rate_for_its_day()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "MDL");

        // Nothing remembered: the bank is asked for the day the lei arrived.
        bank.Published[new DateOnly(2018, 9, 28)] = new() { ["MDL"] = 1.65m };

        var (client, _) = await api.SignInAsync("oldlei", host);
        var place = await PaidInAsync(client, "MDL", "2018-09-03");

        // Written the way payments were before rates were kept: no rate on it.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var owner = (await db.Locations.SingleAsync(row => row.Id == place)).UserId;

            db.Payouts.Add(new Payout
            {
                UserId = owner,
                LocationId = place,
                PeriodFrom = new DateOnly(2018, 9, 1),
                PeriodTo = new DateOnly(2018, 9, 30),
                Amount = 800m,
                ReceivedOn = new DateOnly(2018, 9, 28),
                Currency = "MDL",
            });

            await db.SaveChangesAsync();
        }

        var conversion = (await Read(await client.GetAsync(
                "/shifter/v1/days?from=2018-09-01&to=2018-09-30&base=UAH")))
            .GetProperty("conversion");

        // 800 lei at 1.65.
        Assert.Equal(1_320m, conversion.GetProperty("paid").GetDecimal());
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

    [Fact]
    public async Task A_bank_that_hangs_is_given_up_on_within_the_budget_and_not_asked_again_for_a_while()
    {
        var bank = new Bank { Hangs = true };
        using var host = Host(bank);

        await ForgetAsync(host, "RON");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var found = await OnAsync(host, ["RON"], new DateOnly(2019, 10, 15));

        // One request, cut off at the budget, and no walk back through the
        // week behind a bank that is not answering.
        Assert.Empty(found);
        Assert.True(watch.Elapsed < RateService.Budget + TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");
        Assert.Single(bank.Asked);

        // The next reading knows, and does not wait at all.
        watch.Restart();

        Assert.Empty(await OnAsync(host, ["RON"], new DateOnly(2019, 10, 16)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");
        Assert.Single(bank.Asked);
    }

    [Fact]
    public async Task With_both_banks_hanging_a_range_in_a_foreign_currency_answers_in_seconds_and_names_what_it_could_not_convert()
    {
        var bank = new Bank { Hangs = true };
        using var host = Host(bank);

        await ForgetAsync(host, "GBP");

        var (client, _) = await api.SignInAsync("hungbank", host);

        await PaidInAsync(client, "GBP", "2019-10-07");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var conversion = (await Read(await client.GetAsync(
                "/shifter/v1/days?from=2019-10-01&to=2019-10-31&base=UAH")))
            .GetProperty("conversion");

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"waited {watch.Elapsed}");
        Assert.Equal(["GBP"], conversion.GetProperty("unconverted").EnumerateArray().Select(code => code.GetString()));
        Assert.Equal(1, bank.AskedMarket);

        // Asked again straight away: neither bank is waited on a second time.
        watch.Restart();

        await Read(await client.GetAsync("/shifter/v1/days?from=2019-10-01&to=2019-10-31&base=UAH"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");
        Assert.Single(bank.Asked);
        Assert.Equal(1, bank.AskedMarket);
    }

    [Fact]
    public async Task A_payment_is_written_down_without_waiting_on_the_bank_and_given_its_rate_once_the_bank_is_back()
    {
        var bank = new Bank { Hangs = true };
        using var host = Host(bank);

        await ForgetAsync(host, "CZK");

        var (client, _) = await api.SignInAsync("ratelater", host);
        var place = await PaidInAsync(client, "CZK", "2019-11-04");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var saved = await Read(await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            period_from = "2019-11-01",
            period_to = "2019-11-30",
            amount = 1_000m,
            received_on = "2019-11-05",
            location_id = place,
        }));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"waited {watch.Elapsed}");
        Assert.Equal("CZK", saved.GetProperty("currency").GetString());
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("rate_to_base").ValueKind);
        Assert.Empty(bank.Asked);

        // More hryvnia payments without a rate than one sweep takes, recorded
        // after it. They never get a rate, and must not keep the koruna from
        // getting one.
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var czk = await db.Payouts.SingleAsync(
                payout => payout.Id == saved.GetProperty("id").GetInt32(), TestContext.Current.CancellationToken);

            db.Payouts.AddRange(Enumerable.Range(0, PayoutRateFiller.Batch + 1).Select(_ => new Payout
            {
                UserId = czk.UserId,
                PeriodFrom = czk.PeriodFrom,
                PeriodTo = czk.PeriodTo,
                Amount = 100m,
                ReceivedOn = czk.ReceivedOn,
                Currency = "UAH",
            }));

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // The bank comes back, and the sweep fills the rate in for the day
        // the money arrived.
        bank.Hangs = false;
        bank.Published[new DateOnly(2019, 11, 5)] = new() { ["CZK"] = 1.0512m };

        using (var scope = host.Services.CreateScope())
            Assert.True(await scope.ServiceProvider.GetRequiredService<PayoutRateFiller>()
                .FillAsync(CancellationToken.None) >= 1);

        var listed = (await Read(await client.GetAsync("/shifter/v1/payouts?from=2019-11-01&to=2019-11-30")))
            .EnumerateArray()
            .Single(payout => payout.GetProperty("currency").GetString() == "CZK");

        Assert.Equal(1.0512m, listed.GetProperty("rate_to_base").GetDecimal());
        Assert.Equal("2019-11-05", listed.GetProperty("rate_on").GetString());

        // And the range now counts the payment at that rate.
        var conversion = (await Read(await client.GetAsync(
                "/shifter/v1/days?from=2019-11-01&to=2019-11-30&base=UAH")))
            .GetProperty("conversion");

        Assert.Equal(1_051.2m + (PayoutRateFiller.Batch + 1) * 100m, conversion.GetProperty("paid").GetDecimal());
    }

    [Fact]
    public async Task The_tax_year_counts_each_payment_in_its_own_currency_at_the_rate_of_the_day_it_arrived()
    {
        var bank = new Bank();
        using var host = Host(bank);

        await ForgetAsync(host, "PLN");
        await ForgetAsync(host, "KZT");
        await ForgetAsync(host, "MNT");

        // The złoty's rate is remembered for the day its payment arrived, so
        // the payment carries it; the tenge's is the bank's, asked for later.
        await RememberAsync(host, "PLN", new DateOnly(2019, 12, 10), 11.0479m);
        bank.Published[new DateOnly(2019, 12, 20)] = new() { ["KZT"] = 0.0812m, ["PLN"] = 11.1m };

        var (client, _) = await api.SignInAsync("taxmixed", host);

        var krakow = await PaidInAsync(client, "PLN", "2019-12-02");
        var almaty = await PaidInAsync(client, "KZT", "2019-12-03");

        async Task PayAsync(int place, decimal amount, string on) => (await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            period_from = "2019-12-01",
            period_to = "2019-12-31",
            amount,
            received_on = on,
            location_id = place,
        })).EnsureSuccessStatusCode();

        await PayAsync(krakow, 240m, "2019-12-10");
        await PayAsync(almaty, 16_000m, "2019-12-20");

        (await client.PutAsJsonAsync("/shifter/v1/tax", new
        {
            name = "ФОП 3",
            year = 2019,
            percent = 5m,
            fixed_monthly = (decimal?)null,
            social_monthly = (decimal?)null,
            annual_limit = 10_091_049m,
            basis = "paid",
        })).EnsureSuccessStatusCode();

        var reading = await Read(await client.GetAsync("/shifter/v1/tax/2019?today=2019-12-31"));

        // 240 × 11.0479 + 16 000 × 0.0812, not 16 240.
        Assert.Equal(3_950.70m, reading.GetProperty("income").GetDecimal());
        Assert.Equal(197.54m, reading.GetProperty("on_income").GetDecimal());
        Assert.Equal(0.0004m, reading.GetProperty("limit_used").GetDecimal());
        Assert.Equal("UAH", reading.GetProperty("currency").GetString());
        Assert.Equal(["KZT", "PLN"], reading.GetProperty("currencies").EnumerateArray().Select(code => code.GetString()));
        Assert.Empty(reading.GetProperty("unconverted").EnumerateArray());

        // Counted in złoty for somebody whose app shows złoty: the tenge go
        // through the złoty's rate of the same day.
        var inZloty = await Read(await client.GetAsync("/shifter/v1/tax/2019?today=2019-12-31&base=PLN"));

        Assert.Equal("PLN", inZloty.GetProperty("currency").GetString());
        Assert.Equal(240m + 117.05m, inZloty.GetProperty("income").GetDecimal());

        // Money in a currency with no rate at all is named, kept out of the
        // income, and the share of the ceiling is not guessed at.
        await PayAsync(await PaidInAsync(client, "MNT", "2019-12-04"), 800m, "2019-12-21");

        var partial = await Read(await client.GetAsync("/shifter/v1/tax/2019?today=2019-12-31"));

        Assert.Equal(3_950.70m, partial.GetProperty("income").GetDecimal());
        Assert.Equal(["MNT"], partial.GetProperty("unconverted").EnumerateArray().Select(code => code.GetString()));
        Assert.Equal(JsonValueKind.Null, partial.GetProperty("limit_used").ValueKind);
        Assert.Equal(JsonValueKind.Null, partial.GetProperty("limit_on").ValueKind);
    }

    [Fact]
    public async Task Currency_codes_written_before_they_were_checked_are_read_as_iso_after_the_migration()
    {
        var bank = new Bank();
        using var host = Host(bank);

        var (client, _) = await api.SignInAsync("isocodes", host);
        var hryvnia = await PaidInAsync(client, "UAH", "2018-10-03");
        var zloty = await PaidInAsync(client, "PLN", "2018-10-04");

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        var owner = (await db.Locations.SingleAsync(row => row.Id == hryvnia)).UserId;

        // The way people typed them before a code had to be one.
        await db.Locations.Where(row => row.Id == hryvnia)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Currency, "грн."));
        await db.Locations.Where(row => row.Id == zloty)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Currency, " pln"));

        db.Payouts.Add(new Payout
        {
            UserId = owner,
            LocationId = hryvnia,
            PeriodFrom = new DateOnly(2018, 10, 1),
            PeriodTo = new DateOnly(2018, 10, 31),
            Amount = 500m,
            ReceivedOn = new DateOnly(2018, 10, 31),
            Currency = "ГРН",
        });

        // Not money at all: three letters nobody can read a currency into.
        db.Payouts.Add(new Payout
        {
            UserId = owner,
            LocationId = zloty,
            PeriodFrom = new DateOnly(2018, 10, 1),
            PeriodTo = new DateOnly(2018, 10, 31),
            Amount = 1m,
            ReceivedOn = new DateOnly(2018, 10, 31),
            Currency = "руб",
        });

        await db.SaveChangesAsync();

        // The migration's own statements, run over these rows.
        var migration = new Shifter.src.Infrastructure.Persistence.Migrations.CurrencyCodesReadAsIso();

        foreach (var statement in migration.UpOperations
                     .OfType<Microsoft.EntityFrameworkCore.Migrations.Operations.SqlOperation>())
            // Braces doubled: a raw statement is a format string here, and the
            // migration's pattern has a {3} in it.
            await db.Database.ExecuteSqlRawAsync(statement.Sql.Replace("{", "{{").Replace("}", "}}"));

        Assert.Equal("UAH", (await db.Locations.AsNoTracking().SingleAsync(row => row.Id == hryvnia)).Currency);
        Assert.Equal("PLN", (await db.Locations.AsNoTracking().SingleAsync(row => row.Id == zloty)).Currency);
        Assert.Equal(
            ["UAH", "руб"],
            (await db.Payouts.AsNoTracking().Where(row => row.UserId == owner).Select(row => row.Currency).ToArrayAsync())
                .Order(StringComparer.Ordinal));
    }

    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    [Fact]
    public async Task The_sweep_leaves_a_payment_dated_on_Kyivs_new_day_alone_until_the_bank_has_that_day_too()
    {
        // Half past midnight in Kyiv on the 15th is still the 14th in UTC, the
        // date the bank's rates are filed under and the save goes by.
        var clock = new Hands(new DateTime(2033, 1, 14, 22, 30, 0, DateTimeKind.Utc));
        var bank = new Bank();
        using var host = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IHttpClientFactory>(bank);
            services.AddSingleton(new AppClock(time: clock));
        }));

        await ForgetAsync(host, "GEL");

        // A rate is there to be had, so a sweep that takes the payment up gives it one.
        await RememberAsync(host, "GEL", DateOnly.FromDateTime(DateTime.UtcNow), 15.2m);

        var (_, login) = await api.SignInAsync("ratekyivnight", host);
        int id;

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
            var owner = await db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(TestContext.Current.CancellationToken);
            var payout = new Payout
            {
                UserId = owner,
                PeriodFrom = new DateOnly(2033, 1, 1),
                PeriodTo = new DateOnly(2033, 1, 31),
                Amount = 100m,
                ReceivedOn = new DateOnly(2033, 1, 15),
                Currency = "GEL",
            };

            db.Payouts.Add(payout);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            id = payout.Id;
        }

        async Task<decimal?> SweptAsync()
        {
            using var scope = host.Services.CreateScope();

            await scope.ServiceProvider.GetRequiredService<PayoutRateFiller>().FillAsync(CancellationToken.None);

            return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Payouts
                .Where(payout => payout.Id == id)
                .Select(payout => payout.RateToBase)
                .SingleAsync(TestContext.Current.CancellationToken);
        }

        Assert.Null(await SweptAsync());

        // Once the 15th has come in UTC as well, the sweep takes it up.
        clock.Now = new DateTime(2033, 1, 15, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal(15.2m, await SweptAsync());
    }
}
