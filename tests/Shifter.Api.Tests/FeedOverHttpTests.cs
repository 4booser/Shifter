using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The calendar subscription: a secret link that hands one person's shifts to whoever holds it, and to nobody once it is changed or switched off.</summary>
[Collection("api")]
public sealed class FeedOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> IssueAsync(HttpClient owner)
    {
        var issued = await owner.PostAsync("/shifter/v1/feed", null, Ct);

        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);

        return (await issued.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString()!;
    }

    private Task<HttpResponseMessage> ReadAsync(string token) =>
        api.CreateClient().GetAsync($"/feed/{token}.ics", Ct);

    [Fact]
    public async Task The_link_gives_the_calendar_and_its_owner_sees_the_same_link()
    {
        var (owner, _) = await api.SignInAsync("feedown");
        var token = await IssueAsync(owner);

        var read = await ReadAsync(token);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("text/calendar", read.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("BEGIN:VCALENDAR", await read.Content.ReadAsStringAsync(Ct));

        var current = await owner.GetFromJsonAsync<JsonElement>("/shifter/v1/feed", Ct);

        Assert.Equal(token, current.GetProperty("token").GetString());
    }

    [Fact]
    public async Task Every_event_carries_one_stamp_and_a_shift_s_hours_are_the_instants_they_name()
    {
        // Nobody has said where they are, so the app's zone is theirs: Kyiv.
        var (owner, _) = await api.SignInAsync("feedbody");
        var kyiv = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");
        var day = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(20);

        var night = await TemplateAsync(owner, "Ночь у стойки, название длиннее строки", "22:00", "06:00");

        var struck = await owner.PostAsJsonAsync("/shifter/v1/days/bulk", new
        {
            dates = new[] { $"{day:yyyy-MM-dd}" },
            shift_id = night,
            mode = "add",
        }, Ct);

        Assert.Equal(HttpStatusCode.OK, struck.StatusCode);

        var made = await owner.PostAsJsonAsync("/shifter/v1/events", new
        {
            name = "Стоматолог",
            symbol = (string?)null,
            colour = "#64748b",
            start_date = $"{day:yyyy-MM-dd}",
            end_date = $"{day:yyyy-MM-dd}",
            start_time = (string?)null,
            end_time = (string?)null,
            note = (string?)null,
            kind = "ordinary",
            cost = 0,
        }, Ct);

        Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync(Ct));

        var bytes = await (await ReadAsync(await IssueAsync(owner))).Content.ReadAsByteArrayAsync(Ct);
        var text = Encoding.UTF8.GetString(bytes);

        // Lines end in CRLF and none is longer than 75 octets: longer ones are folded.
        Assert.EndsWith("\r\n", text);
        Assert.DoesNotMatch(new Regex("[^\r]\n"), text);

        var physical = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.All(physical, line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75, line));

        var lines = Regex.Replace(text, "\r\n[ \t]", "").Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        var events = Regex.Matches(string.Join("\n", lines), "BEGIN:VEVENT\n(.*?)\nEND:VEVENT", RegexOptions.Singleline)
            .Select(match => match.Groups[1].Value.Split('\n'))
            .ToArray();

        Assert.Equal(2, events.Length);

        // Exactly one DTSTAMP in each, in UTC.
        Assert.All(events, lines => Assert.Matches("^DTSTAMP:\\d{8}T\\d{6}Z$", Assert.Single(lines, line => line.StartsWith("DTSTAMP"))));

        // The night as the instants it begins and ends, in UTC, read in the person's zone.
        var shift = events.Single(lines => lines.Any(line => line.StartsWith("UID:shift-")));
        var start = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(22, 0)), kyiv);
        var end = TimeZoneInfo.ConvertTimeToUtc(day.AddDays(1).ToDateTime(new TimeOnly(6, 0)), kyiv);

        Assert.Contains($"DTSTART:{start:yyyyMMdd'T'HHmmss'Z'}", shift);
        Assert.Contains($"DTEND:{end:yyyyMMdd'T'HHmmss'Z'}", shift);
        Assert.Contains("SUMMARY:Ночь у стойки, название длиннее строки".Replace(",", "\\,"), shift);
        Assert.Contains("X-WR-TIMEZONE:Europe/Kyiv", lines);
    }

    private static async Task<int> TemplateAsync(HttpClient client, string name, string start, string end)
    {
        var made = await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name,
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = start,
            end_time = end,
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }, Ct);

        Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync(Ct));

        return (await made.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task A_new_link_retires_the_old_one()
    {
        var (owner, _) = await api.SignInAsync("feedrot");
        var old = await IssueAsync(owner);
        var fresh = await IssueAsync(owner);

        Assert.NotEqual(old, fresh);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(fresh)).StatusCode);
    }

    [Fact]
    public async Task A_switched_off_link_answers_nothing()
    {
        var (owner, _) = await api.SignInAsync("feedoff");
        var token = await IssueAsync(owner);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/shifter/v1/feed", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);

        var current = await owner.GetFromJsonAsync<JsonElement>("/shifter/v1/feed", Ct);

        Assert.Equal(JsonValueKind.Null, current.GetProperty("token").ValueKind);
    }

    [Theory]
    [InlineData("made-up")]
    [InlineData("too-short")]
    [InlineData("too-long")]
    public async Task A_link_nobody_was_given_answers_nothing(string which)
    {
        string token = which switch
        {
            "too-short" => "abc",
            "too-long" => new string('a', 65),
            _ => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()),
        };

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);
    }

    [Fact]
    public async Task The_link_of_an_inactive_account_answers_nothing()
    {
        var (owner, login) = await api.SignInAsync("feedidle");
        var token = await IssueAsync(owner);

        using (var scope = api.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
                .Where(user => user.Login == login)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsActive, false), Ct);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);
    }
}
