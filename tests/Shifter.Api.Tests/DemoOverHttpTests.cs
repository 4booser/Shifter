using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Demo;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>«Посмотреть на примере», asked of the running server.</summary>
[Collection("api")]
public sealed class DemoOverHttpTests(Api api)
{
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A visitor with no account gets a signed-in one with work already in it.</summary>
    [Fact]
    public async Task An_example_account_arrives_with_a_half_year_of_work_in_it()
    {
        var client = api.CreateClient();

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        var token = started.GetProperty("access_token").GetString();

        Assert.False(string.IsNullOrWhiteSpace(token));

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        // It says what it is. Every screen has to be able to tell somebody
        // they are looking at an example before they spend an evening on it.
        var profile = await Read(await client.GetAsync("/shifter/v1/account"));

        Assert.True(profile.GetProperty("is_demo").GetBoolean());
        Assert.StartsWith("demo-", profile.GetProperty("login").GetString());

        var places = await Read(await client.GetAsync("/shifter/v1/locations?archived=true"));
        var shifts = await Read(await client.GetAsync("/shifter/v1/shifts?archived=true"));

        Assert.Equal(2, places.GetArrayLength());
        Assert.Equal(3, shifts.GetArrayLength());

        // The month on the screen, counted by the server's own arithmetic —
        // which is the whole reason this is seeded here and not invented in
        // the browser.
        var today = new AppClock().Today;
        var from = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var to = from.AddMonths(2);

        var days = await Read(await client.GetAsync(
            $"/shifter/v1/days?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"));

        Assert.True(days.GetProperty("days_worked").GetInt32() > 10);
        Assert.True(days.GetProperty("hours").GetDouble() > 100);
        Assert.True(days.GetProperty("total_earned").GetDecimal() > 10_000);

        // Days ahead of today are a plan, not a record: a calendar where
        // everything is already worked has nothing to show about next week.
        Assert.True(await PlannedAheadAsync(client, today) > 0);

        var payouts = await Read(await client.GetAsync(
            $"/shifter/v1/payouts?from={from.AddMonths(-8):yyyy-MM-dd}&to={to:yyyy-MM-dd}"));

        Assert.True(payouts.GetArrayLength() > 5);
    }

    /// <summary>
    /// The days planned ahead of today, asked over the fortnight the example
    /// is seeded with and not over the month's window. The window ends on the
    /// first of next month, and on a day whose every remaining day off is a day
    /// off — a Sunday the 31st before a Monday, a Monday the 30th before a
    /// resting Tuesday — there is nothing planned inside it at all.
    /// </summary>
    private static async Task<int> PlannedAheadAsync(HttpClient client, DateOnly today)
    {
        var ahead = await Read(await client.GetAsync(
            $"/shifter/v1/days?from={today.AddDays(1):yyyy-MM-dd}&to={today.AddDays(14):yyyy-MM-dd}"));

        return ahead.GetProperty("days_planned").GetInt32();
    }

    private sealed class Stopped(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    /// <summary>
    /// The plan is there whatever the date. The first four are days the month's
    /// window had no plan left in, which made this suite red for the whole of
    /// that day and held back whatever was being deployed on it; the last is an
    /// ordinary day in the middle of a month.
    /// </summary>
    [Theory]
    [InlineData("2026-11-29", 1)]
    [InlineData("2026-11-30", 2)]
    [InlineData("2027-01-31", 3)]
    [InlineData("2027-02-28", 4)]
    [InlineData("2027-03-17", 5)]
    public async Task The_example_has_a_plan_ahead_of_any_today(string date, int visitor)
    {
        // Noon in Kyiv, where the clock reads the date.
        var noon = DateTime.SpecifyKind(DateTime.Parse(date).AddHours(10), DateTimeKind.Utc);
        var clock = new AppClock(time: new Stopped(noon));

        using var stopped = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.AddSingleton(clock)));

        var client = stopped.CreateClient();

        // An address of its own: the example is rationed by address, five a
        // quarter of an hour, and this asks for five on top of the others here.
        client.DefaultRequestHeaders.Add("X-Forwarded-For", $"10.31.7.{visitor}");

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", started.GetProperty("access_token").GetString());

        Assert.Equal(DateOnly.Parse(date), clock.Today);
        Assert.True(await PlannedAheadAsync(client, clock.Today) > 0);
    }

    /// <summary>Two visitors are looking at the same example, not at each other's.</summary>
    [Fact]
    public async Task Two_visitors_get_their_own_copies()
    {
        var one = api.CreateClient();
        var two = api.CreateClient();

        var first = await Read(await one.PostAsync("/shifter/v1/demo", null));
        var second = await Read(await two.PostAsync("/shifter/v1/demo", null));

        Assert.NotEqual(
            first.GetProperty("access_token").GetString(),
            second.GetProperty("access_token").GetString());

        one.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", first.GetProperty("access_token").GetString());
        two.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", second.GetProperty("access_token").GetString());

        var mine = await Read(await one.GetAsync("/shifter/v1/account"));
        var theirs = await Read(await two.GetAsync("/shifter/v1/account"));

        Assert.NotEqual(
            mine.GetProperty("id").GetInt32(),
            theirs.GetProperty("id").GetInt32());
    }

    /// <summary>Not money: hours, percentages and shares, which keep their own precision.</summary>
    private static readonly HashSet<string> NotMoney =
    [
        "hours", "planned_hours", "overtime_hours", "night_hours", "travel_hours", "hours_with_travel",
        "percentage", "revenue_percent", "travel_share_of_tips",
    ];

    /// <summary>Every amount the server hands out is written to the kopeck.</summary>
    private static IEnumerable<string> LongerThanKopecks(JsonElement element, string path = "")
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Number && NotMoney.Contains(property.Name))
                        continue;

                    foreach (var found in LongerThanKopecks(property.Value, $"{path}.{property.Name}"))
                        yield return found;
                }

                break;

            case JsonValueKind.Array:
                var index = 0;

                foreach (var item in element.EnumerateArray())
                {
                    foreach (var found in LongerThanKopecks(item, $"{path}[{index++}]"))
                        yield return found;
                }

                break;

            case JsonValueKind.Number:
                var value = element.GetDecimal();

                if (value != Math.Round(value, 2)) yield return $"{path} = {element.GetRawText()}";

                break;
        }
    }

    [Fact]
    public async Task The_example_months_are_written_to_the_kopeck_and_add_up()
    {
        var client = api.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", "10.31.7.40");

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", started.GetProperty("access_token").GetString());

        var today = new AppClock().Today;
        var first = new DateOnly(today.Year, today.Month, 1);

        // Three months back and the one being worked, and the whole stretch.
        foreach (var (from, to) in new[]
        {
            (first.AddMonths(-3), first.AddMonths(-2).AddDays(-1)),
            (first.AddMonths(-2), first.AddMonths(-1).AddDays(-1)),
            (first.AddMonths(-1), first.AddDays(-1)),
            (first, first.AddMonths(1).AddDays(-1)),
            (first.AddMonths(-6), first.AddMonths(1).AddDays(-1)),
        })
        {
            var range = await Read(await client.GetAsync(
                $"/shifter/v1/days?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}"));

            Assert.Empty(LongerThanKopecks(range));

            // The headline is the sum of the places, to the kopeck, and so is
            // what they withhold.
            var places = range.GetProperty("by_location").EnumerateArray().ToArray();

            Assert.Equal(
                range.GetProperty("total_earned").GetDecimal(),
                places.Sum(place => place.GetProperty("earned").GetDecimal()));
            Assert.Equal(
                range.GetProperty("tax").GetDecimal(),
                places.Sum(place => place.GetProperty("tax").GetDecimal()));
            Assert.Equal(
                range.GetProperty("net_earned").GetDecimal(),
                range.GetProperty("total_earned").GetDecimal() - range.GetProperty("tax").GetDecimal());
        }

        // The takeout's spreadsheet of days says the same to the kopeck.
        var export = await client.GetAsync("/shifter/v1/account/export");

        export.EnsureSuccessStatusCode();

        using var zip = new System.IO.Compression.ZipArchive(
            new MemoryStream(await export.Content.ReadAsByteArrayAsync()));
        using var sheet = new StreamReader(zip.GetEntry("days.csv")!.Open());

        var rows = (await sheet.ReadToEndAsync()).Trim().Split("\r\n").Skip(1).ToArray();

        Assert.NotEmpty(rows);

        foreach (var row in rows)
        {
            var earned = decimal.Parse(row.Split(';')[3], System.Globalization.CultureInfo.InvariantCulture);

            Assert.True(earned == Math.Round(earned, 2), row);
        }
    }

    // ==== When the example is over ====

    /// <summary>A visitor of their own, from an address of their own: the example is rationed by address.</summary>
    private async Task<(HttpClient Client, int Id)> VisitorAsync()
    {
        var client = api.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        var started = await Read(await client.PostAsync("/shifter/v1/demo", null));

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue(
                "Bearer", started.GetProperty("access_token").GetString());

        var login = (await Read(await client.GetAsync("/shifter/v1/account"))).GetProperty("login").GetString();

        return (client, await WithDbAsync(db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct)));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    [Fact]
    public async Task An_expired_example_leaves_the_way_a_closed_account_does_with_nobody_pressing_the_button()
    {
        var (crewed, crewedId) = await VisitorAsync();
        var (alone, aloneId) = await VisitorAsync();

        // A team the visitor made and handed the code of to a real colleague,
        // and one nobody else came to.
        var team = await Read(await crewed.PostAsJsonAsync("/shifter/v1/teams", new { name = "Пример" }));
        var empty = await Read(await alone.PostAsJsonAsync("/shifter/v1/teams", new { name = "Пусто" }));

        var (colleague, colleagueLogin) = await api.SignInAsync("democolleague");

        await Read(await colleague.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = "Коллега",
        }));

        var colleagueId = await WithDbAsync(db => db.Users.Where(user => user.Login == colleagueLogin).Select(user => user.Id).SingleAsync(Ct));

        // And a Telegram chat bound to the example.
        await WithDbAsync(db =>
        {
            db.TelegramLinks.Add(new TelegramLink { UserId = crewedId, ChatId = 7_500_000_000L + crewedId });

            return db.SaveChangesAsync(Ct);
        });

        // Their time is up, and nobody asks for a new example after them.
        await WithDbAsync(db => db.Users
            .Where(user => user.Id == crewedId || user.Id == aloneId)
            .ExecuteUpdateAsync(set => set.SetProperty(user => user.DemoUntil, DateTime.UtcNow.AddMinutes(-1)), Ct));

        using (var scope = api.Services.CreateScope())
        {
            Assert.True(await DemoSweeper.SweepAsync(scope.ServiceProvider, DateTime.UtcNow, Ct) >= 2);
        }

        Assert.False(await WithDbAsync(db => db.Users.AnyAsync(user => user.Id == crewedId || user.Id == aloneId, Ct)));

        // The team is the colleague's to run, the empty one is gone, and the
        // chat went with the account.
        var handed = await WithDbAsync(db => db.Teams.AsNoTracking().Include(row => row.Members)
            .SingleAsync(row => row.Id == team.GetProperty("id").GetInt32(), Ct));

        Assert.Equal(colleagueId, handed.OwnerUserId);
        Assert.True(Assert.Single(handed.Members!).IsManager);
        Assert.False(await WithDbAsync(db => db.Teams.AnyAsync(row => row.Id == empty.GetProperty("id").GetInt32(), Ct)));
        Assert.False(await WithDbAsync(db => db.TelegramLinks.AnyAsync(link => link.UserId == crewedId, Ct)));

        // The colleague can change the code now; an owner nobody could be
        // was the reason it could never change.
        Assert.True((await colleague.PostAsync($"/shifter/v1/teams/{handed.Id}/code", null)).IsSuccessStatusCode);

        // Nothing anywhere names somebody who is not there.
        Assert.Equal(
            (0, 0, 0, 0),
            await WithDbAsync(async db => (
                await db.Teams.CountAsync(row => !db.Users.Any(user => user.Id == row.OwnerUserId), Ct),
                await db.TelegramLinks.CountAsync(row => !db.Users.Any(user => user.Id == row.UserId), Ct),
                await db.GigReviews.CountAsync(row => !db.Users.Any(user => user.Id == row.AuthorUserId)
                    || !db.Users.Any(user => user.Id == row.TargetUserId), Ct),
                await db.ShiftSwaps.CountAsync(row => !db.Users.Any(user => user.Id == row.ProposerUserId)
                    || !db.Users.Any(user => user.Id == row.TargetUserId), Ct))));
    }
}
