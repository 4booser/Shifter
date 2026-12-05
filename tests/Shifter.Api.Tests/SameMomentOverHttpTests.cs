using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The same request twice at the same moment: a double tap, a retry, two
/// people after one login. Each write checks first and inserts after, both
/// pass the check, and the unique index decides. The one that lost used to be
/// answered with a 500.
/// </summary>
[Collection("api")]
public sealed class SameMomentOverHttpTests(Api api)
{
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

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, string login)
        => client.PostAsJsonAsync(
            "/shifter/v1/auth/user/register",
            new { login, password = "Integration1@x", first_name = "Тест", last_name = "Тестов" },
            Ct);

    private static Task<HttpResponseMessage> JoinAsync(HttpClient client, string code)
        => client.PostAsJsonAsync("/shifter/v1/teams/join", new { invite_code = code, display_name = "Двойной" }, Ct);

    private static Task<HttpResponseMessage> ReplyAsync(HttpClient client, int gig)
        => client.PostAsJsonAsync($"/shifter/v1/gigs/{gig}/respond", new { quiet = true }, Ct);

    // ==== One login ====

    [Fact]
    public async Task One_login_asked_for_at_once_is_given_once_and_the_rest_are_told_it_is_taken()
    {
        var login = $"samelogin{Random.Shared.Next(100_000, 999_999)}";

        var answers = await Task.WhenAll(Enumerable.Range(0, Many).Select(_ => RegisterAsync(api.CreateClient(), login)));

        Assert.Equal(1, answers.Count(answer => answer.IsSuccessStatusCode));
        Assert.All(answers.Where(answer => !answer.IsSuccessStatusCode), answer => Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode));
        Assert.Equal(1, await WithDbAsync(db => db.Users.CountAsync(user => user.Login == login, Ct)));
    }

    [Fact]
    public async Task A_login_taken_between_the_check_and_the_insert_is_a_conflict()
    {
        var breaker = new Breaker();
        await using var host = breaker.On(api);
        var login = $"gaplogin{Random.Shared.Next(100_000, 999_999)}";

        HttpResponseMessage? other = null;

        breaker.Before("INSERT INTO \"Users\"", async () => other = await RegisterAsync(host.CreateClient(), login));

        var mine = await RegisterAsync(host.CreateClient(), login);

        Assert.True(other!.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Conflict, mine.StatusCode);
        Assert.Contains("already exists", await mine.Content.ReadAsStringAsync(Ct));
    }

    // ==== One person joining one team ====

    [Fact]
    public async Task Joining_twice_at_once_lets_the_person_in_once_and_answers_both()
    {
        var (owner, _) = await api.SignInAsync("dupjoinowner");
        var (joiner, login) = await api.SignInAsync("dupjoiner");
        var team = await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name = "Двойная" }, Ct));
        var code = team.GetProperty("invite_code").GetString()!;

        var answers = await Task.WhenAll(Enumerable.Range(0, Many).Select(_ => JoinAsync(joiner, code)));

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));

        int id = team.GetProperty("id").GetInt32();

        Assert.Equal(1, await WithDbAsync(db => db.TeamMembers.CountAsync(
            member => member.TeamId == id && member.User!.Login == login, Ct)));
    }

    [Fact]
    public async Task A_join_that_another_of_the_same_person_beat_answers_with_the_team()
    {
        var breaker = new Breaker();
        await using var host = breaker.On(api);
        var (owner, _) = await api.SignInAsync("gapjoinowner", host);
        var (joiner, _) = await api.SignInAsync("gapjoiner", host);
        var team = await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name = "Зазор" }, Ct));
        var code = team.GetProperty("invite_code").GetString()!;

        HttpResponseMessage? other = null;

        breaker.Before("INSERT INTO \"TeamMembers\"", async () => other = await JoinAsync(joiner, code));

        var mine = await Read(await JoinAsync(joiner, code));

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(team.GetProperty("id").GetInt32(), mine.GetProperty("id").GetInt32());

        // Counted once in the team it answers with.
        Assert.Equal(2, mine.GetProperty("member_count").GetInt32());
    }

    // ==== One person answering one gig ====

    [Fact]
    public async Task A_second_answer_to_one_gig_at_the_same_moment_is_told_it_already_answered()
    {
        var breaker = new Breaker();
        await using var host = breaker.On(api);
        var (venue, _) = await api.SignInAsync("dupgigvenue", host);
        var (worker, _) = await api.SignInAsync("dupgigworker", host);

        var gig = (await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар на углу",
            category = "bartender",
            photos = Enumerable.Repeat("data:image/jpeg;base64,AAAA", 3).ToArray(),
            title = "Бармен на вечер",
            date = DateTime.UtcNow.AddDays(20).ToString("yyyy-MM-dd"),
            start = "18:00",
            end = "23:00",
            pay_amount = 30m,
            pay_period = "hour",
            city = "Warszawa",
            slots = 1,
        }, Ct))).GetProperty("id").GetInt32();

        HttpResponseMessage? other = null;

        breaker.Before("INSERT INTO \"GigResponses\"", async () => other = await ReplyAsync(worker, gig));

        var mine = await ReplyAsync(worker, gig);

        Assert.True(other!.IsSuccessStatusCode, await other.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Conflict, mine.StatusCode);
        Assert.Contains("already answered", await mine.Content.ReadAsStringAsync(Ct));
    }
}
