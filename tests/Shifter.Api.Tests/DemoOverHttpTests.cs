using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;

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
}
