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
}
