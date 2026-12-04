using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>What a stroke says back about the days it reached: a client that takes one back has to know which of them it changed.</summary>
[Collection("api")]
public sealed class StrokeOverHttpTests(Api api)
{
    private const string Had = "2031-07-01";
    private const string Bare = "2031-07-02";
    private const string Never = "2031-07-03";

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<int> TemplateAsync(HttpClient client)
    {
        var made = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "18:00",
            end_time = "23:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }));

        return made.GetProperty("id").GetInt32();
    }

    /// <summary>The stroke's answer by date: whether it changed the day, and the version it left it on.</summary>
    private static async Task<Dictionary<string, (bool Changed, int Version)>> Stroke(
        HttpClient client, int shift, string mode, params string[] dates)
    {
        var answer = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/days/bulk", new { dates, shift_id = shift, mode }));

        return answer.EnumerateArray().ToDictionary(
            day => day.GetProperty("date").GetString()!,
            day => (day.GetProperty("changed").GetBoolean(), day.GetProperty("version").GetInt32()));
    }

    [Fact]
    public async Task A_stroke_names_the_days_it_changed_and_those_it_only_reached()
    {
        var (client, _) = await api.SignInAsync("stroke");
        var shift = await TemplateAsync(client);

        // One day has the shift already, with a record typed on it.
        var saved = await Read(await client.PutAsJsonAsync($"/shifter/v1/days/{Had}", new
        {
            shifts = new[] { new { shift_id = shift, worked = true, revenue = 12000m, guests = 40 } },
            sales = Array.Empty<object>(),
            tips = 500m,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = "keep me",
        }));

        var before = saved.GetProperty("version").GetInt32();

        var added = await Stroke(client, shift, "add", Had, Bare);

        // Reached, and left as it was: nothing to take back there.
        Assert.Equal((false, before), added[Had]);
        Assert.Equal((true, 1), added[Bare]);

        // The same stroke again changes nothing, and says so of every day.
        var again = await Stroke(client, shift, "add", Had, Bare);

        Assert.Equal((false, before), again[Had]);
        Assert.Equal((false, 1), again[Bare]);

        var removed = await Stroke(client, shift, "remove", Had, Bare, Never);

        Assert.Equal((true, before + 1), removed[Had]);
        Assert.Equal((true, 2), removed[Bare]);
        // A date with no row is given none, and is not named.
        Assert.False(removed.ContainsKey(Never));

        var gone = await Stroke(client, shift, "remove", Had, Bare);

        Assert.Equal((false, before + 1), gone[Had]);
        Assert.Equal((false, 2), gone[Bare]);
    }

    [Fact]
    public async Task The_answer_is_still_the_day_an_older_client_reads()
    {
        var (client, _) = await api.SignInAsync("strokeshape");
        var shift = await TemplateAsync(client);

        var answer = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/days/bulk", new { dates = new[] { Bare }, shift_id = shift, mode = "add" }));

        var day = Assert.Single(answer.EnumerateArray());

        // Everything a day carries anywhere else is here under the same names.
        Assert.Equal(Bare, day.GetProperty("date").GetString());
        Assert.Equal(shift, day.GetProperty("shifts")[0].GetProperty("shift_id").GetInt32());
        Assert.Equal(1, day.GetProperty("version").GetInt32());
        Assert.Equal(JsonValueKind.Array, day.GetProperty("sales").ValueKind);
        Assert.Equal(JsonValueKind.Null, day.GetProperty("tips").ValueKind);
        Assert.Equal(0m, day.GetProperty("fine").GetDecimal());

        var read = await Read(await client.GetAsync($"/shifter/v1/days?from={Bare}&to={Bare}"));
        var names = (JsonElement one) => one.EnumerateObject().Select(property => property.Name).Order().ToArray();

        Assert.Equal(
            names(read.GetProperty("days")[0]).Append("changed").Order().ToArray(),
            names(day));
    }
}
