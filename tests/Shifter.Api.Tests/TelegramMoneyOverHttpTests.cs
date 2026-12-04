using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Telegram;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The month's money in the chat: in the currency its places pay in, and two currencies never added into one sum.</summary>
[Collection("api")]
public sealed class TelegramMoneyOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TelegramBotService Bot => api.Services.GetRequiredService<TelegramBotService>();

    private static long Private(int user) => 7_500_000_000L + user;

    private static string Flat(string? text) => (text ?? "").Replace(' ', ' ');

    private async Task<int> UserIdAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>()
            .Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct);
    }

    private async Task LinkAsync(int user, string language = "ru")
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        db.TelegramLinks.Add(new TelegramLink { UserId = user, ChatId = Private(user), TimeZone = "Europe/Kyiv", Language = language });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>A place paid in <paramref name="currency"/>, empty for the app's own.</summary>
    private static async Task<int> PlaceAsync(HttpClient client, string currency)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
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
        }, Ct))).GetProperty("id").GetInt32();

    private static async Task<int> HourlyAsync(HttpClient client, int place, decimal hourly, string start, string end)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = $"{place} {start}",
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = "hour",
            salary_amount = hourly,
            break_minutes = 0,
            auto_clock = false,
        }, Ct))).GetProperty("id").GetInt32();

    /// <summary>The shifts, worked today, the one day every month the bot is asked about holds.</summary>
    private static async Task WorkTodayAsync(HttpClient client, params int[] shifts)
    {
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, kyiv).DateTime);

        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{today:yyyy-MM-dd}", new
        {
            shifts = shifts.Select(id => new
            {
                shift_id = id,
                worked = true,
                needs_cover = false,
                actual_start = (string?)null,
                actual_end = (string?)null,
                break_minutes = (int?)null,
                revenue = (decimal?)null,
            }).ToArray(),
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }, Ct));
    }

    [Fact]
    public async Task A_month_paid_in_zloty_is_written_in_zloty()
    {
        var (client, login) = await api.SignInAsync("tgpln");
        var user = await UserIdAsync(login);

        await WorkTodayAsync(client, await HourlyAsync(client, await PlaceAsync(client, "PLN"), 30m, "10:00", "18:00"));
        await LinkAsync(user);

        var month = Flat(await Bot.HandleAsync(Private(user), "месяц", Ct));

        Assert.StartsWith("Месяц: 1 смена", month);
        Assert.Contains("240 PLN", month);
        Assert.DoesNotContain("₴", month);

        var pay = Flat(await Bot.HandleAsync(Private(user), "зарплата", Ct));

        Assert.Contains("240 PLN", pay);
        Assert.DoesNotContain("₴", pay);
    }

    [Fact]
    public async Task A_month_in_hryvnia_and_zloty_is_a_sum_per_currency_in_the_chat_s_language()
    {
        var (client, login) = await api.SignInAsync("tgmix");
        var user = await UserIdAsync(login);

        var hryvnia = await HourlyAsync(client, await PlaceAsync(client, ""), 100m, "11:00", "22:00");
        var zloty = await HourlyAsync(client, await PlaceAsync(client, "PLN"), 30m, "06:00", "10:00");

        await WorkTodayAsync(client, hryvnia, zloty);
        await LinkAsync(user, "uk");

        var month = Flat(await Bot.HandleAsync(Private(user), "місяць", Ct));

        Assert.StartsWith("Місяць: 1 зміна", month);
        Assert.Contains("₴1 100 + 120 PLN", month);
        // The plain sum of the two would be hryvnia and złoty added as if they matched.
        Assert.DoesNotContain("1 220", month);

        var pay = Flat(await Bot.HandleAsync(Private(user), "зарплатня", Ct));

        Assert.Contains("₴1 100 + 120 PLN", pay);
    }
}
