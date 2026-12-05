using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// Two saves of one day at the same moment: two devices, a double tap, a
/// webhook landing while somebody types. The version a save names has to hold
/// up to the write, not only to a look taken just before it, and the unique
/// index on a day has to answer the loser with a conflict rather than a 500.
/// </summary>
[Collection("api")]
public sealed class DayRacesOverHttpTests(Api api)
{
    private static readonly DateOnly Date = new(2032, 4, 14);

    private const int Many = 5;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, decimal tips, int? version, int[]? shifts = null)
        => client.PutAsJsonAsync($"/shifter/v1/days/{Date:yyyy-MM-dd}", new
        {
            shifts = (shifts ?? []).Select(id => new { shift_id = id, worked = true }).ToArray(),
            sales = Array.Empty<object>(),
            tips,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
            version,
        });

    private static async Task<JsonElement> DayAsync(HttpClient client)
        => (await Read(await client.GetAsync($"/shifter/v1/days?from={Date:yyyy-MM-dd}&to={Date:yyyy-MM-dd}")))
            .GetProperty("days")[0];

    private static async Task<int> TemplateAsync(HttpClient client)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
        }))).GetProperty("id").GetInt32();

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> UserIdAsync(string login)
        => WithDbAsync(db => db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct));

    private Task<int> RowsAsync(int userId)
        => WithDbAsync(db => db.Days.CountAsync(day => day.UserId == userId && day.Date == Date, Ct));

    private static int[] Statuses(IEnumerable<HttpResponseMessage> responses)
        => responses.Select(response => (int)response.StatusCode).ToArray();

    /// <summary>A placement delivered from outside, through the merge a webhook uses.</summary>
    private static Task MergeAsync(IServiceProvider services, int userId, int shiftId)
    {
        var scope = services.CreateScope();

        return scope.ServiceProvider.GetRequiredService<IShifterCommand>()
            .MergeDayShiftAsync(
                userId,
                Date,
                new DayShift
                {
                    ShiftId = shiftId,
                    SalaryPeriod = SalaryPeriod.Hour,
                    SalaryAmount = 100m,
                    StartTime = new TimeOnly(10, 45),
                    EndTime = new TimeOnly(23, 15),
                    Worked = true,
                },
                new MergeTerms(),
                Ct)
            .ContinueWith(done =>
            {
                scope.Dispose();

                return done;
            }, TaskScheduler.Default)
            .Unwrap();
    }

    // ==== Saves that name the version they saw ====

    [Fact]
    public async Task Saves_holding_one_version_at_once_let_exactly_one_through()
    {
        var (client, login) = await api.SignInAsync("sameversion");
        var version = (await Read(await PutAsync(client, 10m, null))).GetProperty("version").GetInt32();

        var answers = await Task.WhenAll(
            Enumerable.Range(1, Many).Select(i => PutAsync(client, 100m + i, version)));

        Assert.Equal(1, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
        Assert.Equal(Many - 1, answers.Count(answer => answer.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(version + 1, (await DayAsync(client)).GetProperty("version").GetInt32());
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
    }

    [Fact]
    public async Task A_save_whose_version_moved_just_before_its_write_is_refused()
    {
        // The other device's save lands in the gap between this one's read
        // and its write. A look taken first passes for both, and the second
        // wrote over the first with a 200 and nobody told.
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, _) = await api.SignInAsync("versiongap", host);
        var version = (await Read(await PutAsync(client, 10m, null))).GetProperty("version").GetInt32();

        HttpResponseMessage? other = null;

        breaker.Before("UPDATE \"Days\"", async () => other = await PutAsync(client, 200m, version));

        var mine = await PutAsync(client, 300m, version);

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, mine.StatusCode);

        var day = await DayAsync(client);

        Assert.Equal(200m, day.GetProperty("tips").GetDecimal());
        Assert.Equal(version + 1, day.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Saves_onto_an_empty_day_at_once_make_one_row_and_answer_no_500()
    {
        var (client, login) = await api.SignInAsync("emptyrace");

        var answers = await Task.WhenAll(
            Enumerable.Range(1, Many).Select(i => PutAsync(client, 100m + i, 0)));

        Assert.DoesNotContain(500, Statuses(answers));
        Assert.Equal(1, answers.Count(answer => answer.StatusCode == HttpStatusCode.OK));
        Assert.Equal(Many - 1, answers.Count(answer => answer.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
        Assert.Equal(1, (await DayAsync(client)).GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task A_second_save_making_the_same_day_is_a_conflict_not_a_500()
    {
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, login) = await api.SignInAsync("emptygap", host);

        HttpResponseMessage? other = null;

        breaker.Before("INSERT INTO \"Days\"", async () => other = await PutAsync(client, 200m, 0));

        var mine = await PutAsync(client, 300m, 0);

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, mine.StatusCode);
        Assert.Equal(200m, (await DayAsync(client)).GetProperty("tips").GetDecimal());
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
    }

    // ==== Saves from clients that name no version ====

    [Fact]
    public async Task Saves_naming_no_version_all_go_through_and_the_last_one_stays()
    {
        var (client, login) = await api.SignInAsync("noversion");

        var answers = await Task.WhenAll(
            Enumerable.Range(1, Many).Select(i => PutAsync(client, 100m + i, null)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));

        var day = await DayAsync(client);

        // Each one wrote over the day as the one before left it.
        Assert.Equal(Many, day.GetProperty("version").GetInt32());
        Assert.Contains(day.GetProperty("tips").GetDecimal(), Enumerable.Range(1, Many).Select(i => 100m + i));
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
    }

    [Fact]
    public async Task A_save_naming_no_version_writes_over_one_that_landed_just_before_it()
    {
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, login) = await api.SignInAsync("lastword", host);

        HttpResponseMessage? other = null;

        // On an empty day, so the two meet on the unique index.
        breaker.Before("INSERT INTO \"Days\"", async () => other = await PutAsync(client, 200m, null));

        var mine = await PutAsync(client, 300m, null);

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);

        // And on a day that is there, so they meet on the version.
        breaker.Before("UPDATE \"Days\"", async () => other = await PutAsync(client, 400m, null));

        mine = await PutAsync(client, 500m, null);

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(HttpStatusCode.OK, mine.StatusCode);

        var day = await DayAsync(client);

        Assert.Equal(500m, day.GetProperty("tips").GetDecimal());
        Assert.Equal(4, day.GetProperty("version").GetInt32());
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
    }

    // ==== A delivery and a save on one new day ====

    [Fact]
    public async Task A_delivery_landing_while_a_save_makes_the_day_answers_no_500()
    {
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, login) = await api.SignInAsync("deliverfirst", host);
        var user = await UserIdAsync(login);
        var shift = await TemplateAsync(client);

        breaker.Before("INSERT INTO \"Days\"", () => MergeAsync(host.Services, user, shift));

        // A client naming no version keeps the last word over the delivery.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(client, 50m, null, [shift])).StatusCode);
        Assert.Equal(1, await RowsAsync(user));
        Assert.Equal(50m, (await DayAsync(client)).GetProperty("tips").GetDecimal());
    }

    [Fact]
    public async Task A_delivery_landing_while_a_save_that_saw_the_day_empty_makes_it_stops_that_save()
    {
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, login) = await api.SignInAsync("deliverheld", host);
        var user = await UserIdAsync(login);
        var shift = await TemplateAsync(client);

        breaker.Before("INSERT INTO \"Days\"", () => MergeAsync(host.Services, user, shift));

        Assert.Equal(HttpStatusCode.Conflict, (await PutAsync(client, 50m, 0)).StatusCode);

        // The delivery is what stands.
        var day = await DayAsync(client);

        Assert.Equal(1, day.GetProperty("shifts").GetArrayLength());
        Assert.Equal(1, await RowsAsync(user));
    }

    [Fact]
    public async Task A_save_landing_while_a_delivery_makes_the_day_leaves_the_delivery_on_it()
    {
        var breaker = new Breaker();
        var host = breaker.On(api);
        var (client, login) = await api.SignInAsync("savefirst", host);
        var user = await UserIdAsync(login);
        var shift = await TemplateAsync(client);

        HttpResponseMessage? saved = null;

        breaker.Before("INSERT INTO \"Days\"", async () => saved = await PutAsync(client, 50m, 0));

        // The delivery meets the day the save just made and lands on it
        // rather than failing, which a webhook would only send again.
        await MergeAsync(host.Services, user, shift);

        Assert.Equal(HttpStatusCode.OK, saved!.StatusCode);

        var day = await DayAsync(client);

        Assert.Equal(50m, day.GetProperty("tips").GetDecimal());
        Assert.Equal(1, day.GetProperty("shifts").GetArrayLength());
        Assert.Equal(2, day.GetProperty("version").GetInt32());
        Assert.Equal(1, await RowsAsync(user));
    }

    // ==== A day made by painting it ====

    [Fact]
    public async Task A_painted_day_starts_at_version_one_and_a_screen_that_saw_it_empty_is_stopped()
    {
        var (client, login) = await api.SignInAsync("painted");

        var painted = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/days/colour", new { days = new[] { new { date = Date, colour = "#FF8800" } } }));

        Assert.Equal(1, painted[0].GetProperty("version").GetInt32());

        var repainted = await Read(await client.PostAsJsonAsync(
            "/shifter/v1/days/colour", new { days = new[] { new { date = Date, colour = "#0088FF" } } }));

        Assert.Equal(2, repainted[0].GetProperty("version").GetInt32());

        // A screen opened before the paint saw an empty day, which is version zero.
        var refused = await PutAsync(client, 50m, 0);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("#0088FF", (await DayAsync(client)).GetProperty("colour").GetString());

        // One that names nothing saves as it always did.
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(client, 50m, null)).StatusCode);
        Assert.Equal(1, await RowsAsync(await UserIdAsync(login)));
    }
}
