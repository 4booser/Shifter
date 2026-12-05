using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>"Today" is the person's own date, read off one clock: past midnight in Kyiv the date in UTC is still yesterday's, and that must not move a single line.</summary>
[Collection("api")]
public sealed class UserTodayOverHttpTests(Api api)
{
    // A winter night nothing else in the run comes near: Kyiv is two hours
    // ahead of UTC, so half past midnight there is half past ten the evening
    // before in UTC.
    private static readonly DateOnly Today = new(2033, 1, 15);
    private static readonly DateOnly Yesterday = Today.AddDays(-1);

    /// <summary>00:30 on <see cref="Today"/> in Kyiv.</summary>
    private static readonly DateTime HalfPastMidnight = new(2033, 1, 14, 22, 30, 0, DateTimeKind.Utc);

    /// <summary>Noon on <see cref="Yesterday"/> in Kyiv.</summary>
    private static readonly DateTime YesterdayNoon = new(2033, 1, 14, 10, 0, 0, DateTimeKind.Utc);

    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Hands(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(Now, DateTimeKind.Utc));
    }

    /// <summary>Stands where the push service does and writes down who was told what.</summary>
    private sealed class Pushes : IPushNotifier
    {
        private readonly ConcurrentQueue<(int User, string Title)> _sent = new();

        public Task NotifyAsync(
            int userId,
            Func<string, (string Title, string Body)> text,
            string url,
            CancellationToken ct,
            string? category = null)
        {
            _sent.Enqueue((userId, text("ru").Title));

            return Task.CompletedTask;
        }

        public string[] To(int user) => _sent.Where(push => push.User == user).Select(push => push.Title).ToArray();
    }

    private (WebApplicationFactory<Program> Host, Hands Clock, Pushes Pushes) HostAt(DateTime utc)
    {
        var clock = new Hands(utc);
        var pushes = new Pushes();

        return (
            api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new AppClock(time: clock));
                services.AddSingleton<IPushNotifier>(pushes);
            })),
            clock,
            pushes);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> IdOfAsync(string login)
        => WithDbAsync(db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct));

    private static Task<HttpResponseMessage> PostGigAsync(HttpClient owner, string city, DateOnly date)
        => owner.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на розі",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен на вечір",
            details = (string?)null,
            date = date.ToString("yyyy-MM-dd"),
            start = "18:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city,
            slots = 1,
            urgent = true,
        }, Ct);

    /// <summary>Somebody looking for bar work in the city, so an urgent listing there has somebody to tell.</summary>
    private async Task<int> SeekerAsync(WebApplicationFactory<Program> host, string city)
    {
        var (client, login) = await api.SignInAsync("todayseeker", host);

        await Read(await client.PutAsJsonAsync("/shifter/v1/gigs/seeker", new
        {
            categories = new[] { "bartender" },
            employment = "any",
            city,
            about = "Три роки за баром.",
            availability = "будь-коли",
            pay_amount = (decimal?)null,
            pay_period = (string?)null,
            phone = "+380 67 000 11 22",
            telegram = "@ready_tonight",
            is_active = true,
        }, Ct));

        return await IdOfAsync(login);
    }

    private static async Task<Dictionary<string, bool>> UrgencyOnTheBoardAsync(HttpClient reader, string city)
    {
        var board = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs?from={Yesterday:yyyy-MM-dd}&to={Today:yyyy-MM-dd}&employment=freelance&city={Uri.EscapeDataString(city)}",
            Ct));

        return board.EnumerateArray().ToDictionary(
            gig => gig.GetProperty("date").GetString()!,
            gig => gig.GetProperty("urgent").GetBoolean());
    }

    [Fact]
    public async Task An_urgent_gig_made_half_an_hour_after_midnight_in_Kyiv_is_urgent_and_yesterdays_is_not()
    {
        var (host, clock, pushes) = HostAt(YesterdayNoon);
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";

        var (owner, _) = await api.SignInAsync("todayowner", host);
        int seeker = await SeekerAsync(host, city);

        // Yesterday, at noon: a cover for that evening, urgent all that day.
        var before = await Read(await PostGigAsync(owner, city, Yesterday));

        Assert.True(before.GetProperty("urgent").GetBoolean());

        // Half past midnight in Kyiv. The UTC date is still yesterday's; the
        // owner's screen already says today, and offered the box by it.
        clock.Now = HalfPastMidnight;

        var tonight = await Read(await PostGigAsync(owner, city, Today));

        Assert.True(tonight.GetProperty("urgent").GetBoolean(), "A cover for tonight lost its urgency to the UTC date.");

        int id = tonight.GetProperty("id").GetInt32();

        Assert.NotNull(await WithDbAsync(db => db.GigListings
            .Where(gig => gig.Id == id)
            .Select(gig => gig.AlertedAt)
            .SingleAsync(Ct)));
        Assert.Equal(2, pushes.To(seeker).Count(title => title == "Срочно нужен человек"));

        // And yesterday's emergency is over, though UTC has not turned the page.
        var urgency = await UrgencyOnTheBoardAsync(owner, city);

        Assert.False(urgency[Yesterday.ToString("yyyy-MM-dd")], "Yesterday's emergency is still on the board.");
        Assert.True(urgency[Today.ToString("yyyy-MM-dd")]);
    }

    [Fact]
    public async Task A_gig_is_urgent_on_its_owners_clock_not_the_readers()
    {
        // Three in the morning in UTC on the 15th is ten in the evening of the
        // 14th in New York, and five in the morning of the 15th in Kyiv.
        var (host, _, _) = HostAt(new DateTime(2033, 1, 15, 3, 0, 0, DateTimeKind.Utc));
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";

        var (owner, ownerLogin) = await api.SignInAsync("todayny", host);
        int ownerId = await IdOfAsync(ownerLogin);

        await WithDbAsync(async db =>
        {
            db.DeviceTokens.Add(new DeviceToken
            {
                UserId = ownerId,
                Token = $"ny-{ownerLogin}",
                Platform = "ios",
                TimeZone = "America/New_York",
                LastSeenAt = DateTime.UtcNow,
            });

            return await db.SaveChangesAsync(Ct);
        });

        var gig = await Read(await PostGigAsync(owner, city, Yesterday));

        Assert.True(gig.GetProperty("urgent").GetBoolean(), "Tonight in New York was judged by a date in UTC.");

        // A reader in Kyiv, where it is already the next morning, still sees
        // the venue's evening as the emergency it is.
        var (reader, _) = await api.SignInAsync("todaykyiv", host);
        var urgency = await UrgencyOnTheBoardAsync(reader, city);

        Assert.True(urgency[Yesterday.ToString("yyyy-MM-dd")]);
    }

    [Fact]
    public async Task A_spreadsheet_shift_for_today_is_worked_half_an_hour_after_midnight_in_Kyiv()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await api.SignInAsync("todaycsv", host);

        string csv =
            "Дата;Часы;Сумма чаевых;Сумма;Заведение;Заметка\r\n"
            + $"{Today:dd.MM.yyyy};8;0;800;Бар;\r\n";

        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));

        file.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        form.Add(file, "file", "history.csv");
        form.Add(new StringContent("""{"date":0,"hours":1,"earned":3,"tips":2,"place":4,"note":5}"""), "mapping");
        form.Add(new StringContent("18:00"), "start");

        var written = await Read(await client.PostAsync("/shifter/v1/import/csv", form, Ct));

        Assert.Equal(1, written.GetProperty("days").GetInt32());

        var range = await Read(await client.GetAsync(
            $"/shifter/v1/days?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}", Ct));

        var shift = range.GetProperty("days").EnumerateArray().Single()
            .GetProperty("shifts").EnumerateArray().Single();

        Assert.True(shift.GetProperty("worked").GetBoolean(), "Today's shift from the file landed as a plan.");
    }

    [Fact]
    public async Task A_tip_jar_started_after_midnight_in_Kyiv_counts_from_today()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, login) = await api.SignInAsync("todayjar", host);

        await Read(await client.PutAsJsonAsync("/shifter/v1/auth/tip-jar", new { percent = 10m, goal = 5000m }, Ct));

        var from = await WithDbAsync(db => db.Users
            .Where(user => user.Login == login)
            .Select(user => user.TipSaveFrom)
            .SingleAsync(Ct));

        Assert.Equal(Today, from);
    }

    /// <summary>Somebody whose phone says New York: at <see cref="HalfPastMidnight"/> their date is still <see cref="Yesterday"/>.</summary>
    private async Task<(HttpClient Client, string Login)> NewYorkerAsync(WebApplicationFactory<Program> host, string who)
    {
        var (client, login) = await api.SignInAsync(who, host);
        int id = await IdOfAsync(login);

        await WithDbAsync(async db =>
        {
            db.DeviceTokens.Add(new DeviceToken
            {
                UserId = id,
                Token = $"ny-{login}",
                Platform = "ios",
                TimeZone = "America/New_York",
                LastSeenAt = DateTime.UtcNow,
            });

            return await db.SaveChangesAsync(Ct);
        });

        return (client, login);
    }

    /// <summary>A shift template from eight to eight, at a place of its own when asked for one.</summary>
    private static async Task<int> TemplateAsync(
        HttpClient client, string period, decimal amount, bool placed = false, bool autoClock = true)
    {
        int? place = null;

        if (placed)
        {
            place = (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
            {
                name = "Ресторан",
                address = (string?)null,
                colour = "#1F3A5F",
                pay_period = "monthly",
                pay_day = 10,
                pay_anchor = (DateOnly?)null,
                overtime_weekly_hours = 80d,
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
            }, Ct))).GetProperty("id").GetInt32();
        }

        return (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Зміна",
            symbol = (string?)null,
            location_id = place,
            start_time = "08:00",
            end_time = "20:00",
            salary_period = period,
            salary_amount = amount,
            break_minutes = 0,
            auto_clock = autoClock,
        }, Ct))).GetProperty("id").GetInt32();
    }

    private static async Task DayAsync(HttpClient client, DateOnly date, int shift, bool worked)
        => await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date:yyyy-MM-dd}", new
        {
            shifts = new[] { new { shift_id = shift, worked } },
            sales = Array.Empty<object>(),
        }, Ct));

    [Fact]
    public async Task A_month_of_days_in_New_York_shares_its_wage_from_the_New_York_date()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, "todaydays");

        int shift = await TemplateAsync(client, "month", 3000m);

        // Worked earlier in the month, and planned for this evening in New
        // York, which is still ahead of them though Kyiv's date has moved on.
        await DayAsync(client, Today.AddDays(-5), shift, worked: true);
        await DayAsync(client, Yesterday, shift, worked: false);

        var month = await Read(await client.GetAsync("/shifter/v1/days?from=2033-01-01&to=2033-01-31", Ct));

        Assert.Equal(1500m, month.GetProperty("period_earned").GetDecimal());
    }

    [Fact]
    public async Task The_board_judges_a_listing_against_the_readers_last_three_months_on_their_own_date()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";
        var (reader, _) = await NewYorkerAsync(host, "todayhours");

        int shift = await TemplateAsync(reader, "hour", 100m);

        // Three months back from New York's date, the first of the two is
        // inside the window; from Kyiv's it is a day outside, and twelve
        // hours alone is too few to compare a listing against.
        await DayAsync(reader, Yesterday.AddMonths(-3), shift, worked: true);
        await DayAsync(reader, new DateOnly(2032, 11, 1), shift, worked: true);

        var (owner, _) = await api.SignInAsync("todayboard", host);

        await Read(await owner.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на розі",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен на вечір",
            details = (string?)null,
            date = Today.AddDays(5).ToString("yyyy-MM-dd"),
            start = "18:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city,
            slots = 1,
            urgent = false,
        }, Ct));

        var board = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs?from={Yesterday:yyyy-MM-dd}&to={Today.AddDays(10):yyyy-MM-dd}&employment=freelance&city={Uri.EscapeDataString(city)}",
            Ct));

        var worth = board.EnumerateArray().Single().GetProperty("worth");

        Assert.Equal(JsonValueKind.Object, worth.ValueKind);
        Assert.Equal(100m, worth.GetProperty("your_per_hour").GetDecimal());
    }

    [Fact]
    public async Task The_case_for_a_raise_counts_its_year_back_from_the_New_York_date()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, "todayraise");

        int shift = await TemplateAsync(client, "hour", 100m, placed: true);

        // A year back from New York's date is inside the record; from Kyiv's
        // it is a day outside, and the place would look seven months old.
        await DayAsync(client, Yesterday.AddYears(-1), shift, worked: true);
        await DayAsync(client, new DateOnly(2032, 6, 1), shift, worked: true);

        var cases = await Read(await client.GetAsync("/shifter/v1/assistant/raise", Ct));

        Assert.Equal(12, cases.EnumerateArray().Single().GetProperty("months_here").GetInt32());
    }

    [Fact]
    public async Task A_public_record_runs_to_its_owners_date()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, "todaycard");

        int shift = await TemplateAsync(client, "hour", 100m, placed: true);

        // Tonight in New York, and a shift already written down for
        // tomorrow, which is Kyiv's today.
        await DayAsync(client, Yesterday, shift, worked: true);
        await DayAsync(client, Today, shift, worked: true);

        var card = await Read(await client.PutAsJsonAsync(
            "/shifter/v1/account/card", new { on = true, show_places = true, show_money = false }, Ct));
        string slug = card.GetProperty("slug").GetString()!;

        // Read by a stranger, who has no zone at all.
        using var stranger = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/c/{slug}");

        request.Headers.Add("Accept-Language", "ru-RU,ru;q=0.9");

        var page = await (await stranger.SendAsync(request, Ct)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("· 1 смена ·", page);
        Assert.DoesNotContain("2 смены", page);
    }

    /// <summary>Whether each date came out of a stroke worked, by date.</summary>
    private static async Task<Dictionary<string, bool>> PaintAsync(HttpClient client, int shift, params DateOnly[] dates)
    {
        var struck = await Read(await client.PostAsJsonAsync("/shifter/v1/days/bulk", new
        {
            dates = dates.Select(date => date.ToString("yyyy-MM-dd")).ToArray(),
            shift_id = shift,
            mode = "add",
        }, Ct));

        return struck.EnumerateArray().ToDictionary(
            day => day.GetProperty("date").GetString()!,
            day => day.GetProperty("shifts").EnumerateArray().Single().GetProperty("worked").GetBoolean());
    }

    [Fact]
    public async Task A_stroke_across_tomorrow_in_New_York_leaves_it_a_plan_after_midnight_in_Kyiv()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, "todaystroke");

        // On the date alone: before tonight is worked, tomorrow is a plan.
        // Tomorrow in New York is Kyiv's today, which the app's own date
        // called worked, money and all.
        int manual = await TemplateAsync(client, "hour", 100m, autoClock: false);
        var byDate = await PaintAsync(client, manual, Yesterday.AddDays(-1), Today);

        Assert.True(byDate[Yesterday.AddDays(-1).ToString("yyyy-MM-dd")]);
        Assert.False(byDate[Today.ToString("yyyy-MM-dd")], "Tomorrow in New York was painted worked.");

        // On the automatic clock the close decides, and at half past five in
        // New York a shift running to eight is not over, though in Kyiv it is.
        int automatic = await TemplateAsync(client, "hour", 100m);

        Assert.False(
            (await PaintAsync(client, automatic, Yesterday))[Yesterday.ToString("yyyy-MM-dd")],
            "This evening's shift in New York was painted worked before it ended.");

        // And the money on it is planned, not earned.
        var tomorrow = await Read(await client.GetAsync($"/shifter/v1/days?from={Today:yyyy-MM-dd}&to={Today:yyyy-MM-dd}", Ct));

        Assert.Equal(0m, tomorrow.GetProperty("total_earned").GetDecimal());
        Assert.Equal(1200m, tomorrow.GetProperty("planned_earned").GetDecimal());
    }

    [Fact]
    public async Task New_hours_on_a_template_reach_this_evenings_plan_in_New_York_after_midnight_in_Kyiv()
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, "todayretime");

        int shift = await TemplateAsync(client, "hour", 100m);

        await DayAsync(client, Yesterday, shift, worked: false);

        await Read(await client.PutAsJsonAsync($"/shifter/v1/shifts/{shift}", new
        {
            name = "Зміна",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "10:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }, Ct));

        var day = await Read(await client.GetAsync($"/shifter/v1/days?from={Yesterday:yyyy-MM-dd}&to={Yesterday:yyyy-MM-dd}", Ct));
        var placed = day.GetProperty("days").EnumerateArray().Single().GetProperty("shifts").EnumerateArray().Single();

        Assert.Equal("10:00", placed.GetProperty("start_time").GetString());
        Assert.Equal("22:00", placed.GetProperty("end_time").GetString());
    }

    /// <summary>
    /// Somebody in New York on a monthly wage at a place paid on the 10th: worked five days ago, and on the plan for
    /// this evening, which is still ahead of them though Kyiv's date has moved on. Their running month shares the wage
    /// between the two, 1 500 each; read on Kyiv's date the plan is behind them and the one day takes all 3 000.
    /// </summary>
    private async Task<(WebApplicationFactory<Program> Host, HttpClient Client, int Place)> SalariedNewYorkerAsync(string who)
    {
        var (host, _, _) = HostAt(HalfPastMidnight);
        var (client, _) = await NewYorkerAsync(host, who);

        int shift = await TemplateAsync(client, "month", 3000m, placed: true);
        int place = (await Read(await client.GetAsync($"/shifter/v1/shifts", Ct))).EnumerateArray()
            .Single(template => template.GetProperty("id").GetInt32() == shift)
            .GetProperty("location_id").GetInt32();

        await DayAsync(client, Today.AddDays(-5), shift, worked: true);
        await DayAsync(client, Yesterday, shift, worked: false);

        return (host, client, place);
    }

    [Fact]
    public async Task The_payout_schedule_and_the_payslip_share_a_running_month_from_the_New_York_date()
    {
        var (_, client, place) = await SalariedNewYorkerAsync("todayschedule");

        var schedule = await Read(await client.GetAsync("/shifter/v1/payouts/schedule?from=2033-01-01&to=2033-01-31", Ct));
        var worked = Today.AddDays(-5);
        var row = schedule.GetProperty("periods").EnumerateArray().Single(period =>
            DateOnly.Parse(period.GetProperty("period_from").GetString()!) <= worked
            && worked <= DateOnly.Parse(period.GetProperty("period_to").GetString()!));

        Assert.Equal(1500m, row.GetProperty("expected").GetDecimal());

        var check = await Read(await client.GetAsync(
            $"/shifter/v1/payouts/check?location_id={place}&on={worked:yyyy-MM-dd}", Ct));

        Assert.Equal(1500m, check.GetProperty("net").GetDecimal());
    }

    [Fact]
    public async Task The_papers_the_chronicle_and_the_archive_share_a_running_month_from_the_New_York_date()
    {
        var (_, client, place) = await SalariedNewYorkerAsync("todaypapers");

        var chronicle = await Read(await client.GetAsync("/shifter/v1/papers/chronicle", Ct));

        Assert.Equal(1500m, chronicle.EnumerateArray()
            .Single(chapter => chapter.GetProperty("location_id").GetInt32() == place)
            .GetProperty("earned").GetDecimal());

        var csv = await client.GetStringAsync("/shifter/v1/papers/accountant.csv?from=2033-01-01&to=2033-01-31", Ct);
        var january = csv.Split("\r\n").Single(line => line.StartsWith("2033-01", StringComparison.Ordinal));

        Assert.Contains(";1500;", january);

        var archive = await client.GetAsync("/shifter/v1/account/export", Ct);

        Assert.True(archive.IsSuccessStatusCode, $"{(int)archive.StatusCode}");

        using var zip = new System.IO.Compression.ZipArchive(await archive.Content.ReadAsStreamAsync(Ct));
        using var reader = new StreamReader(zip.Entries.Single(entry => entry.Name.EndsWith(".csv", StringComparison.Ordinal)).Open());
        var sheet = await reader.ReadToEndAsync(Ct);
        var worked = sheet.Split("\r\n").Single(line => line.StartsWith(Today.AddDays(-5).ToString("yyyy-MM-dd"), StringComparison.Ordinal));

        Assert.Equal("1500", worked.Split(';')[3]);
    }
}
