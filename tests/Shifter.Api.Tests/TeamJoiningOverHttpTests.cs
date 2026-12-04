using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Getting into a team: a code that works for a week, and a door the owner may choose to open by hand.</summary>
[Collection("api")]
public sealed class TeamJoiningOverHttpTests(Api api)
{
    private static readonly DateTime Start = new(2033, 6, 1, 9, 0, 0, DateTimeKind.Utc);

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

    private sealed record Host(WebApplicationFactory<Program> App, Hands Clock, Pushes Pushes);

    private Host HostAt(DateTime now)
    {
        var clock = new Hands(now);
        var pushes = new Pushes();

        var app = api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton(new AppClock(time: clock));
            services.AddSingleton<IPushNotifier>(pushes);
        }));

        return new Host(app, clock, pushes);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<HttpClient> PersonAsync(Host host, string who)
        => (await api.SignInAsync(who, host.App)).Client;

    private static async Task<JsonElement> TeamAsync(HttpClient owner, string name = "Бар на углу")
        => await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name }));

    private static Task<HttpResponseMessage> JoinAsync(HttpClient who, string code, string? name = null)
        => who.PostAsJsonAsync("/shifter/v1/teams/join", new { invite_code = code, display_name = name });

    private static string Code(JsonElement team) => team.GetProperty("invite_code").GetString()!;

    private static int Id(JsonElement team) => team.GetProperty("id").GetInt32();

    private static async Task<JsonElement> MineAsync(HttpClient who, int team)
        => (await Read(await who.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == team);

    // ==== The code's week ====

    [Fact]
    public async Task A_code_lets_people_in_for_a_week_and_the_owner_is_told_until_when()
    {
        var host = HostAt(Start);
        var owner = await PersonAsync(host, "weekowner");
        var team = await TeamAsync(owner);

        Assert.Equal(Start.AddDays(7), team.GetProperty("invite_code_expires_at").GetDateTime().ToUniversalTime());

        host.Clock.Now = Start.AddDays(7).AddMinutes(-1);

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(await PersonAsync(host, "weekin"), Code(team))).StatusCode);
    }

    [Fact]
    public async Task A_code_past_its_week_is_answered_as_a_code_that_never_was()
    {
        var host = HostAt(Start);
        var owner = await PersonAsync(host, "lateowner");
        var team = await TeamAsync(owner);

        host.Clock.Now = Start.AddDays(7);

        var late = await PersonAsync(host, "latecomer");
        var refused = await JoinAsync(late, Code(team));
        var never = await JoinAsync(late, "ZZZZZZ");

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.Equal(await never.Content.ReadAsStringAsync(Ct), await refused.Content.ReadAsStringAsync(Ct));

        // A new code is a new week.
        var renewed = await Read(await owner.PostAsync($"/shifter/v1/teams/{Id(team)}/code", null));

        Assert.Equal(host.Clock.Now.AddDays(7), renewed.GetProperty("invite_code_expires_at").GetDateTime().ToUniversalTime());
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(late, Code(renewed))).StatusCode);
    }

    [Fact]
    public async Task Members_are_not_shown_the_code_or_its_week()
    {
        var host = HostAt(Start);
        var owner = await PersonAsync(host, "codeowner");
        var member = await PersonAsync(host, "codemember");
        var team = await TeamAsync(owner);

        await Read(await JoinAsync(member, Code(team)));

        var seen = await MineAsync(member, Id(team));

        Assert.Equal(JsonValueKind.Null, seen.GetProperty("invite_code").ValueKind);
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("invite_code_expires_at").ValueKind);
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("join_approval").ValueKind);
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("join_requests").ValueKind);
    }

    // ==== Letting people in by hand ====

    [Fact]
    public async Task A_team_lets_people_straight_in_unless_its_owner_asks_otherwise()
    {
        var host = HostAt(Start);
        var owner = await PersonAsync(host, "doorowner");
        var team = await TeamAsync(owner);

        Assert.False(team.GetProperty("join_approval").GetBoolean());

        var joined = await JoinAsync(await PersonAsync(host, "doorstraight"), Code(team));

        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.False((await Read(joined)).GetProperty("pending").GetBoolean());
    }

    /// <summary>A team that lets people in by hand, with a manager, an ordinary member, and somebody at the door.</summary>
    private sealed record Door(Host Host, int Team, HttpClient Owner, HttpClient Manager, HttpClient Member, HttpClient Newcomer, int NewcomerId, string Code);

    private async Task<Door> DoorAsync(string name)
    {
        var host = HostAt(Start);
        var owner = await PersonAsync(host, $"{name}o");
        var manager = await PersonAsync(host, $"{name}m");
        var member = await PersonAsync(host, $"{name}x");
        var team = await TeamAsync(owner);

        await Read(await JoinAsync(manager, Code(team), "Марта"));
        await Read(await JoinAsync(member, Code(team), "Хома"));

        var managerId = (await Read(await owner.GetAsync(
                $"/shifter/v1/teams/{Id(team)}/planner?from=2033-06-01&to=2033-06-02")))
            .GetProperty("members").EnumerateArray()
            .Single(row => row.GetProperty("display_name").GetString() == "Марта")
            .GetProperty("user_id").GetInt32();

        await Read(await owner.PutAsJsonAsync(
            $"/shifter/v1/teams/{Id(team)}/planner/members/{managerId}/manager", new { is_manager = true }));

        var turned = await Read(await owner.PutAsJsonAsync(
            $"/shifter/v1/teams/{Id(team)}/approval", new { required = true }));

        Assert.True(turned.GetProperty("join_approval").GetBoolean());

        var (newcomer, login) = await api.SignInAsync($"{name}n", host.App);

        using var scope = api.Services.CreateScope();

        var newcomerId = scope.ServiceProvider
            .GetRequiredService<Shifter.Infrastructure.Persistence.DbContexts.ShifterDbContext>()
            .Users.Single(user => user.Login == login).Id;

        return new Door(host, Id(team), owner, manager, member, newcomer, newcomerId, Code(team));
    }

    private static async Task<JsonElement[]> WaitingAsync(HttpClient who, int team)
        => [.. (await Read(await who.GetAsync($"/shifter/v1/teams/{team}/requests"))).EnumerateArray()];

    /// <summary>Everything of a team somebody inside it reads, and the status each answered with.</summary>
    private static async Task<string> InsideAsync(HttpClient who, int team)
    {
        string[] routes =
        [
            $"rota?from=2033-06-01&to=2033-06-14",
            $"planner?from=2033-06-01&to=2033-06-14",
            $"planner/availability?from=2033-06-01&to=2033-06-14",
            "planner/pool?date=2033-06-05",
            "planner/handover?date=2033-06-05",
            "planner/leave",
            "swaps",
        ];

        List<string> answers = [];

        foreach (var route in routes)
            answers.Add($"{route.Split('?')[0]} {(int)(await who.GetAsync($"/shifter/v1/teams/{team}/{route}")).StatusCode}");

        return string.Join(", ", answers);
    }

    [Fact]
    public async Task Somebody_at_the_door_sees_nothing_of_the_team_until_they_are_let_in()
    {
        var door = await DoorAsync("doorwait");

        var asked = await JoinAsync(door.Newcomer, door.Code, "Гнат");

        Assert.Equal(HttpStatusCode.Accepted, asked.StatusCode);

        var answer = await Read(asked);

        Assert.True(answer.GetProperty("pending").GetBoolean());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("invite_code").ValueKind);

        // Not in the list of their teams, and every door of the team shut.
        Assert.DoesNotContain(
            (await Read(await door.Newcomer.GetAsync("/shifter/v1/teams"))).EnumerateArray(),
            row => row.GetProperty("id").GetInt32() == door.Team);

        Assert.Equal(
            "rota 404, planner 404, planner/availability 404, planner/pool 404, planner/handover 404, planner/leave 404, swaps 404",
            await InsideAsync(door.Newcomer, door.Team));

        // What they are told instead: which team they are waiting on.
        var mine = await Read(await door.Newcomer.GetAsync("/shifter/v1/teams/waiting"));

        Assert.Equal([door.Team], mine.EnumerateArray().Select(row => row.GetProperty("team_id").GetInt32()));

        // Asking again is still one request.
        Assert.Equal(HttpStatusCode.Accepted, (await JoinAsync(door.Newcomer, door.Code, "Гнат")).StatusCode);
        Assert.Single(await WaitingAsync(door.Owner, door.Team));

        // The owner and the manager are told, and see the count beside the team.
        Assert.Equal(1, (await MineAsync(door.Owner, door.Team)).GetProperty("join_requests").GetInt32());
        Assert.Equal(1, (await MineAsync(door.Manager, door.Team)).GetProperty("join_requests").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await MineAsync(door.Member, door.Team)).GetProperty("join_requests").ValueKind);
    }

    [Fact]
    public async Task A_manager_letting_somebody_in_opens_the_team_to_them()
    {
        var door = await DoorAsync("doorlet");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        var waiting = await WaitingAsync(door.Manager, door.Team);

        Assert.Equal("Гнат", waiting.Single().GetProperty("display_name").GetString());

        var left = await Read(await door.Manager.PostAsync(
            $"/shifter/v1/teams/{door.Team}/requests/{waiting.Single().GetProperty("id").GetInt32()}/approve", null));

        Assert.Empty(left.EnumerateArray());

        Assert.Equal(
            "rota 200, planner 200, planner/availability 200, planner/pool 200, planner/handover 200, planner/leave 200, swaps 200",
            await InsideAsync(door.Newcomer, door.Team));

        var rota = await Read(await door.Owner.GetAsync($"/shifter/v1/teams/{door.Team}/rota?from=2033-06-01&to=2033-06-02"));

        Assert.Contains(
            rota.GetProperty("members").EnumerateArray(),
            member => member.GetProperty("display_name").GetString() == "Гнат");

        Assert.Empty((await Read(await door.Newcomer.GetAsync("/shifter/v1/teams/waiting"))).EnumerateArray());
        Assert.Equal(["Вас впустили"], door.Host.Pushes.To(door.NewcomerId));
    }

    [Fact]
    public async Task Somebody_turned_away_stays_outside()
    {
        var door = await DoorAsync("doorno");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        var request = (await WaitingAsync(door.Owner, door.Team)).Single().GetProperty("id").GetInt32();

        var left = await Read(await door.Owner.DeleteAsync($"/shifter/v1/teams/{door.Team}/requests/{request}"));

        Assert.Empty(left.EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await door.Newcomer.GetAsync(
            $"/shifter/v1/teams/{door.Team}/rota?from=2033-06-01&to=2033-06-02")).StatusCode);
        Assert.Empty((await Read(await door.Newcomer.GetAsync("/shifter/v1/teams/waiting"))).EnumerateArray());
        Assert.Empty(door.Host.Pushes.To(door.NewcomerId));
    }

    [Fact]
    public async Task Somebody_waiting_can_take_the_request_back_the_way_a_team_is_left()
    {
        var door = await DoorAsync("doorback");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        Assert.Equal(HttpStatusCode.NoContent, (await door.Newcomer.DeleteAsync($"/shifter/v1/teams/{door.Team}/me")).StatusCode);
        Assert.Empty(await WaitingAsync(door.Owner, door.Team));

        // And with nothing left to take back, the team is a door like any other.
        Assert.Equal(HttpStatusCode.NotFound, (await door.Newcomer.DeleteAsync($"/shifter/v1/teams/{door.Team}/me")).StatusCode);
    }

    [Fact]
    public async Task An_ordinary_member_neither_sees_nor_answers_the_door()
    {
        var door = await DoorAsync("doormember");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        var request = (await WaitingAsync(door.Owner, door.Team)).Single().GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.Forbidden, (await door.Member.GetAsync($"/shifter/v1/teams/{door.Team}/requests")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await door.Member.PostAsync(
            $"/shifter/v1/teams/{door.Team}/requests/{request}/approve", null)).StatusCode);

        // Somebody waiting cannot let themselves in either.
        Assert.Equal(HttpStatusCode.NotFound, (await door.Newcomer.PostAsync(
            $"/shifter/v1/teams/{door.Team}/requests/{request}/approve", null)).StatusCode);

        Assert.Single(await WaitingAsync(door.Owner, door.Team));
    }

    [Fact]
    public async Task Turning_the_door_off_lets_newcomers_straight_in_and_leaves_whoever_waits_to_be_answered()
    {
        var door = await DoorAsync("dooroff");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        await Read(await door.Owner.PutAsJsonAsync($"/shifter/v1/teams/{door.Team}/approval", new { required = false }));

        var later = await PersonAsync(door.Host, "dooroffl");

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(later, door.Code)).StatusCode);
        Assert.Single(await WaitingAsync(door.Owner, door.Team));
    }

    [Fact]
    public async Task Somebody_who_was_waiting_and_then_walked_in_is_no_longer_at_the_door()
    {
        var door = await DoorAsync("doorwalk");

        await JoinAsync(door.Newcomer, door.Code, "Гнат");

        await Read(await door.Owner.PutAsJsonAsync($"/shifter/v1/teams/{door.Team}/approval", new { required = false }));

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(door.Newcomer, door.Code, "Гнат")).StatusCode);

        // Nobody is told they are still waiting, and nobody can turn away a member.
        Assert.Empty(await WaitingAsync(door.Owner, door.Team));
        Assert.Empty((await Read(await door.Newcomer.GetAsync("/shifter/v1/teams/waiting"))).EnumerateArray());
        Assert.Equal(0, (await MineAsync(door.Owner, door.Team)).GetProperty("join_requests").GetInt32());
    }

    [Fact]
    public async Task Somebody_waiting_is_told_nothing_of_the_team_but_its_name()
    {
        var door = await DoorAsync("doorsize");

        var answer = await Read(await JoinAsync(door.Newcomer, door.Code, "Гнат"));

        Assert.Equal("Бар на углу", answer.GetProperty("name").GetString());
        Assert.Equal(0, answer.GetProperty("member_count").GetInt32());
    }
}
