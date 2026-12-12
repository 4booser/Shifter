using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Who may do what in a team: every route that changes something, asked by everybody who might try.</summary>
[Collection("api")]
public sealed class TeamRolesOverHttpTests(Api api)
{
    /// <summary>How the team sees whoever is asking.</summary>
    public enum Role
    {
        /// <summary>Has an account and was never in the team.</summary>
        Outsider,

        /// <summary>Was in the team and left it.</summary>
        Former,

        /// <summary>In the team, with nothing more than that.</summary>
        Member,

        /// <summary>Trusted with the board by the owner.</summary>
        Manager,

        Owner,
    }

    /// <summary>
    /// Every route of the three team controllers that changes something, and
    /// the status each kind of caller gets. The first figure is for anybody
    /// outside the team, whether they never joined or have left: the two are
    /// asked separately and must be told the same.
    ///
    /// Where a route works on one particular thing — an offer, a request, a
    /// swap — it is listed twice: on somebody else's, where no role helps,
    /// and on the caller's own, where none is needed.
    /// </summary>
    private static readonly (string Route, int Outside, int Member, int Manager, int Owner)[] Table =
    [
        // The team itself.
        ("DELETE teams/{id}/me", 404, 204, 204, 204),
        ("POST teams/{id}/code", 404, 403, 403, 200),
        ("PATCH teams/{id}/me", 404, 200, 200, 200),
        ("PUT teams/{id}/me/location", 404, 200, 200, 200),
        ("PUT teams/{id}", 404, 403, 403, 200),
        ("DELETE teams/{id}", 404, 403, 403, 204),
        ("POST teams/{id}/owner", 404, 403, 403, 200),

        // Who is in it: the owner takes out anybody else, a manager the
        // ordinary members, and nobody takes out the owner.
        ("DELETE teams/{id}/members/{id}, an ordinary member", 404, 403, 200, 200),
        ("DELETE teams/{id}/members/{id}, a manager", 404, 403, 403, 200),
        ("DELETE teams/{id}/members/{id}, the owner", 404, 403, 403, 403),
        ("PUT teams/shifts/{id}/visibility, of a colleague's shift", 404, 404, 404, 404),
        ("POST teams/{id}/cover/{shift}", 404, 200, 200, 200),
        ("DELETE teams/{id}/cover/offers/{id}, a colleague's offer", 404, 403, 403, 403),
        ("DELETE teams/{id}/cover/offers/{id}, their own offer", 404, 204, 204, 204),
        ("POST teams/{id}/cover/offers/{id}/accept, for a colleague's shift", 404, 403, 403, 403),
        ("POST teams/{id}/cover/offers/{id}/accept, for their own shift", 404, 200, 200, 200),

        // The door: setting it is the owner's, answering it the owner's and the managers'.
        ("PUT teams/{id}/approval", 404, 403, 403, 200),
        ("POST teams/{id}/requests/{id}/approve", 404, 403, 200, 200),
        ("DELETE teams/{id}/requests/{id}", 404, 403, 200, 200),

        // The board: planning is the owner's and the managers'.
        ("POST planner/assignments", 404, 403, 200, 200),
        ("PUT planner/assignments/{id}", 404, 403, 200, 200),
        ("DELETE planner/assignments/{id}", 404, 403, 204, 204),
        ("POST planner/publish", 404, 403, 200, 200),
        ("POST planner/fill", 404, 403, 200, 200),
        ("POST planner/copy-week", 404, 403, 200, 200),
        ("POST planner/leave/{id}/decision, on a colleague's request", 404, 403, 200, 200),
        ("POST planner/leave/{id}/decision, on their own request", 404, 403, 403, 403),
        // Nobody deletes somebody else's request: an approval is taken back
        // by revoking it, with a reason, and the request stays.
        ("DELETE planner/leave/{id}, a colleague's request", 404, 403, 403, 403),
        ("POST planner/leave/{id}/revoke, a colleague's approved request", 404, 403, 200, 200),
        ("POST planner/leave/{id}/revoke, their own approved request", 404, 403, 403, 403),
        ("PUT planner/members/{id}/manager", 404, 403, 403, 204),

        // The board: what anybody on the crew does for themselves.
        ("POST planner/availability", 404, 200, 200, 200),
        ("POST planner/pool", 404, 200, 200, 200),
        ("POST planner/handover", 404, 200, 200, 200),
        ("POST planner/handover/stops", 404, 200, 200, 200),
        ("DELETE planner/handover/stops/{id}", 404, 200, 200, 200),
        ("POST planner/leave", 404, 200, 200, 200),
        ("DELETE planner/leave/{id}, their own request", 404, 200, 200, 200),
        ("POST planner/assignments/{id}/accept, a shift asked of a colleague", 404, 403, 403, 403),
        ("POST planner/assignments/{id}/accept, a shift asked of them", 404, 200, 200, 200),
        ("POST planner/assignments/{id}/decline, a shift asked of a colleague", 404, 403, 403, 403),
        ("POST planner/assignments/{id}/decline, a shift asked of them", 404, 200, 200, 200),

        // Swaps.
        ("POST swaps", 404, 200, 200, 200),
        ("POST swaps/{id}/accept, a swap between two colleagues", 404, 403, 403, 403),
        ("POST swaps/{id}/accept, a swap offered to them", 404, 200, 200, 200),
        ("POST swaps/{id}/withdraw, a swap between two colleagues", 404, 403, 403, 403),
        ("POST swaps/{id}/withdraw, their own swap", 404, 200, 200, 200),
    ];

    public static TheoryData<string, Role, int> Matrix()
    {
        var rows = new TheoryData<string, Role, int>();

        foreach (var (route, outside, member, manager, owner) in Table)
        {
            rows.Add(route, Role.Outsider, outside);
            rows.Add(route, Role.Former, outside);
            rows.Add(route, Role.Member, member);
            rows.Add(route, Role.Manager, manager);
            rows.Add(route, Role.Owner, owner);
        }

        return rows;
    }

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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

    // ==== One crew for the whole table ====

    private sealed record Person(HttpClient Client, int Id, int Shift);

    /// <summary>
    /// The team every row is asked of. Mate and Peer are two more ordinary
    /// members, there to be the other side of whatever a row needs: the one
    /// whose shift is asked for, the two whose swap is not the caller's.
    /// </summary>
    private sealed record Scene(
        int Team,
        JsonElement Invite,
        Person Owner,
        Person Manager,
        Person Member,
        Person Mate,
        Person Peer,
        Person Former,
        Person Outsider)
    {
        public Person As(Role role) => role switch
        {
            Role.Owner => Owner,
            Role.Manager => Manager,
            Role.Member => Member,
            Role.Former => Former,
            _ => Outsider,
        };
    }

    // Built once and shared: nothing a row does changes what the next one
    // finds, because each makes the thing it acts on and gives it a day of its own.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Scene? _scene;

    // A year of its own, so the days handed out below meet nothing else in the run.
    private static readonly DateOnly First = new(2034, 1, 1);
    private static int _days;

    /// <summary>A day no other row has used.</summary>
    private static DateOnly Fresh() => First.AddDays(Interlocked.Increment(ref _days));

    private async Task<Scene> SceneAsync()
    {
        await Gate.WaitAsync(Ct);

        try
        {
            return _scene ??= await BuildAsync();
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<Person> PersonAsync(string who)
    {
        var (client, login) = await api.SignInAsync(who);

        var id = await WithDbAsync(db => db.Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct));

        var shift = await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = (int?)null,
            start_time = "11:00",
            end_time = "22:00",
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = false,
        }));

        return new Person(client, id, shift.GetProperty("id").GetInt32());
    }

    private static async Task JoinAsync(Person person, JsonElement team, string name)
        => await Read(await person.Client.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = name,
        }));

    private static async Task GrantAsync(Person owner, int team, Person to, bool manager)
        => await Read(await owner.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/members/{to.Id}/manager", new { is_manager = manager }));

    private async Task<Scene> BuildAsync()
    {
        var owner = await PersonAsync("roleowner");
        var manager = await PersonAsync("rolemanager");
        var member = await PersonAsync("rolemember");
        var mate = await PersonAsync("rolemate");
        var peer = await PersonAsync("rolepeer");
        var former = await PersonAsync("roleformer");
        var outsider = await PersonAsync("roleoutsider");

        var team = await Read(await owner.Client.PostAsJsonAsync("/shifter/v1/teams", new { name = "Смена" }));
        var id = team.GetProperty("id").GetInt32();

        await JoinAsync(manager, team, "Марта");
        await JoinAsync(member, team, "Роман");
        await JoinAsync(mate, team, "Хома");
        await JoinAsync(peer, team, "Петро");
        await JoinAsync(former, team, "Федір");

        await GrantAsync(owner, id, manager, manager: true);

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await former.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode);

        return new Scene(id, team, owner, manager, member, mate, peer, former, outsider);
    }

    // ==== What a row needs before it can be asked ====

    /// <summary>Puts the person's shift on a day of its own and says which placement that is.</summary>
    private async Task<int> PlaceAsync(Person person, bool needsCover = false)
    {
        var date = Fresh();

        await Read(await person.Client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = new[]
            {
                new
                {
                    shift_id = person.Shift,
                    worked = false,
                    needs_cover = needsCover,
                    actual_start = (string?)null,
                    actual_end = (string?)null,
                    break_minutes = (int?)null,
                    revenue = (decimal?)null,
                },
            },
            sales = Array.Empty<object>(),
            tips = (decimal?)null,
            tips_cash = (decimal?)null,
            deductions = 0m,
            deduction_reason = (string?)null,
            note = (string?)null,
        }));

        return await WithDbAsync(db => db.DayShifts
            .Where(entry => entry.ShiftId == person.Shift && entry.Day!.Date == date)
            .Select(entry => entry.Id)
            .SingleAsync(Ct));
    }

    private static object Cell(Person of, DateOnly date) => new
    {
        user_id = of.Id,
        date = Iso(date),
        title = "Бар",
        start = "16:00",
        end = "23:00",
        note = (string?)null,
        role = "bar",
    };

    /// <summary>A draft on the board, on a day of its own.</summary>
    private static async Task<(int Id, DateOnly Date)> DraftAsync(Scene scene, Person of)
    {
        var date = Fresh();

        var made = await Read(await scene.Owner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{scene.Team}/planner/assignments", Cell(of, date)));

        return (made.GetProperty("id").GetInt32(), date);
    }

    /// <summary>A shift asked of somebody and waiting for their answer.</summary>
    private static async Task<int> AskedAsync(Scene scene, Person of)
    {
        var (id, date) = await DraftAsync(scene, of);

        await Read(await scene.Owner.Client.PostAsync(
            $"/shifter/v1/teams/{scene.Team}/planner/publish?from={Iso(date)}&to={Iso(date)}", null));

        return id;
    }

    /// <summary>A day off asked for, and which request that was.</summary>
    private static async Task<int> LeaveAsync(Scene scene, Person of)
    {
        var date = Iso(Fresh());

        return (await Read(await of.Client.PostAsJsonAsync(
                $"/shifter/v1/teams/{scene.Team}/planner/leave",
                new { from = date, to = date, reason = (string?)null })))
            .EnumerateArray()
            .Single(row => row.GetProperty("from").GetString() == date)
            .GetProperty("id").GetInt32();
    }

    /// <summary>An offer to take a shift its owner asked to have covered.</summary>
    private async Task<int> OfferAsync(Scene scene, Person owner, Person claimant)
        => (await Read(await claimant.Client.PostAsJsonAsync(
                $"/shifter/v1/teams/{scene.Team}/cover/{await PlaceAsync(owner, needsCover: true)}", new { })))
            .GetProperty("offer_id").GetInt32();

    /// <summary>A swap offered and not yet answered.</summary>
    private async Task<int> SwapAsync(Scene scene, Person from, Person to)
        => (await Read(await from.Client.PostAsJsonAsync($"/shifter/v1/teams/{scene.Team}/swaps", new
        {
            my_day_shift_id = await PlaceAsync(from),
            their_day_shift_id = await PlaceAsync(to),
            note = (string?)null,
        }))).GetProperty("id").GetInt32();

    /// <summary>Somebody new at the door of the team, which lets people in by hand for as long as the table runs, and which request is theirs.</summary>
    private async Task<int> KnockAsync(Scene scene)
    {
        var team = $"/shifter/v1/teams/{scene.Team}";

        await Read(await scene.Owner.Client.PutAsJsonAsync($"{team}/approval", new { required = true }));

        // Read afresh: another row may have issued a new code since the scene was built.
        var code = (await Read(await scene.Owner.Client.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == scene.Team)
            .GetProperty("invite_code").GetString();

        var (newcomer, _) = await api.SignInAsync("roleknock");
        var name = $"Гість {Guid.NewGuid():N}"[..20];

        Assert.Equal(HttpStatusCode.Accepted, (await newcomer.PostAsJsonAsync(
            "/shifter/v1/teams/join", new { invite_code = code, display_name = name })).StatusCode);

        return (await Read(await scene.Owner.Client.GetAsync($"{team}/requests")))
            .EnumerateArray()
            .Single(row => row.GetProperty("display_name").GetString() == name)
            .GetProperty("id").GetInt32();
    }

    /// <summary>Somebody new let into the team for one row to act on, a manager where the row needs one.</summary>
    private async Task<Person> RecruitAsync(Scene scene, bool manager = false)
    {
        var recruit = await PersonAsync("rolerecruit");
        var team = $"/shifter/v1/teams/{scene.Team}";

        // Read afresh: a row before this one may have issued a new code, and
        // may have left the door asking for a yes.
        var code = (await Read(await scene.Owner.Client.GetAsync("/shifter/v1/teams")))
            .EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == scene.Team)
            .GetProperty("invite_code").GetString();

        var name = $"Новий {Guid.NewGuid():N}"[..20];
        var joined = await recruit.Client.PostAsJsonAsync(
            "/shifter/v1/teams/join", new { invite_code = code, display_name = name });

        if (joined.StatusCode == HttpStatusCode.Accepted)
        {
            var request = (await Read(await scene.Owner.Client.GetAsync($"{team}/requests")))
                .EnumerateArray()
                .Single(row => row.GetProperty("display_name").GetString() == name)
                .GetProperty("id").GetInt32();

            await Read(await scene.Owner.Client.PostAsync($"{team}/requests/{request}/approve", null));
        }
        else
        {
            await Read(joined);
        }

        if (manager) await GrantAsync(scene.Owner, scene.Team, recruit, manager: true);

        return recruit;
    }

    /// <summary>A day off asked for by somebody and approved by somebody else who plans.</summary>
    private static async Task<int> ApprovedLeaveAsync(Scene scene, Person of)
    {
        var id = await LeaveAsync(scene, of);
        var planner = of == scene.Owner ? scene.Manager : scene.Owner;

        await Read(await planner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{scene.Team}/planner/leave/{id}/decision", new { approve = true, note = (string?)null }));

        return id;
    }

    /// <summary>A second team of the same people, for the one route that ends a membership.</summary>
    private static async Task<int> SpareTeamAsync(Scene scene)
    {
        var team = await Read(await scene.Owner.Client.PostAsJsonAsync(
            "/shifter/v1/teams", new { name = "На один раз" }));
        var id = team.GetProperty("id").GetInt32();

        await JoinAsync(scene.Manager, team, "Марта");
        await JoinAsync(scene.Member, team, "Роман");
        await GrantAsync(scene.Owner, id, scene.Manager, manager: true);

        return id;
    }

    // ==== The requests ====

    private async Task<HttpResponseMessage> SendAsync(string route, Scene scene, Role role)
    {
        var who = scene.As(role);
        var inside = role is Role.Member or Role.Manager or Role.Owner;
        var http = who.Client;
        var team = $"/shifter/v1/teams/{scene.Team}";
        var planner = $"{team}/planner";

        // "Their own" is only something a person in the team can have. For
        // anybody outside it the row is asked of a colleague's instead, and
        // the answer has to be the team's door all the same.
        var holder = inside ? who : scene.Mate;

        switch (route)
        {
            case "DELETE teams/{id}/me":
                return await http.DeleteAsync(
                    $"/shifter/v1/teams/{(inside ? await SpareTeamAsync(scene) : scene.Team)}/me");

            case "POST teams/{id}/code":
                return await http.PostAsync($"{team}/code", null);

            case "PUT teams/{id}/approval":
                return await http.PutAsJsonAsync($"{team}/approval", new { required = true });

            case "POST teams/{id}/requests/{id}/approve":
                return await http.PostAsync($"{team}/requests/{await KnockAsync(scene)}/approve", null);

            case "DELETE teams/{id}/requests/{id}":
                return await http.DeleteAsync($"{team}/requests/{await KnockAsync(scene)}");

            case "PATCH teams/{id}/me":
                return await http.PatchAsJsonAsync($"{team}/me", new { colour = "#1F3A5F" });

            case "PUT teams/{id}/me/location":
                return await http.PutAsJsonAsync($"{team}/me/location", new { location_id = (int?)null });

            case "PUT teams/{id}":
                // The same name again: the answer is who may, and the scene keeps its name.
                return await http.PutAsJsonAsync($"{team}", new { name = "Смена" });

            case "DELETE teams/{id}":
                return await http.DeleteAsync(
                    $"/shifter/v1/teams/{(inside ? await SpareTeamAsync(scene) : scene.Team)}");

            case "POST teams/{id}/owner":
                return await http.PostAsJsonAsync(
                    $"/shifter/v1/teams/{(inside ? await SpareTeamAsync(scene) : scene.Team)}/owner",
                    new { user_id = scene.Member.Id });

            case "DELETE teams/{id}/members/{id}, an ordinary member":
                return await http.DeleteAsync($"{team}/members/{(await RecruitAsync(scene)).Id}");

            case "DELETE teams/{id}/members/{id}, a manager":
                return await http.DeleteAsync($"{team}/members/{(await RecruitAsync(scene, manager: true)).Id}");

            case "DELETE teams/{id}/members/{id}, the owner":
                return await http.DeleteAsync($"{team}/members/{scene.Owner.Id}");

            case "PUT teams/shifts/{id}/visibility, of a colleague's shift":
                return await http.PutAsJsonAsync(
                    $"/shifter/v1/teams/shifts/{await PlaceAsync(scene.Mate)}/visibility", new { visible = false });

            case "POST teams/{id}/cover/{shift}":
                return await http.PostAsJsonAsync(
                    $"{team}/cover/{await PlaceAsync(scene.Mate, needsCover: true)}", new { });

            case "DELETE teams/{id}/cover/offers/{id}, a colleague's offer":
                return await http.DeleteAsync(
                    $"{team}/cover/offers/{await OfferAsync(scene, scene.Mate, scene.Peer)}");

            case "DELETE teams/{id}/cover/offers/{id}, their own offer":
                return await http.DeleteAsync(
                    $"{team}/cover/offers/{await OfferAsync(scene, scene.Peer, holder)}");

            case "POST teams/{id}/cover/offers/{id}/accept, for a colleague's shift":
                return await http.PostAsJsonAsync(
                    $"{team}/cover/offers/{await OfferAsync(scene, scene.Mate, scene.Peer)}/accept", new { });

            case "POST teams/{id}/cover/offers/{id}/accept, for their own shift":
                return await http.PostAsJsonAsync(
                    $"{team}/cover/offers/{await OfferAsync(scene, holder, scene.Peer)}/accept", new { });

            case "POST planner/assignments":
                return await http.PostAsJsonAsync($"{planner}/assignments", Cell(scene.Mate, Fresh()));

            case "PUT planner/assignments/{id}":
            {
                var (id, date) = await DraftAsync(scene, scene.Mate);

                return await http.PutAsJsonAsync($"{planner}/assignments/{id}", Cell(scene.Peer, date));
            }

            case "DELETE planner/assignments/{id}":
                return await http.DeleteAsync($"{planner}/assignments/{(await DraftAsync(scene, scene.Mate)).Id}");

            case "POST planner/publish":
            {
                var date = Iso((await DraftAsync(scene, scene.Mate)).Date);

                return await http.PostAsync($"{planner}/publish?from={date}&to={date}", null);
            }

            case "POST planner/fill":
                return await http.PostAsJsonAsync($"{planner}/fill", new
                {
                    date = Iso(Fresh()),
                    title = "Зал",
                    start = "12:00",
                    end = "20:00",
                    role = "floor",
                    count = 1,
                });

            case "POST planner/copy-week":
                // A week with nothing before it: the answer is who may ask,
                // and nothing is copied on top of what another row planned.
                return await http.PostAsync($"{planner}/copy-week?week_start=2040-01-02", null);

            case "POST planner/leave/{id}/decision, on a colleague's request":
                return await http.PostAsJsonAsync(
                    $"{planner}/leave/{await LeaveAsync(scene, scene.Mate)}/decision",
                    new { approve = true, note = (string?)null });

            case "POST planner/leave/{id}/decision, on their own request":
                return await http.PostAsJsonAsync(
                    $"{planner}/leave/{await LeaveAsync(scene, holder)}/decision",
                    new { approve = true, note = (string?)null });

            case "DELETE planner/leave/{id}, a colleague's request":
                return await http.DeleteAsync($"{planner}/leave/{await LeaveAsync(scene, scene.Mate)}");

            case "POST planner/leave/{id}/revoke, a colleague's approved request":
                return await http.PostAsJsonAsync(
                    $"{planner}/leave/{await ApprovedLeaveAsync(scene, scene.Mate)}/revoke",
                    new { note = "инвентаризация" });

            case "POST planner/leave/{id}/revoke, their own approved request":
                return await http.PostAsJsonAsync(
                    $"{planner}/leave/{await ApprovedLeaveAsync(scene, holder)}/revoke",
                    new { note = "инвентаризация" });

            case "DELETE planner/leave/{id}, their own request":
                return await http.DeleteAsync($"{planner}/leave/{await LeaveAsync(scene, holder)}");

            case "PUT planner/members/{id}/manager":
            {
                var answer = await http.PutAsJsonAsync(
                    $"{planner}/members/{scene.Mate.Id}/manager", new { is_manager = true });

                // Put back, so the colleague is an ordinary member for the next row too.
                if (answer.IsSuccessStatusCode) await GrantAsync(scene.Owner, scene.Team, scene.Mate, manager: false);

                return answer;
            }

            case "POST planner/availability":
                return await http.PostAsJsonAsync(
                    $"{planner}/availability", new { date = Iso(Fresh()), reason = "поезд" });

            case "POST planner/pool":
                return await http.PostAsJsonAsync($"{planner}/pool", new { date = Iso(Fresh()), amount = 1000m });

            case "POST planner/handover":
                return await http.PostAsJsonAsync(
                    $"{planner}/handover", new { date = Iso(Fresh()), text = "Кеги поменяли." });

            case "POST planner/handover/stops":
                return await http.PostAsJsonAsync(
                    $"{planner}/handover/stops", new { kind = "stop", name = $"Лайм {Guid.NewGuid():N}" });

            case "DELETE planner/handover/stops/{id}":
            {
                var name = $"Мята {Guid.NewGuid():N}";

                var stop = (await Read(await scene.Owner.Client.PostAsJsonAsync(
                        $"{planner}/handover/stops", new { kind = "stop", name })))
                    .EnumerateArray()
                    .Single(item => item.GetProperty("name").GetString() == name)
                    .GetProperty("id").GetInt32();

                return await http.DeleteAsync($"{planner}/handover/stops/{stop}");
            }

            case "POST planner/leave":
            {
                var date = Iso(Fresh());

                return await http.PostAsJsonAsync(
                    $"{planner}/leave", new { from = date, to = date, reason = (string?)null });
            }

            case "POST planner/assignments/{id}/accept, a shift asked of a colleague":
                return await http.PostAsJsonAsync(
                    $"{planner}/assignments/{await AskedAsync(scene, scene.Mate)}/accept",
                    new { template_id = who.Shift });

            case "POST planner/assignments/{id}/accept, a shift asked of them":
                return await http.PostAsJsonAsync(
                    $"{planner}/assignments/{await AskedAsync(scene, holder)}/accept",
                    new { template_id = who.Shift });

            case "POST planner/assignments/{id}/decline, a shift asked of a colleague":
                return await http.PostAsync(
                    $"{planner}/assignments/{await AskedAsync(scene, scene.Mate)}/decline", null);

            case "POST planner/assignments/{id}/decline, a shift asked of them":
                return await http.PostAsync(
                    $"{planner}/assignments/{await AskedAsync(scene, holder)}/decline", null);

            case "POST swaps":
                return await http.PostAsJsonAsync($"{team}/swaps", new
                {
                    my_day_shift_id = await PlaceAsync(who),
                    their_day_shift_id = await PlaceAsync(scene.Mate),
                    note = (string?)null,
                });

            case "POST swaps/{id}/accept, a swap between two colleagues":
                return await http.PostAsJsonAsync(
                    $"{team}/swaps/{await SwapAsync(scene, scene.Mate, scene.Peer)}/accept", new { });

            case "POST swaps/{id}/accept, a swap offered to them":
                return await http.PostAsJsonAsync(
                    $"{team}/swaps/{await SwapAsync(scene, scene.Peer, holder)}/accept", new { });

            case "POST swaps/{id}/withdraw, a swap between two colleagues":
                return await http.PostAsJsonAsync(
                    $"{team}/swaps/{await SwapAsync(scene, scene.Mate, scene.Peer)}/withdraw", new { });

            case "POST swaps/{id}/withdraw, their own swap":
                return await http.PostAsJsonAsync(
                    $"{team}/swaps/{await SwapAsync(scene, holder, scene.Peer)}/withdraw", new { });

            default:
                throw new ArgumentException($"No request is written for «{route}».", nameof(route));
        }
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task A_route_that_changes_something_answers_each_role_as_the_table_says(
        string route, Role role, int expected)
    {
        var scene = await SceneAsync();

        var answer = await SendAsync(route, scene, role);

        Assert.True(
            expected == (int)answer.StatusCode,
            $"{route} as {role}: expected {expected}, got {(int)answer.StatusCode} "
            + await answer.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public void The_table_names_every_route_of_the_three_controllers_that_changes_something()
    {
        // Read off the controllers themselves, so a route added to one of
        // them without a row above fails here instead of going unasked. A
        // team's routes are served by several controllers, a resource each:
        // every controller under the team's path is in, whatever it is named.
        var written = typeof(Program).Assembly.GetTypes()
            .Where(type => typeof(Microsoft.AspNetCore.Mvc.ControllerBase).IsAssignableFrom(type)
                && type.GetCustomAttributes(inherit: true)
                    .OfType<Microsoft.AspNetCore.Mvc.RouteAttribute>()
                    .Any(route => route.Template.StartsWith("shifter/v1/teams", StringComparison.Ordinal)))
            .SelectMany(type => type.GetMethods()
                .SelectMany(method => method.GetCustomAttributes(inherit: true)
                    .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>()
                    .Where(verb => !verb.HttpMethods.Contains("GET"))
                    .Select(verb => (Controller: type, Method: method, Verb: verb))))
            .Select(action =>
            {
                var prefix = action.Controller.GetCustomAttributes(inherit: true)
                    .OfType<Microsoft.AspNetCore.Mvc.RouteAttribute>().Single().Template;

                var own = action.Verb.Template
                    ?? action.Method.GetCustomAttributes(inherit: true)
                        .OfType<Microsoft.AspNetCore.Mvc.RouteAttribute>().SingleOrDefault()?.Template
                    ?? "";

                return $"{action.Verb.HttpMethods.Single()} {Shape($"{prefix}/{own}")}";
            })
            .Order()
            .ToArray();

        // Making a team and joining one are the two that are asked before
        // there is any role to speak of.
        var outsideTheTable = new[] { "POST teams", "POST teams/join" };

        var asked = Table
            .Select(row => row.Route.Split(',')[0])
            .Concat(outsideTheTable)
            .Select(route => $"{route.Split(' ')[0]} {Shape(route.Split(' ')[1])}")
            .Distinct()
            .Order()
            .ToArray();

        Assert.Equal(written, asked);
    }

    /// <summary>A route with the team it belongs to taken off the front and every other parameter reduced to a mark, so the two spellings of one path compare equal.</summary>
    private static string Shape(string template)
    {
        var parts = template.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();

        if (parts is ["shifter", "v1", ..]) parts.RemoveRange(0, 2);

        if (parts is ["teams", ..])
        {
            parts.RemoveAt(0);

            // The collection itself: making a team.
            if (parts.Count == 0) return "teams";

            if (parts[0].StartsWith('{')) parts.RemoveAt(0);
        }

        return string.Join('/', parts.Select(part => part.StartsWith('{') ? "*" : part));
    }

    // ==== Reading ====

    public static TheoryData<string, Role, int> Reads()
    {
        var rows = new TheoryData<string, Role, int>();

        foreach (var role in new[] { Role.Outsider, Role.Former })
        {
            rows.Add("rota?from=2034-01-01&to=2034-01-31", role, 404);
            rows.Add("swaps", role, 404);
            rows.Add("planner?from=2034-01-01&to=2034-01-31", role, 404);
            rows.Add("planner/who?date=2034-01-05", role, 404);
            rows.Add("planner/availability?from=2034-01-01&to=2034-01-31", role, 404);
            rows.Add("planner/pool?date=2034-01-05", role, 404);
            rows.Add("planner/handover?date=2034-01-05", role, 404);
            rows.Add("planner/leave", role, 404);
            rows.Add("planner/mine", role, 404);
            rows.Add("requests", role, 404);
            rows.Add("members", role, 404);
        }

        // Who is in the team is for everybody in it.
        rows.Add("members", Role.Member, 200);
        rows.Add("members", Role.Manager, 200);
        rows.Add("members", Role.Owner, 200);

        // Who is at the door is for whoever can open it.
        rows.Add("requests", Role.Member, 403);
        rows.Add("requests", Role.Manager, 200);
        rows.Add("requests", Role.Owner, 200);

        return rows;
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task Nothing_of_a_team_is_read_by_somebody_outside_it(string route, Role role, int expected)
    {
        var scene = await SceneAsync();

        var answer = await scene.As(role).Client.GetAsync($"/shifter/v1/teams/{scene.Team}/{route}");

        Assert.Equal(expected, (int)answer.StatusCode);
    }

    [Fact]
    public async Task An_ordinary_member_reads_their_own_side_of_the_board_and_none_of_the_planning()
    {
        var scene = await SceneAsync();
        var team = $"/shifter/v1/teams/{scene.Team}/planner";

        // One shift asked of them, one asked of a colleague, and one of each
        // that the planner is still only thinking about.
        var date = Fresh();

        foreach (var of in new[] { scene.Member, scene.Mate })
        {
            await Read(await scene.Owner.Client.PostAsJsonAsync($"{team}/assignments", Cell(of, date)));
        }

        await Read(await scene.Owner.Client.PostAsync($"{team}/publish?from={Iso(date)}&to={Iso(date)}", null));

        var drafted = Fresh();

        foreach (var of in new[] { scene.Member, scene.Mate })
        {
            await Read(await scene.Owner.Client.PostAsJsonAsync($"{team}/assignments", Cell(of, drafted)));
        }

        var window = $"from={Iso(date)}&to={Iso(drafted)}";
        var mine = await Read(await scene.Member.Client.GetAsync($"{team}?{window}"));
        var planned = await Read(await scene.Manager.Client.GetAsync($"{team}?{window}"));

        // Their own shift once it has been asked, and nothing else: not what
        // a colleague was asked, and not what nobody has been asked yet.
        var row = Assert.Single(mine.GetProperty("assignments").EnumerateArray());

        Assert.Equal(scene.Member.Id, row.GetProperty("user_id").GetInt32());
        Assert.Equal("published", row.GetProperty("status").GetString());
        Assert.False(mine.GetProperty("can_plan").GetBoolean());
        Assert.Empty(mine.GetProperty("coverage").EnumerateArray());

        // Whoever plans sees all four, and how the days are covered.
        Assert.Equal(4, planned.GetProperty("assignments").GetArrayLength());
        Assert.True(planned.GetProperty("can_plan").GetBoolean());
        Assert.False(planned.GetProperty("can_grant").GetBoolean());
        Assert.Equal(2, planned.GetProperty("coverage").GetArrayLength());

        // Who is free on a day is the planner's question.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await scene.Member.Client.GetAsync($"{team}/who?date={Iso(date)}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await scene.Manager.Client.GetAsync($"{team}/who?date={Iso(date)}")).StatusCode);
    }

    [Fact]
    public async Task Why_somebody_wants_time_off_is_read_by_whoever_decides_and_not_by_the_crew()
    {
        var scene = await SceneAsync();
        var team = $"/shifter/v1/teams/{scene.Team}/planner";
        var date = Iso(Fresh());

        await Read(await scene.Mate.Client.PostAsJsonAsync(
            $"{team}/leave", new { from = date, to = date, reason = "свадьба сестры" }));

        async Task<string> ListedAsync(Person reader)
            => await (await reader.Client.GetAsync($"{team}/leave")).Content.ReadAsStringAsync(Ct);

        Assert.Contains("свадьба сестры", await ListedAsync(scene.Mate));
        Assert.Contains("свадьба сестры", await ListedAsync(scene.Manager));
        Assert.Contains("свадьба сестры", await ListedAsync(scene.Owner));

        // Another member of the crew is shown neither the reason nor the request.
        Assert.DoesNotContain("свадьба сестры", await ListedAsync(scene.Member));
        Assert.DoesNotContain(date, await ListedAsync(scene.Member));
    }

    [Fact]
    public async Task A_day_somebody_blocked_reaches_the_crew_with_the_reason_they_gave_whatever_they_keep_private()
    {
        var scene = await SceneAsync();
        var team = $"/shifter/v1/teams/{scene.Team}";
        var date = Fresh();

        // Hiding shifts from the crew is about where somebody works. A day
        // they blocked is something they told the crew themselves, reason and all.
        await Read(await scene.Peer.Client.PatchAsJsonAsync($"{team}/me", new { private_by_default = true }));
        await Read(await scene.Peer.Client.PostAsJsonAsync(
            $"{team}/planner/availability", new { date = Iso(date), reason = "экзамен" }));

        try
        {
            foreach (var reader in new[] { scene.Member, scene.Manager, scene.Owner })
            {
                var blocks = await Read(await reader.Client.GetAsync(
                    $"{team}/planner/availability?from={Iso(date)}&to={Iso(date)}"));
                var block = Assert.Single(blocks.EnumerateArray());

                Assert.Equal(scene.Peer.Id, block.GetProperty("user_id").GetInt32());
                Assert.Equal("экзамен", block.GetProperty("reason").GetString());
                Assert.False(block.GetProperty("mine").GetBoolean());
            }

            // In the planner's own panel it is the same day and the same words.
            var who = await Read(await scene.Manager.Client.GetAsync(
                $"{team}/planner/who?date={Iso(date)}"));
            var away = Assert.Single(who.GetProperty("away").EnumerateArray());

            Assert.Equal("Петро", away.GetProperty("name").GetString());
            Assert.Equal("экзамен", away.GetProperty("detail").GetString());
        }
        finally
        {
            await Read(await scene.Peer.Client.PatchAsJsonAsync($"{team}/me", new { private_by_default = false }));
        }
    }
}
