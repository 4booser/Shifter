using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A night shift is saved, read back and priced at the hours it really lasted in Kyiv: nine on the night the
/// clocks go back, seven on the night they go forward, eight on any other.</summary>
[Collection("api")]
public sealed class ClockChangeOverHttpTests(Api api)
{
    /// <summary>25 October 2026, 04:00 back to 03:00.</summary>
    private const string Autumn = "2026-10-24";

    /// <summary>28 March 2027, 03:00 on to 04:00.</summary>
    private const string Spring = "2027-03-27";

    private const string Ordinary = "2026-10-17";

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>22:00–06:00 at a hundred an hour, no break, at no place: nothing but the hours moves the money.</summary>
    private static async Task<int> NightAsync(HttpClient client, string start = "22:00", string end = "06:00")
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Ночь",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = start,
            end_time = end,
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }))).GetProperty("id").GetInt32();

    [Theory]
    [InlineData(Autumn, 9, 900)]
    [InlineData(Spring, 7, 700)]
    [InlineData(Ordinary, 8, 800)]
    public async Task A_night_is_saved_and_read_back_at_the_hours_it_lasted(string date, double hours, decimal earned)
    {
        // Nobody has said where they are, so the app's zone is theirs: Kyiv.
        var (client, _) = await api.SignInAsync("dstnight");
        var night = await NightAsync(client);

        var saved = await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{date}", new
        {
            shifts = new[]
            {
                new { shift_id = night, worked = true, actual_start = "22:00", actual_end = "06:00", break_minutes = 0 },
            },
            sales = Array.Empty<object>(),
            tips = 0m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
            version = (int?)null,
        }));

        Assert.Equal(hours, saved.GetProperty("hours").GetDouble());
        Assert.Equal(earned, saved.GetProperty("earned").GetDecimal());

        // The wall hours are still what is shown.
        var shift = Assert.Single(saved.GetProperty("shifts").EnumerateArray());

        Assert.Equal("22:00", shift.GetProperty("start_time").GetString());
        Assert.Equal("06:00", shift.GetProperty("end_time").GetString());

        var range = await Read(await client.GetAsync($"/shifter/v1/days?from={date}&to={date}"));

        Assert.Equal(hours, range.GetProperty("hours").GetDouble());
        Assert.Equal(earned, range.GetProperty("total_earned").GetDecimal());
        Assert.Equal(hours, Assert.Single(range.GetProperty("days").EnumerateArray()).GetProperty("hours").GetDouble());
    }

    [Fact]
    public async Task A_draft_beside_a_day_already_there_is_priced_at_the_real_hours()
    {
        var (client, _) = await api.SignInAsync("dstdraft");
        var lunch = await NightAsync(client, "11:00", "15:00");
        var night = await NightAsync(client);

        // A lunch already on the autumn day: the draft evening joins it.
        await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Autumn}", new
        {
            shifts = new[] { new { shift_id = lunch, worked = false } },
            sales = Array.Empty<object>(),
            tips = 0m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
            version = (int?)null,
        }));

        var priced = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/days/price", new { shift_id = night, dates = new[] { Autumn, Spring } }));

        // Nine hours and seven.
        Assert.Equal(16, priced.GetProperty("hours").GetDouble());
        Assert.Equal(1_600m, priced.GetProperty("base_pay").GetDecimal());
    }
}
