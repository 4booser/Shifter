using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using UglyToad.PdfPig;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// Every surface that states what work was worth, written down once and held
/// against the files in Golden/. A change to how money is counted has to show
/// up here as a change to those files, line by line, so that nobody moves a
/// figure by accident and everybody can see which figures a deliberate change
/// moved. SHIFTER_GOLDEN_UPDATE=1 rewrites the files instead of comparing.
/// </summary>
[Collection("api")]
public sealed class MoneyGoldenTests(Api api)
{
    /// <summary>The clock the whole world is read on: after every day in it, so nothing is still being worked.</summary>
    private static readonly DateTime Noon = new(2026, 1, 20, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>Hryvnia per euro, the same on every day, with digits enough to leave tails behind a conversion.</summary>
    private const decimal EuroRate = 45.6789m;

    private static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class Stopped(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    /// <summary>No bank answers here: the rates are the ones written into the database, and the second opinion is absent.</summary>
    private sealed class Refusing : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler());

        private sealed class Handler : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }

    private WebApplicationFactory<Program> Host() => api.WithWebHostBuilder(builder =>
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(new AppClock(time: new Stopped(Noon)));
            services.AddSingleton<IHttpClientFactory>(new Refusing());
        }));

    private static async Task SeedRatesAsync(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        var from = new DateOnly(2025, 8, 1);
        var to = new DateOnly(2026, 1, 31);

        var held = (await db.ExchangeRates
                .Where(rate => rate.Code == "EUR" && rate.Date >= from && rate.Date <= to)
                .Select(rate => rate.Date)
                .ToArrayAsync())
            .ToHashSet();

        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (!held.Contains(date))
                db.ExchangeRates.Add(new ExchangeRate { Code = "EUR", Date = date, Rate = EuroRate });
        }

        await db.SaveChangesAsync();

        // Rows another run left behind at another rate would move every
        // converted figure; the world is only the world with this one.
        await db.ExchangeRates
            .Where(rate => rate.Code == "EUR" && rate.Date >= from && rate.Date <= to)
            .ExecuteUpdateAsync(set => set.SetProperty(rate => rate.Rate, EuroRate));
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<string> Text(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body;
    }

    // ==== The world ====

    private sealed record World(int Bar, int Cafe, int Office, int Warsaw);

    private static async Task<int> PlaceAsync(HttpClient client, object body)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", body))).GetProperty("id").GetInt32();

    private static object Place(
        string name,
        string payPeriod,
        int payDay,
        DateOnly? payAnchor = null,
        decimal nightMultiplier = 1m,
        decimal holidayMultiplier = 1m,
        string holidayCountry = "",
        decimal tipOutOfTips = 0m,
        decimal tipOutOfSales = 0m,
        decimal meal = 0m,
        decimal tax = 0m,
        bool taxTips = false,
        decimal holidayPercent = 0m,
        string? currency = null) => new
        {
            name,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = payPeriod,
            pay_day = payDay,
            pay_anchor = payAnchor,
            overtime_weekly_hours = 40d,
            overtime_multiplier = 1.5m,
            night_multiplier = nightMultiplier,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = holidayMultiplier,
            holiday_country = holidayCountry,
            tip_out_of_tips_percent = tipOutOfTips,
            tip_out_of_sales_percent = tipOutOfSales,
            meal_deduction = meal,
            tax_percent = tax,
            tax_tips = taxTips,
            holiday_percent = holidayPercent,
            currency,
        };

    private static async Task<int> ShiftAsync(
        HttpClient client,
        int place,
        string name,
        string period,
        decimal amount,
        string start,
        string end,
        int breakMinutes = 0,
        decimal? revenuePercent = null,
        string? tipSource = null,
        decimal? tipPoolPercent = null)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name,
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = period,
            salary_amount = amount,
            break_minutes = breakMinutes,
            revenue_percent = revenuePercent,
            tip_source = tipSource,
            tip_pool_percent = tipPoolPercent,
            // The days are written as worked; the close job is not part of this.
            auto_clock = false,
        }))).GetProperty("id").GetInt32();

    private static async Task<int> PositionAsync(HttpClient client, string name, decimal price, decimal percentage)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/sales", new { name, price, percentage })))
            .GetProperty("id").GetInt32();

    private sealed record Placed(int Shift, decimal? Revenue = null, int? Guests = null, string? Zone = null);

    private static async Task DayAsync(
        HttpClient client,
        DateOnly date,
        Placed[] shifts,
        decimal? tips = null,
        decimal? tipPool = null,
        decimal fine = 0m,
        string? reason = null,
        (int Id, int Quantity)[]? sales = null)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date:yyyy-MM-dd}", new
        {
            shifts = shifts.Select(entry => new
            {
                shift_id = entry.Shift,
                worked = true,
                needs_cover = false,
                actual_start = (string?)null,
                actual_end = (string?)null,
                break_minutes = (int?)null,
                revenue = entry.Revenue,
                guests = entry.Guests,
                zone = entry.Zone,
            }).ToArray(),
            sales = (sales ?? []).Select(sale => new { sales_id = sale.Id, quantity = sale.Quantity }).ToArray(),
            tips,
            tips_cash = (decimal?)null,
            tip_pool = tipPool,
            deductions = fine,
            deduction_reason = reason,
            note = (string?)null,
        }));

    private static async Task PaidAsync(
        HttpClient client, int place, string from, string to, decimal amount, string receivedOn)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            location_id = place,
            period_from = from,
            period_to = to,
            amount,
            received_on = receivedOn,
            note = (string?)null,
        }));

    private static IEnumerable<DateOnly> Each(DateOnly from, DateOnly to, params DayOfWeek[] on)
    {
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            if (on.Contains(date.DayOfWeek)) yield return date;
        }
    }

    /// <summary>
    /// Four months of somebody with four jobs. A bar paid by the hour from the
    /// tenth to the ninth, with nights, overtime, takings, sales, tips, a
    /// pooled evening, meals and fines; a café on a weekly wage paid weekly;
    /// an office on a monthly salary; and a restaurant abroad, in euros, paid
    /// twice a month, with its public holidays at double rate.
    /// </summary>
    private static async Task<World> SeedAsync(HttpClient client)
    {
        var bar = await PlaceAsync(client, Place(
            "Бар", "monthly", payDay: 10, nightMultiplier: 1.5m,
            tipOutOfTips: 10m, tipOutOfSales: 2m, meal: 45m, tax: 5m, holidayPercent: 8m,
            currency: "UAH"));
        var cafe = await PlaceAsync(client, Place(
            "Кафе", "weekly", payDay: 1, payAnchor: new DateOnly(2025, 9, 1),
            tax: 0m, currency: "UAH"));
        var office = await PlaceAsync(client, Place(
            "Офис", "monthly", payDay: 1, tax: 18m, currency: "UAH"));
        var warsaw = await PlaceAsync(client, Place(
            "Варшава", "semimonthly", payDay: 1, holidayMultiplier: 2m, holidayCountry: "PL",
            tipOutOfTips: 5m, tax: 12m, taxTips: true, currency: "EUR"));

        // Nine hours and twenty two minutes at 210: a duration whose hours are
        // not a finite binary fraction, priced by the hour.
        var evening = await ShiftAsync(client, bar, "Вечер", "hour", 210m, "18:00", "03:52", 30, revenuePercent: 3m);
        // Seven and a half hours at 100.35, with the tips taken from the pool
        // at twelve and a half percent: both land on half a kopeck.
        var pooled = await ShiftAsync(
            client, bar, "Общак", "hour", 100.35m, "12:00", "19:30", tipSource: "pool", tipPoolPercent: 12.5m);
        var week = await ShiftAsync(client, cafe, "Неделя", "week", 7_000m, "09:00", "17:00");
        var month = await ShiftAsync(client, office, "Оклад", "month", 30_000m, "09:00", "18:00", 60);
        var waiter = await ShiftAsync(client, warsaw, "Kelner", "hour", 31.4m, "16:00", "23:45", 15);

        var cocktail = await PositionAsync(client, "Коктейль", 180m, 7.5m);
        var hookah = await PositionAsync(client, "Кальян", 450m, 10m);

        var from = new DateOnly(2025, 9, 1);
        var to = new DateOnly(2025, 12, 31);

        // The bar, every Friday and Saturday, and every evening of one week in
        // October so the week goes past forty hours.
        var barDays = Each(from, to, DayOfWeek.Friday, DayOfWeek.Saturday)
            .Concat(Each(new DateOnly(2025, 10, 6), new DateOnly(2025, 10, 9),
                DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday))
            .Order()
            .ToArray();

        // The café on Tuesdays and Thursdays, the office on Mondays.
        var cafeDays = Each(from, to, DayOfWeek.Tuesday, DayOfWeek.Thursday).ToHashSet();
        var officeDays = Each(from, to, DayOfWeek.Monday).ToHashSet();

        // Warsaw on Wednesdays in the last two months, and on two of its
        // public holidays.
        var warsawDays = Each(new DateOnly(2025, 11, 1), to, DayOfWeek.Wednesday)
            .Append(new DateOnly(2025, 11, 11))
            .Append(new DateOnly(2025, 12, 25))
            .ToHashSet();

        var all = barDays.Concat(cafeDays).Concat(officeDays).Concat(warsawDays)
            .Append(new DateOnly(2025, 10, 15))
            .Distinct()
            .Order()
            .ToArray();

        var step = 0;

        foreach (var date in all)
        {
            step += 1;

            List<Placed> placed = [];
            decimal? tips = null;
            decimal? pool = null;
            decimal fine = 0m;
            string? reason = null;
            (int, int)[]? sales = null;

            if (cafeDays.Contains(date)) placed.Add(new Placed(week));
            if (officeDays.Contains(date)) placed.Add(new Placed(month));

            if (warsawDays.Contains(date))
            {
                placed.Add(new Placed(waiter, Guests: 20 + step % 7));
                tips = 12.5m + step % 5 * 3.35m;
            }

            if (barDays.Contains(date))
            {
                placed.Add(new Placed(evening, Revenue: 8_000m + step * 137.37m, Guests: 30 + step % 11, Zone: "bar"));
                tips = (tips ?? 0m) + 300m + step * 37m;

                if (date.DayOfWeek == DayOfWeek.Saturday)
                    sales = [(cocktail, 3 + step % 4), (hookah, 1)];
            }

            if (date == new DateOnly(2025, 10, 15))
            {
                // The one pooled afternoon: 1 001 in the room, 12.5% of it hers.
                placed.Add(new Placed(pooled, Zone: "hall"));
                pool = 1_001m;
            }

            // A fine on a bar night, and one on a day split between the café
            // and the bar, which the hours divide between them.
            if (date == new DateOnly(2025, 10, 17))
            {
                fine = 150m;
                reason = "breakage";
            }

            if (date == new DateOnly(2025, 10, 7))
            {
                fine = 75.5m;
                reason = "late";
            }

            await DayAsync(client, date, [.. placed], tips, pool, fine, reason, sales);
        }

        // Paid: the bar's September-to-October period a little short, the
        // office's September in full, two café weeks, and a Warsaw half-month
        // in euros, which takes the rate of the day it arrived.
        await PaidAsync(client, bar, "2025-09-10", "2025-10-09", 30_000m, "2025-10-10");
        await PaidAsync(client, office, "2025-09-01", "2025-09-30", 24_600m, "2025-10-01");
        await PaidAsync(client, cafe, "2025-09-01", "2025-09-07", 7_000m, "2025-09-10");
        await PaidAsync(client, cafe, "2025-09-08", "2025-09-14", 7_000m, "2025-09-17");
        await PaidAsync(client, warsaw, "2025-11-01", "2025-11-15", 450m, "2025-11-18");

        return new World(bar, cafe, office, warsaw);
    }

    // ==== Snapshots ====

    /// <summary>Ids differ from run to run; what they point at does not. Each is replaced by the order it was first seen in.</summary>
    private sealed class Ids
    {
        private readonly Dictionary<(string, string), string> _seen = [];

        public void Name(string kind, int id, string label) => _seen[(kind, id.ToString())] = label;

        public JsonNode? Scrub(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var (key, value) in obj.ToArray())
                    {
                        if (value is JsonValue leaf && Kind(key) is string kind
                            && leaf.GetValueKind() == JsonValueKind.Number)
                        {
                            var raw = leaf.ToJsonString();

                            if (!_seen.TryGetValue((kind, raw), out var label))
                            {
                                label = $"{kind}#{_seen.Keys.Count(seen => seen.Item1 == kind) + 1}";
                                _seen[(kind, raw)] = label;
                            }

                            obj[key] = label;
                        }
                        else
                        {
                            Scrub(value);
                        }
                    }

                    break;

                case JsonArray array:
                    foreach (var item in array) Scrub(item);
                    break;
            }

            return node;
        }

        private static string? Kind(string key) => key switch
        {
            "location_id" => "place",
            "shift_id" => "shift",
            "sales_id" => "position",
            _ => null,
        };
    }

    private static string Json(JsonElement element, Ids ids)
        => ids.Scrub(JsonNode.Parse(element.GetRawText()))!.ToJsonString(Pretty);

    /// <summary>The words of a PDF, a line at a time, down to its total and without the footer that carries the day it was made.</summary>
    private static string PdfText(byte[] bytes)
    {
        using var document = PdfDocument.Open(bytes);
        var lines = new List<string>();

        foreach (var page in document.GetPages())
        {
            // A line is the words whose feet are within a few points of each
            // other: spans of two sizes on one line do not share a bottom to
            // the point, and the fonts a machine has can move it a little.
            List<List<UglyToad.PdfPig.Content.Word>> rows = [];

            foreach (var word in page.GetWords().OrderByDescending(word => word.BoundingBox.Bottom))
            {
                if (rows.Count > 0 && rows[^1][0].BoundingBox.Bottom - word.BoundingBox.Bottom < 4)
                    rows[^1].Add(word);
                else
                    rows.Add([word]);
            }

            lines.AddRange(rows
                .Select(row => string.Join(' ', row.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text)))
                .Select(line => line.Replace('\u00A0', ' ').Replace('\u202F', ' ')));
        }

        // The statement ends at its totals. The footer below them carries the
        // day it was made and wraps however the fonts on the machine let it.
        var total = lines.FindLastIndex(line => line.StartsWith("Итого", StringComparison.Ordinal));

        Assert.True(total >= 0, string.Join('\n', lines));

        return string.Join('\n', lines.Take(total + 1));
    }

    /// <summary>The headline is its parts and the sum of its places, to the kopeck.</summary>
    internal static void AddsUp(JsonElement range)
    {
        decimal Of(string name) => range.GetProperty(name).GetDecimal();

        var places = range.GetProperty("by_location").EnumerateArray().ToArray();
        decimal Places(string name) => places.Sum(place => place.GetProperty(name).GetDecimal());

        Assert.Equal(
            Of("total_earned"),
            Of("shifts_earned") + Of("sales_earned") + Of("tips_earned") + Of("period_earned")
            + Of("overtime_earned") + Of("premium_earned") - Of("tip_out") - Of("deductions"));

        foreach (var name in new[] { "tips", "sales", "tip_out", "deductions", "tax" })
            Assert.Equal(Of(name == "tips" ? "tips_earned" : name == "sales" ? "sales_earned" : name), Places(name));

        Assert.Equal(Of("total_earned"), Places("earned"));
        Assert.Equal(Of("total_earned") - Of("tax"), Of("net_earned"));

        // And the days: each day's own earned, premium in it, with its part of
        // the overtime and the period wages beside it, adds up to the range.
        var days = range.GetProperty("days").EnumerateArray().ToArray();
        decimal Days(string name) => days.Sum(day => day.GetProperty(name).GetDecimal());

        Assert.Equal(Of("total_earned"), Days("earned") + Of("overtime_earned") + Of("period_earned"));
        Assert.Equal(Of("premium_earned"), Days("premium"));
        Assert.Equal(Of("overtime_earned"), Days("overtime"));
        Assert.Equal(Of("period_earned"), Days("salary"));
    }

    private static string Csv(string text) => text.TrimStart('﻿').Replace("\r\n", "\n");

    private static void Golden(string name, string actual, [CallerFilePath] string here = "")
    {
        var path = Path.Combine(Path.GetDirectoryName(here)!, "Golden", name);
        actual = actual.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

        if (Environment.GetEnvironmentVariable("SHIFTER_GOLDEN_UPDATE") == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, actual, new UTF8Encoding(false));

            return;
        }

        Assert.True(File.Exists(path), $"No golden file {name}. Run with SHIFTER_GOLDEN_UPDATE=1 to write it.");

        var expected = File.ReadAllText(path).Replace("\r\n", "\n");

        if (expected == actual) return;

        var want = expected.Split('\n');
        var got = actual.Split('\n');
        var at = Enumerable.Range(0, Math.Min(want.Length, got.Length))
            .FirstOrDefault(line => want[line] != got[line], Math.Min(want.Length, got.Length));

        Assert.Fail(
            $"{name} moved at line {at + 1}:\n"
            + $"  golden: {(at < want.Length ? want[at] : "<end>")}\n"
            + $"  now:    {(at < got.Length ? got[at] : "<end>")}\n"
            + "If the change is meant, run with SHIFTER_GOLDEN_UPDATE=1 and explain every moved line.");
    }

    // ==== The tests ====

    [Fact]
    public async Task What_four_months_of_four_jobs_came_to_reads_as_written_down()
    {
        using var host = Host();

        await SeedRatesAsync(host);

        var (client, _) = await api.SignInAsync("golden", host);
        var world = await SeedAsync(client);

        var ids = new Ids();
        ids.Name("place", world.Bar, "Бар");
        ids.Name("place", world.Cafe, "Кафе");
        ids.Name("place", world.Office, "Офис");
        ids.Name("place", world.Warsaw, "Варшава");

        // The calendar, a month at a time and the four months whole, restated
        // in hryvnia so the euro place is converted.
        Dictionary<string, JsonElement> months = [];

        foreach (var (from, to) in new[]
        {
            ("2025-09-01", "2025-09-30"),
            ("2025-10-01", "2025-10-31"),
            ("2025-11-01", "2025-11-30"),
            ("2025-12-01", "2025-12-31"),
        })
        {
            var month = await Read(await client.GetAsync($"/shifter/v1/days?from={from}&to={to}&base=UAH"));

            AddsUp(month);
            Golden($"world.days.{from[..7]}.json", Json(month, ids));

            months[from[..7]] = month;
        }

        // The café works beside Warsaw on 11.11 and 25.12, and the tips of
        // those days are Warsaw's euros: none of them is the café's hryvnia.
        foreach (var month in new[] { "2025-11", "2025-12" })
        {
            Assert.Equal(0m, months[month].GetProperty("by_location").EnumerateArray()
                .Single(place => place.GetProperty("location_id").GetInt32() == world.Cafe)
                .GetProperty("tips").GetDecimal());
        }

        var whole = await Read(await client.GetAsync("/shifter/v1/days?from=2025-09-01&to=2025-12-31&base=UAH"));

        AddsUp(whole);

        // The days are in the monthly files already; the whole range keeps its totals.
        var totals = JsonNode.Parse(whole.GetRawText())!.AsObject();
        totals.Remove("days");
        Golden("world.days.2025-09..12.totals.json", ids.Scrub(totals)!.ToJsonString(Pretty));

        // What each pay period is expected to bring.
        var schedule = await Read(await client.GetAsync("/shifter/v1/payouts/schedule?from=2025-09-01&to=2025-12-31"));
        Golden("world.schedule.json", Json(schedule, ids));

        // The payslip, for a period at each place.
        StringBuilder payslips = new();

        foreach (var (place, on) in new[]
        {
            (world.Bar, "2025-10-20"),
            (world.Bar, "2025-11-20"),
            (world.Cafe, "2025-10-08"),
            (world.Office, "2025-11-03"),
            (world.Warsaw, "2025-11-11"),
            (world.Warsaw, "2025-12-25"),
        })
        {
            var check = await Read(await client.GetAsync($"/shifter/v1/payouts/check?location_id={place}&on={on}"));

            payslips.Append(Json(check, ids)).Append('\n');
        }

        Golden("world.payslips.json", payslips.ToString());

        // The papers: the accountant's CSV and the numbers in the statement.
        var csv = await Text(await client.GetAsync("/shifter/v1/papers/accountant.csv?from=2025-09-01&to=2025-12-31"));
        Golden("world.accountant.csv", Csv(csv));

        var pdf = await client.GetAsync("/shifter/v1/papers/income.pdf?from=2025-09-01&to=2025-12-31");
        pdf.EnsureSuccessStatusCode();
        Golden("world.income.pdf.txt", PdfText(await pdf.Content.ReadAsByteArrayAsync()));

        // The takeout's spreadsheet of days.
        var export = await client.GetAsync("/shifter/v1/account/export");
        export.EnsureSuccessStatusCode();

        using var zip = new ZipArchive(new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        using var sheet = new StreamReader(zip.GetEntry("days.csv")!.Open());
        var days = Csv(await sheet.ReadToEndAsync());
        Golden("world.takeout.days.csv", days);

        // Each month of the sheet, currency by currency, is what the calendar
        // shows for the places in that currency: earned and tips, to the kopeck.
        var rows = days.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            .Select(line => line.Split(';'))
            .ToArray();

        // A day's tips are written once, and on its first row: the import
        // keeps the first row of a date and nothing after it. The kopeck a
        // month leaves over is the one exception, on its last row.
        foreach (var day in rows.GroupBy(row => row[0]))
        {
            var tipped = day.Skip(1).Where(row => decimal.Parse(row[4], CultureInfo.InvariantCulture) != 0m).ToArray();

            Assert.True(
                tipped.All(row => Math.Abs(decimal.Parse(row[4], CultureInfo.InvariantCulture)) < 0.05m),
                $"{day.Key}: tips below the first row");
        }

        foreach (var (month, range) in months)
        {
            foreach (var currency in new[] { "UAH", "EUR" })
            {
                var places = range.GetProperty("by_location").EnumerateArray()
                    .Where(place => place.GetProperty("currency").GetString() == currency)
                    .ToArray();
                var mine = rows.Where(row => row[0].StartsWith(month, StringComparison.Ordinal) && row[5] == currency)
                    .ToArray();

                decimal Column(int at) => mine.Sum(row => decimal.Parse(row[at], CultureInfo.InvariantCulture));

                Assert.Equal(places.Sum(place => place.GetProperty("tips").GetDecimal()), Column(4));
                Assert.Equal(places.Sum(place => place.GetProperty("earned").GetDecimal()), Column(3) + Column(4));
            }

            // And the month whole, where it is in one currency, is the headline.
            if (range.GetProperty("currencies").GetArrayLength() == 1)
            {
                var all = rows.Where(row => row[0].StartsWith(month, StringComparison.Ordinal)).ToArray();

                Assert.Equal(
                    range.GetProperty("total_earned").GetDecimal(),
                    all.Sum(row => decimal.Parse(row[3], CultureInfo.InvariantCulture) + decimal.Parse(row[4], CultureInfo.InvariantCulture)));
                Assert.Equal(
                    range.GetProperty("tips_earned").GetDecimal(),
                    all.Sum(row => decimal.Parse(row[4], CultureInfo.InvariantCulture)));
            }
        }
    }

    [Fact]
    public async Task The_example_account_on_a_stopped_clock_reads_as_written_down()
    {
        using var host = Host();

        var client = host.CreateClient();

        // An address of its own: the example is rationed by address.
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.31.9.1");

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        var ids = new Ids();

        // Last month whole, and this one with its plan ahead of the stopped today.
        foreach (var (from, to) in new[] { ("2025-12-01", "2025-12-31"), ("2026-01-01", "2026-01-31") })
        {
            var month = await Read(await client.GetAsync($"/shifter/v1/days?from={from}&to={to}"));

            AddsUp(month);
            Golden($"demo.days.{from[..7]}.json", Json(month, ids));
        }

        var csv = await Text(await client.GetAsync("/shifter/v1/papers/accountant.csv?from=2025-07-01&to=2026-01-31"));
        Golden("demo.accountant.csv", Csv(csv));
    }

    /// <summary>
    /// The day page under the calendar on the example account: the blocks and
    /// the facts they and the chart are drawn from, word for word. How they are
    /// read can change; what they say must not, unless a file here changes too.
    /// </summary>
    [Fact]
    public async Task The_example_account_s_day_page_reads_as_written_down()
    {
        using var host = Host();

        var client = host.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.31.9.2");

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        string Written(JsonElement element) => JsonNode.Parse(element.GetRawText())!.ToJsonString(MoneyGoldenTests.Pretty);

        // The stopped today, and the month's last day, where last month's
        // same stretch is the whole of last month.
        foreach (var date in new[] { "2026-01-20", "2026-01-31" })
        {
            // The phone asks with no money settings, the page with its own.
            foreach (var (lang, money) in new[] { ("ru", ""), ("uk", "&mark=zł&before=false&decimals=2&group=true&base=UAH") })
            {
                var blocks = await Read(await client.GetAsync($"/shifter/v1/brief/blocks?date={date}&lang={lang}{money}"));
                var both = await Read(await client.GetAsync($"/shifter/v1/brief/blocks?date={date}&lang={lang}{money}&with=facts"));

                Golden($"demo.brief.blocks.{date}.{lang}.json", Written(blocks));
                Assert.Equal(Written(blocks), Written(both.GetProperty("blocks")));

                var facts = await Read(await client.GetAsync($"/shifter/v1/brief/facts?date={date}"));

                Golden($"demo.brief.facts.{date}.json", Written(facts));
                Assert.Equal(Written(facts), Written(both.GetProperty("facts")));
            }
        }
    }
}
