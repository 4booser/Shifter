using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Running a team: who is in it and who runs it, which of somebody's places it is, how time off is answered, and what is left of a shift that changed hands or left the calendar.</summary>
[Collection("api")]
public sealed class TeamManagementOverHttpTests(Api api)
{
    // A stretch of the calendar nothing else in the run comes near, and every
    // test a fortnight from the next.
    private static readonly DateOnly Monday = new(2035, 2, 5);

    private static readonly TimeZoneInfo KyivZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    private static DateTime Noon(DateOnly date)
        => AppClock.ToUtc(date.ToDateTime(new TimeOnly(12, 0)), KyivZone);

    private sealed class Hands(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(now, DateTimeKind.Utc));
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

        /// <summary>Once, after the next push is written down, something else happens: the time a push takes to reach a phone, which is where another request lands.</summary>
        public Func<Task>? Meanwhile;

        public Func<Task>? TakeMeanwhile() => Interlocked.Exchange(ref Meanwhile, null);
    }

    /// <summary>Writes pushes down the way <see cref="Pushes"/> does, then saves the request's own context, as the real notifier does when it sweeps out dead devices.</summary>
    private sealed class SavingPushes(Pushes pushes, ShifterDbContext db) : IPushNotifier
    {
        public async Task NotifyAsync(
            int userId,
            Func<string, (string Title, string Body)> text,
            string url,
            CancellationToken ct,
            string? category = null)
        {
            await pushes.NotifyAsync(userId, text, url, ct, category);

            if (pushes.TakeMeanwhile() is { } meanwhile) await meanwhile();

            await db.SaveChangesAsync(ct);
        }
    }

    private (WebApplicationFactory<Program> Host, Pushes Pushes) HostOn(DateOnly today, Breaker? breaker = null)
        => HostAt(Noon(today), breaker);

    /// <summary>The application at an instant the test names, with the pushes it would have sent kept instead.</summary>
    private (WebApplicationFactory<Program> Host, Pushes Pushes) HostAt(DateTime utc, Breaker? breaker = null, bool saving = false)
    {
        var pushes = new Pushes();

        void Arrange(IServiceCollection services)
        {
            services.AddSingleton(new AppClock(time: new Hands(utc)));

            if (saving)
                services.AddScoped<IPushNotifier>(provider => new SavingPushes(pushes, provider.GetRequiredService<ShifterDbContext>()));
            else
                services.AddSingleton<IPushNotifier>(pushes);
        }

        return (
            breaker is null
                ? api.WithWebHostBuilder(builder => builder.ConfigureTestServices(Arrange))
                : breaker.On(api, Arrange),
            pushes);
    }

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<(HttpStatusCode Status, string? Code)> RefusalAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.False(response.IsSuccessStatusCode, $"Went through: {body}");

        var code = JsonDocument.Parse(body).RootElement.TryGetProperty("code", out var named)
            && named.ValueKind == JsonValueKind.String
                ? named.GetString()
                : null;

        return (response.StatusCode, code);
    }

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ==== People ====

    private sealed record Person(HttpClient Client, int Id, int Shift);

    private async Task<Person> PersonAsync(string who, WebApplicationFactory<Program> host, int? place = null, bool pool = false)
    {
        var (client, login) = await api.SignInAsync(who, host);

        var id = await WithDbAsync(db => db.Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct));

        return new Person(client, id, await TemplateAsync(client, place, pool));
    }

    private static async Task<int> TemplateAsync(
        HttpClient client, int? place, bool pool = false, string name = "Вечер",
        string start = "11:00", string end = "19:00", decimal share = 50m)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name,
            symbol = (string?)null,
            location_id = place,
            start_time = start,
            end_time = end,
            salary_period = "hour",
            salary_amount = 100m,
            break_minutes = 0,
            auto_clock = false,
            tip_source = pool ? "pool" : null,
            tip_pool_percent = pool ? share : (decimal?)null,
        }))).GetProperty("id").GetInt32();

    private static async Task<int> PlaceOfWorkAsync(HttpClient client, string name)
        => (await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
        {
            name,
            address = (string?)null,
            colour = "#1F3A5F",
            pay_period = "monthly",
            pay_day = 10,
            pay_anchor = (DateOnly?)null,
            overtime_weekly_hours = 60d,
            overtime_multiplier = 1.5m,
            night_multiplier = 1m,
            night_from = "22:00",
            night_to = "06:00",
            public_holiday_multiplier = 1m,
            holiday_country = "",
            tip_out_of_tips_percent = 0m,
            tip_out_of_sales_percent = 0m,
            meal_deduction = 0m,
            tax_percent = 0m,
            tax_tips = false,
            holiday_percent = 0m,
            currency = (string?)null,
            city = (string?)null,
        }))).GetProperty("id").GetInt32();

    private static async Task<JsonElement> TeamAsync(Person owner, string name = "Бар")
        => await Read(await owner.Client.PostAsJsonAsync("/shifter/v1/teams", new { name }));

    private static async Task JoinAsync(Person person, JsonElement team, string name)
        => await Read(await person.Client.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = name,
        }));

    private static int IdOf(JsonElement team) => team.GetProperty("id").GetInt32();

    private static async Task GrantAsync(Person owner, int team, Person to)
        => await Read(await owner.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/members/{to.Id}/manager", new { is_manager = true }));

    // ==== The calendar and the board ====

    /// <summary>Puts these templates of the person's on a day and says which placements they became, in the same order.</summary>
    private async Task<int[]> PlaceAsync(Person person, DateOnly date, bool needsCover = false, params int[] templates)
    {
        if (templates.Length == 0) templates = [person.Shift];

        await SaveDayAsync(person, date, templates, needsCover);

        var placed = await WithDbAsync(db => db.DayShifts
            .Where(entry => entry.Day!.UserId == person.Id && entry.Day.Date == date)
            .Select(entry => new { entry.Id, entry.ShiftId })
            .ToArrayAsync(Ct));

        return templates.Select(template => placed.Single(entry => entry.ShiftId == template).Id).ToArray();
    }

    private static async Task SaveDayAsync(Person person, DateOnly date, int[] templates, bool needsCover = false)
        => await Read(await person.Client.PutAsJsonAsync($"/shifter/v1/days/{Iso(date)}", new
        {
            shifts = templates.Select(template => new
            {
                shift_id = template,
                worked = false,
                needs_cover = needsCover,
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
        }));

    private static async Task<int> AssignAsync(Person planner, int team, Person to, DateOnly date, string? note = null)
        => (await Read(await planner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/planner/assignments", new
        {
            user_id = to.Id,
            date = Iso(date),
            title = "Бар",
            start = "16:00",
            end = "23:00",
            note,
            role = "bar",
        }))).GetProperty("id").GetInt32();

    private static Task<HttpResponseMessage> RotaAsync(Person reader, int team, DateOnly from, DateOnly to)
        => reader.Client.GetAsync($"/shifter/v1/teams/{team}/rota?from={Iso(from)}&to={Iso(to)}");

    private static async Task<JsonElement> MembersAsync(Person reader, int team)
        => await Read(await reader.Client.GetAsync($"/shifter/v1/teams/{team}/members"));

    // ==== Who is in a team ====

    [Fact]
    public async Task The_owner_takes_somebody_out_and_they_are_out_of_everything_with_the_old_code_no_use_to_them()
    {
        var today = Monday;
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var owner = await PersonAsync("outowner", host);
        var gone = await PersonAsync("outgone", host);
        var mate = await PersonAsync("outmate", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(gone, team, "Гнат");
        await JoinAsync(mate, team, "Мирон");

        var past = await AssignAsync(owner, id, gone, today.AddDays(-3));
        await AssignAsync(owner, id, gone, today.AddDays(3));

        var left = await Read(await owner.Client.DeleteAsync($"/shifter/v1/teams/{id}/members/{gone.Id}"));

        Assert.DoesNotContain(
            gone.Id,
            left.EnumerateArray().Select(row => row.GetProperty("user_id").GetInt32()));

        // Nothing of the team opens for them any more.
        Assert.Equal(HttpStatusCode.NotFound, (await RotaAsync(gone, id, today, today.AddDays(7))).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await gone.Client.GetAsync($"/shifter/v1/teams/{id}/planner?from={Iso(today)}&to={Iso(today)}")).StatusCode);

        // What was ahead of them on the board went with them; what was
        // behind them stays, with their name on it.
        var board = await Read(await owner.Client.GetAsync(
            $"/shifter/v1/teams/{id}/planner?from={Iso(today.AddDays(-7))}&to={Iso(today.AddDays(7))}"));
        var row = Assert.Single(board.GetProperty("assignments").EnumerateArray());

        Assert.Equal(past, row.GetProperty("id").GetInt32());
        Assert.Equal("Гнат", row.GetProperty("user_name").GetString());

        // The code they came in by no longer opens the door.
        var code = team.GetProperty("invite_code").GetString();
        var renewed = (await Read(await owner.Client.GetAsync("/shifter/v1/teams")))
            .EnumerateArray().Single(entry => IdOf(entry) == id).GetProperty("invite_code").GetString();

        Assert.NotEqual(code, renewed);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await gone.Client.PostAsJsonAsync("/shifter/v1/teams/join", new { invite_code = code, display_name = "Гнат" }))
                .StatusCode);

        Assert.Contains("Вас исключили из команды", pushes.To(gone.Id));
    }

    [Fact]
    public async Task A_manager_takes_out_an_ordinary_member_and_nobody_else()
    {
        var (host, _) = HostOn(Monday.AddDays(14));

        await using var _ = host;

        var owner = await PersonAsync("mgrowner", host);
        var manager = await PersonAsync("mgrmanager", host);
        var second = await PersonAsync("mgrsecond", host);
        var member = await PersonAsync("mgrmember", host);
        var plain = await PersonAsync("mgrplain", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        foreach (var (person, name) in new[] { (manager, "Марта"), (second, "Сава"), (member, "Роман"), (plain, "Тарас") })
            await JoinAsync(person, team, name);

        await GrantAsync(owner, id, manager);
        await GrantAsync(owner, id, second);

        Task<HttpResponseMessage> Remove(Person by, Person whom)
            => by.Client.DeleteAsync($"/shifter/v1/teams/{id}/members/{whom.Id}");

        // What the list offers each of them is what the server lets them do.
        var seen = (await MembersAsync(manager, id)).EnumerateArray()
            .ToDictionary(row => row.GetProperty("user_id").GetInt32(), row => row.GetProperty("can_remove").GetBoolean());

        Assert.False(seen[owner.Id]);
        Assert.False(seen[second.Id]);
        Assert.False(seen[manager.Id]);
        Assert.True(seen[member.Id]);

        Assert.Equal(HttpStatusCode.Forbidden, (await Remove(manager, owner)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Remove(manager, second)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Remove(member, plain)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Remove(owner, owner)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Remove(manager, member)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Remove(owner, second)).StatusCode);
    }

    [Fact]
    public async Task The_owner_hands_the_team_on_and_leaves_and_the_team_and_its_board_stay()
    {
        var today = Monday.AddDays(28);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var owner = await PersonAsync("handowner", host);
        var heir = await PersonAsync("handheir", host);
        var mate = await PersonAsync("handmate", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(heir, team, "Леся");
        await JoinAsync(mate, team, "Устим");

        var planned = await AssignAsync(owner, id, mate, today.AddDays(2));

        await Read(await owner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{id}/planner/pool", new { date = Iso(today), amount = 900m }));

        var handed = await Read(await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/owner", new { user_id = heir.Id }));

        Assert.False(handed.GetProperty("is_owner").GetBoolean());
        Assert.Contains("Команда теперь ваша", pushes.To(heir.Id));

        // The person who handed it on is one of the crew now: no code, no board.
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await owner.Client.PostAsync($"/shifter/v1/teams/{id}/code", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode);

        var mine = (await Read(await heir.Client.GetAsync("/shifter/v1/teams"))).EnumerateArray().Single(row => IdOf(row) == id);

        Assert.True(mine.GetProperty("is_owner").GetBoolean());
        Assert.Equal(2, mine.GetProperty("member_count").GetInt32());

        var board = await Read(await heir.Client.GetAsync(
            $"/shifter/v1/teams/{id}/planner?from={Iso(today)}&to={Iso(today.AddDays(7))}"));

        Assert.Equal(planned, Assert.Single(board.GetProperty("assignments").EnumerateArray()).GetProperty("id").GetInt32());

        var pool = await Read(await mate.Client.GetAsync($"/shifter/v1/teams/{id}/planner/pool?date={Iso(today)}"));

        Assert.Equal(900m, pool.GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task The_owner_leaving_without_handing_on_passes_the_team_to_a_manager_and_the_last_one_out_takes_it()
    {
        var today = Monday.AddDays(42);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var owner = await PersonAsync("heirowner", host);
        var senior = await PersonAsync("heirsenior", host);
        var manager = await PersonAsync("heirmanager", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        // The one who came first is not a manager; the one who came second is.
        await JoinAsync(senior, team, "Ольга");
        await JoinAsync(manager, team, "Ніна");
        await GrantAsync(owner, id, manager);

        var planned = await AssignAsync(owner, id, senior, today.AddDays(3));

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode);

        // The same heir closing the account would have found: a manager first.
        Assert.Equal(manager.Id, await WithDbAsync(db => db.Teams.Where(row => row.Id == id).Select(row => row.OwnerUserId).SingleAsync(Ct)));
        Assert.Contains("Команда теперь ваша", pushes.To(manager.Id));
        Assert.True(await WithDbAsync(db => db.PlannedAssignments.AnyAsync(row => row.Id == planned, Ct)));

        // The new owner can run it: the code is theirs to see and change.
        var theirs = (await Read(await manager.Client.GetAsync("/shifter/v1/teams"))).EnumerateArray().Single(row => IdOf(row) == id);

        Assert.True(theirs.GetProperty("is_owner").GetBoolean());
        Assert.False(string.IsNullOrEmpty(theirs.GetProperty("invite_code").GetString()));

        // Down to one, and that one leaving takes the team along.
        await Read(await manager.Client.DeleteAsync($"/shifter/v1/teams/{id}/members/{senior.Id}"));
        Assert.Equal(HttpStatusCode.NoContent, (await manager.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode);
        Assert.False(await WithDbAsync(db => db.Teams.AnyAsync(row => row.Id == id, Ct)));
    }

    [Fact]
    public async Task The_owner_leaving_a_team_with_no_manager_passes_it_to_whoever_has_been_in_it_longest()
    {
        var today = Monday.AddDays(49);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var owner = await PersonAsync("eldestowner", host);
        var first = await PersonAsync("eldestfirst", host);
        var second = await PersonAsync("eldestsecond", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(first, team, "Ольга");
        await JoinAsync(second, team, "Ніна");

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode);

        Assert.Equal(first.Id, await WithDbAsync(db => db.Teams.Where(row => row.Id == id).Select(row => row.OwnerUserId).SingleAsync(Ct)));
        Assert.Contains("Команда теперь ваша", pushes.To(first.Id));
        Assert.DoesNotContain("Команда теперь ваша", pushes.To(second.Id));

        // Owning it, they plan it as well.
        var people = (await MembersAsync(first, id)).EnumerateArray().ToArray();

        Assert.Equal(2, people.Length);
        Assert.True(people.Single(row => row.GetProperty("user_id").GetInt32() == first.Id).GetProperty("is_manager").GetBoolean());
    }

    [Fact]
    public async Task The_heir_leaving_while_the_owner_leaves_does_not_take_the_new_owner_out_of_the_team()
    {
        var today = Monday.AddDays(210);
        var breaker = new Breaker();
        var (host, _) = HostOn(today, breaker);

        await using var _ = host;

        var owner = await PersonAsync("raceowner", host);
        var heir = await PersonAsync("raceheir", host);
        var mate = await PersonAsync("racemate", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(heir, team, "Леся");
        await JoinAsync(mate, team, "Устим");
        await GrantAsync(owner, id, heir);

        // The heir's leaving has read the team, with somebody else owning it,
        // and is on its way to the write when the owner leaves and hands the
        // team to them.
        breaker.Before("\"DeviceTokens\"", async () =>
            Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")).StatusCode));

        Assert.Equal(
            (HttpStatusCode.Conflict, "team.changed"),
            await RefusalAsync(await heir.Client.DeleteAsync($"/shifter/v1/teams/{id}/me")));

        // The team is theirs, and they are in it to run it.
        Assert.Equal(heir.Id, await WithDbAsync(db => db.Teams.Where(row => row.Id == id).Select(row => row.OwnerUserId).SingleAsync(Ct)));

        var people = (await MembersAsync(heir, id)).EnumerateArray().Select(row => row.GetProperty("user_id").GetInt32()).Order().ToArray();

        Assert.Equal(new[] { heir.Id, mate.Id }.Order().ToArray(), people);
    }

    [Fact]
    public async Task Two_hand_overs_started_together_land_once_and_the_second_is_told_the_team_changed()
    {
        var today = Monday.AddDays(224);
        var breaker = new Breaker();
        var (host, pushes) = HostOn(today, breaker);

        await using var _ = host;

        var owner = await PersonAsync("twiceowner", host);
        var first = await PersonAsync("twicefirst", host);
        var second = await PersonAsync("twicesecond", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(first, team, "Ольга");
        await JoinAsync(second, team, "Ніна");

        var url = $"/shifter/v1/teams/{id}/owner";

        // Both read the caller as the owner; the other lands in between.
        breaker.Before("UPDATE \"Teams\"", async () =>
            await Read(await owner.Client.PostAsJsonAsync(url, new { user_id = second.Id })));

        Assert.Equal(
            (HttpStatusCode.Conflict, "team.changed"),
            await RefusalAsync(await owner.Client.PostAsJsonAsync(url, new { user_id = first.Id })));

        Assert.Equal(second.Id, await WithDbAsync(db => db.Teams.Where(row => row.Id == id).Select(row => row.OwnerUserId).SingleAsync(Ct)));
        Assert.Contains("Команда теперь ваша", pushes.To(second.Id));
        Assert.DoesNotContain("Команда теперь ваша", pushes.To(first.Id));

        var managers = (await MembersAsync(second, id)).EnumerateArray()
            .Where(row => row.GetProperty("is_manager").GetBoolean())
            .Select(row => row.GetProperty("user_id").GetInt32())
            .ToArray();

        Assert.Equal([second.Id], managers);
    }

    [Fact]
    public async Task A_hand_over_does_not_put_the_team_back_once_the_new_owner_has_handed_it_on()
    {
        var today = Monday.AddDays(252);
        var (host, pushes) = HostAt(Noon(today), saving: true);

        await using var _ = host;

        var owner = await PersonAsync("onwardowner", host);
        var heir = await PersonAsync("onwardheir", host);
        var next = await PersonAsync("onwardnext", host);

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(heir, team, "Леся");
        await JoinAsync(next, team, "Устим");

        var url = $"/shifter/v1/teams/{id}/owner";

        // The new owner hands it on while the push telling them it is theirs
        // is still on its way.
        pushes.Meanwhile = async () => await Read(await heir.Client.PostAsJsonAsync(url, new { user_id = next.Id }));

        var handed = await Read(await owner.Client.PostAsJsonAsync(url, new { user_id = heir.Id }));

        Assert.False(handed.GetProperty("is_owner").GetBoolean());
        Assert.Equal(next.Id, await WithDbAsync(db => db.Teams.Where(row => row.Id == id).Select(row => row.OwnerUserId).SingleAsync(Ct)));
    }

    [Fact]
    public async Task The_owner_renames_the_team_and_everybody_sees_the_new_name()
    {
        var (host, _) = HostOn(Monday.AddDays(56));

        await using var _ = host;

        var owner = await PersonAsync("nameowner", host);
        var member = await PersonAsync("namemember", host);

        var team = await TeamAsync(owner, "Бар");
        var id = IdOf(team);

        await JoinAsync(member, team, "Ліна");

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await member.Client.PutAsJsonAsync($"/shifter/v1/teams/{id}", new { name = "Мій бар" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await owner.Client.PutAsJsonAsync($"/shifter/v1/teams/{id}", new { name = "   " })).StatusCode);

        var renamed = await Read(await owner.Client.PutAsJsonAsync($"/shifter/v1/teams/{id}", new { name = "  Бар на розі  " }));

        Assert.Equal("Бар на розі", renamed.GetProperty("name").GetString());
        Assert.Equal(
            "Бар на розі",
            (await Read(await member.Client.GetAsync("/shifter/v1/teams"))).EnumerateArray().Single(row => IdOf(row) == id)
                .GetProperty("name").GetString());
    }

    // ==== Which of somebody's places a team is ====

    [Fact]
    public async Task Somebody_in_two_teams_bound_to_two_places_shows_each_only_the_shifts_there()
    {
        var day = Monday.AddDays(70);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var both = await PersonAsync("twoplaces", host);
        var barOwner = await PersonAsync("barowner", host);
        var cafeOwner = await PersonAsync("cafeowner", host);

        var bar = await PlaceOfWorkAsync(both.Client, "Бар");
        var cafe = await PlaceOfWorkAsync(both.Client, "Кав'ярня");
        var atBar = await TemplateAsync(both.Client, bar, pool: true, name: "Бар", start: "14:00", end: "22:00", share: 50m);
        var atCafe = await TemplateAsync(both.Client, cafe, pool: true, name: "Кава", start: "07:00", end: "11:00", share: 80m);

        var barTeam = await TeamAsync(barOwner, "Бар");
        var cafeTeam = await TeamAsync(cafeOwner, "Кав'ярня");

        await JoinAsync(both, barTeam, "Оля");
        await JoinAsync(both, cafeTeam, "Оля");

        foreach (var team in new[] { barTeam, cafeTeam })
        {
            await Read(await both.Client.PatchAsJsonAsync(
                $"/shifter/v1/teams/{IdOf(team)}/me", new { share_earnings = true }));
        }

        // A morning at the café and an evening at the bar, both pooled.
        await PlaceAsync(both, day, false, atCafe, atBar);

        async Task<string[]> SeenAsync(Person reader, JsonElement team)
            => (await Read(await RotaAsync(reader, IdOf(team), day, day)))
                .GetProperty("entries").EnumerateArray()
                .Select(entry => entry.GetProperty("shift_name").GetString()!)
                .Order()
                .ToArray();

        // Unbound, every shift of theirs reaches both teams, as before, and
        // the bar's pool pays them the café's larger share.
        Assert.Equal(new[] { "Бар", "Кава" }, await SeenAsync(barOwner, barTeam));

        await Read(await barOwner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{IdOf(barTeam)}/planner/pool", new { date = Iso(day), amount = 1000m }));

        async Task<decimal> ShareAsync()
            => Assert.Single((await Read(await barOwner.Client.GetAsync(
                    $"/shifter/v1/teams/{IdOf(barTeam)}/planner/pool?date={Iso(day)}")))
                .GetProperty("shares").EnumerateArray()).GetProperty("amount").GetDecimal();

        Assert.Equal(800m, await ShareAsync());

        // Somebody else's place is no place of theirs to bind to.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await barOwner.Client.PutAsJsonAsync(
                $"/shifter/v1/teams/{IdOf(barTeam)}/me/location", new { location_id = bar })).StatusCode);

        var bound = await Read(await both.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{IdOf(barTeam)}/me/location", new { location_id = bar }));

        Assert.Equal(bar, bound.GetProperty("location_id").GetInt32());

        await Read(await both.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{IdOf(cafeTeam)}/me/location", new { location_id = cafe }));

        // Each crew sees its own place, and so does the person on its rota.
        Assert.Equal(new[] { "Бар" }, await SeenAsync(barOwner, barTeam));
        Assert.Equal(new[] { "Бар" }, await SeenAsync(both, barTeam));
        Assert.Equal(new[] { "Кава" }, await SeenAsync(cafeOwner, cafeTeam));
        Assert.Equal(new[] { "Кава" }, await SeenAsync(both, cafeTeam));

        // Hours and pay are the one shift's, not the day's.
        var rota = await Read(await RotaAsync(barOwner, IdOf(barTeam), day, day));
        var olia = rota.GetProperty("members").EnumerateArray().Single(row => row.GetProperty("display_name").GetString() == "Оля");

        Assert.Equal(8d, olia.GetProperty("hours").GetDouble());

        var self = (await Read(await RotaAsync(both, IdOf(barTeam), day, day)))
            .GetProperty("members").EnumerateArray().Single(row => row.GetProperty("is_you").GetBoolean());

        Assert.Equal(bar, self.GetProperty("location_id").GetInt32());
        Assert.Equal(800m, self.GetProperty("earned").GetDecimal());

        // The bar's pool is the bar's shift.
        Assert.Equal(500m, await ShareAsync());

        // Let go, and every shift of theirs reaches the team again.
        await Read(await both.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{IdOf(barTeam)}/me/location", new { location_id = (int?)null }));

        Assert.Equal(new[] { "Бар", "Кава" }, await SeenAsync(barOwner, barTeam));
    }

    [Fact]
    public async Task A_shift_from_a_place_the_team_is_not_cannot_be_covered_or_swapped_through_it()
    {
        var day = Monday.AddDays(84);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var owner = await PersonAsync("placeowner", host);
        var worker = await PersonAsync("placeworker", host);

        var bar = await PlaceOfWorkAsync(worker.Client, "Бар");
        var cafe = await PlaceOfWorkAsync(worker.Client, "Кав'ярня");
        var atBar = await TemplateAsync(worker.Client, bar, name: "Бар");
        var atCafe = await TemplateAsync(worker.Client, cafe, name: "Кава");

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(worker, team, "Віра");
        await Read(await worker.Client.PutAsJsonAsync($"/shifter/v1/teams/{id}/me/location", new { location_id = bar }));

        var placed = await PlaceAsync(worker, day, true, atCafe, atBar);
        var ownerShift = (await PlaceAsync(owner, day.AddDays(1)))[0];

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/cover/{placed[0]}", new { })).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/cover/{placed[1]}", new { })).StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/swaps", new
            {
                my_day_shift_id = ownerShift,
                their_day_shift_id = placed[0],
                note = (string?)null,
            })).StatusCode);

        // Nor offered through it by its own person.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await worker.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/swaps", new
            {
                my_day_shift_id = placed[0],
                their_day_shift_id = ownerShift,
                note = (string?)null,
            })).StatusCode);
    }

    [Fact]
    public async Task Binding_a_team_to_one_place_calls_off_what_was_put_up_through_it_from_the_others()
    {
        var day = Monday.AddDays(91);
        var (host, pushes) = HostOn(day);

        await using var _ = host;

        var owner = await PersonAsync("bindowner", host);
        var worker = await PersonAsync("bindworker", host);

        var bar = await PlaceOfWorkAsync(worker.Client, "Бар");
        var cafe = await PlaceOfWorkAsync(worker.Client, "Кав'ярня");
        var atBar = await TemplateAsync(worker.Client, bar, name: "Бар");
        var atCafe = await TemplateAsync(worker.Client, cafe, name: "Кава");

        var team = await TeamAsync(owner);
        var id = IdOf(team);

        await JoinAsync(worker, team, "Віра");

        // Put up while the team still saw every place.
        var placed = await PlaceAsync(worker, day.AddDays(2), true, atCafe, atBar);
        var ownerShift = (await PlaceAsync(owner, day.AddDays(3)))[0];

        var cafeSwap = await ProposeAsync(worker, id, placed[0], ownerShift);
        var cafeOffer = await OfferAsync(owner, id, placed[0]);
        var barOffer = await OfferAsync(owner, id, placed[1]);

        await Read(await worker.Client.PutAsJsonAsync($"/shifter/v1/teams/{id}/me/location", new { location_id = bar }));

        Assert.Equal(
            SwapStatus.Cancelled,
            await WithDbAsync(db => db.ShiftSwaps.Where(row => row.Id == cafeSwap).Select(row => row.Status).SingleAsync(Ct)));
        Assert.Contains("Обмен отменён", pushes.To(owner.Id));

        Assert.False(await WithDbAsync(db => db.CoverOffers.AnyAsync(row => row.Id == cafeOffer, Ct)));
        Assert.True(await WithDbAsync(db => db.CoverOffers.AnyAsync(row => row.Id == barOffer, Ct)));

        // And the café shift is not to be had through the bar any more.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{id}/cover/{placed[0]}", new { })).StatusCode);
    }

    // ==== A shift that left the calendar, or changed hands ====

    private static async Task<int> OfferAsync(Person claimant, int team, int placement)
        => (await Read(await claimant.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/cover/{placement}", new { }))).GetProperty("offer_id").GetInt32();

    private static async Task<int> ProposeAsync(Person from, int team, int mine, int theirs)
        => (await Read(await from.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps", new
        {
            my_day_shift_id = mine,
            their_day_shift_id = theirs,
            note = (string?)null,
        }))).GetProperty("id").GetInt32();

    private sealed record Trio(int Team, Person Owner, Person Asker, Person Other);

    private async Task<Trio> TrioAsync(string name, WebApplicationFactory<Program> host)
    {
        var owner = await PersonAsync($"{name}a", host);
        var asker = await PersonAsync($"{name}b", host);
        var other = await PersonAsync($"{name}c", host);

        var team = await TeamAsync(owner);

        await JoinAsync(asker, team, "Бела");
        await JoinAsync(other, team, "Цвета");

        return new Trio(IdOf(team), owner, asker, other);
    }

    [Fact]
    public async Task An_offer_to_cover_a_shift_taken_off_the_calendar_goes_with_it_and_nobody_is_told_it_is_theirs()
    {
        var day = Monday.AddDays(98);
        var (host, pushes) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("orphancover", host);

        var shift = (await PlaceAsync(owner, day.AddDays(3), needsCover: true))[0];
        var offer = await OfferAsync(asker, team, shift);

        await SaveDayAsync(owner, day.AddDays(3), []);

        Assert.False(await WithDbAsync(db => db.CoverOffers.AnyAsync(row => row.Id == offer, Ct)));

        var refused = await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/cover/offers/{offer}/accept", new { });

        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
        Assert.DoesNotContain("Смена ваша", pushes.To(asker.Id));
    }

    [Fact]
    public async Task A_swap_for_a_shift_taken_off_the_calendar_is_called_off_and_cannot_be_agreed()
    {
        var day = Monday.AddDays(112);
        var (host, pushes) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("orphanswap", host);

        var mine = (await PlaceAsync(asker, day.AddDays(4)))[0];
        var theirs = (await PlaceAsync(owner, day.AddDays(3)))[0];
        var swap = await ProposeAsync(asker, team, mine, theirs);

        // The one who offered it takes their own shift off, by the run of days this time.
        await Read(await asker.Client.PostAsJsonAsync(
            "/shifter/v1/days/bulk", new { dates = new[] { Iso(day.AddDays(4)) }, shift_id = asker.Shift, mode = "remove" }));

        Assert.False(await WithDbAsync(db => db.DayShifts.AnyAsync(entry => entry.Id == mine, Ct)));

        var (status, code) = await RefusalAsync(
            await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps/{swap}/accept", new { }));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("swap.gone", code);

        // The other side's shift is where it was, and the swap reads as off.
        Assert.True(await WithDbAsync(db => db.DayShifts.AnyAsync(entry => entry.Id == theirs, Ct)));
        Assert.Equal(
            "cancelled",
            (await Read(await owner.Client.GetAsync($"/shifter/v1/teams/{team}/swaps")))
                .EnumerateArray().Single(entry => entry.GetProperty("id").GetInt32() == swap).GetProperty("status").GetString());
        Assert.DoesNotContain("Обмен закрыт 🤝", pushes.To(owner.Id));
    }

    [Fact]
    public async Task One_shift_given_away_by_cover_cannot_then_be_swapped_and_the_other_way_round()
    {
        var day = Monday.AddDays(126);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, other) = await TrioAsync("bothways", host);

        // Cover first: the owner hands the shift to one colleague, and the
        // swap another colleague offered for it is off.
        var first = (await PlaceAsync(owner, day.AddDays(2), needsCover: true))[0];
        var offer = await OfferAsync(other, team, first);
        var swap = await ProposeAsync(asker, team, (await PlaceAsync(asker, day.AddDays(3)))[0], first);

        await Read(await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/cover/offers/{offer}/accept", new { }));

        Assert.Equal(
            SwapStatus.Cancelled,
            await WithDbAsync(db => db.ShiftSwaps.Where(row => row.Id == swap).Select(row => row.Status).SingleAsync(Ct)));
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps/{swap}/accept", new { })).StatusCode);

        // Swap first: the offers to cover either shift go with them.
        var second = (await PlaceAsync(owner, day.AddDays(5), needsCover: true))[0];
        var late = await OfferAsync(other, team, second);
        var traded = await ProposeAsync(asker, team, (await PlaceAsync(asker, day.AddDays(6)))[0], second);

        await Read(await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps/{traded}/accept", new { }));

        Assert.False(await WithDbAsync(db => db.CoverOffers.AnyAsync(row => row.Id == late, Ct)));
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/cover/offers/{late}/accept", new { })).StatusCode);
    }

    // ==== Time off ====

    private static async Task<JsonElement> LeaveListAsync(Person reader, int team)
        => await Read(await reader.Client.GetAsync($"/shifter/v1/teams/{team}/planner/leave"));

    private static async Task<int> AskLeaveAsync(Person person, int team, DateOnly from, DateOnly to)
        => (await Read(await person.Client.PostAsJsonAsync(
                $"/shifter/v1/teams/{team}/planner/leave",
                new { from = Iso(from), to = Iso(to), reason = "поездка" })))
            .EnumerateArray()
            .Where(row => row.GetProperty("from").GetString() == Iso(from))
            .Max(row => row.GetProperty("id").GetInt32());

    private static Task<HttpResponseMessage> DecideAsync(Person planner, int team, int request, bool approve, string? note = null)
        => planner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/leave/{request}/decision", new { approve, note });

    private static JsonElement Row(JsonElement list, int id)
        => list.EnumerateArray().Single(row => row.GetProperty("id").GetInt32() == id);

    [Fact]
    public async Task An_answer_to_time_off_is_given_once_and_a_refused_request_cannot_be_approved_later()
    {
        var day = Monday.AddDays(140);
        var (host, pushes) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("leaveonce", host);
        var (from, to) = (day.AddDays(20), day.AddDays(22));

        var first = await AskLeaveAsync(asker, team, from, to);

        await Read(await DecideAsync(owner, team, first, approve: false, note: "інвентаризація"));
        Assert.Contains("Отпуск не одобрили", pushes.To(asker.Id));

        // Asked again for the same days, which a refusal allows.
        var second = await AskLeaveAsync(asker, team, from, to);

        // The old refusal stays a refusal.
        var (status, code) = await RefusalAsync(await DecideAsync(owner, team, first, approve: true));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("leave.answered", code);

        await Read(await DecideAsync(owner, team, second, approve: true));
        Assert.Contains("Отпуск одобрен", pushes.To(asker.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await DecideAsync(owner, team, second, approve: false)).StatusCode);

        Assert.Equal(
            1,
            await WithDbAsync(db => db.LeaveRequests.CountAsync(
                row => row.TeamId == team && row.UserId == asker.Id && row.Status == LeaveStatus.Approved, Ct)));

        var list = await LeaveListAsync(owner, team);

        Assert.Equal("declined", Row(list, first).GetProperty("status").GetString());
        Assert.Equal("інвентаризація", Row(list, first).GetProperty("decision_note").GetString());
    }

    [Fact]
    public async Task Approved_time_off_is_taken_back_by_a_planner_with_a_reason_or_given_up_by_its_person_and_stays_on_the_list()
    {
        var day = Monday.AddDays(154);
        var (host, pushes) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, other) = await TrioAsync("leaveback", host);

        var revoked = await AskLeaveAsync(asker, team, day.AddDays(10), day.AddDays(11));
        var given = await AskLeaveAsync(asker, team, day.AddDays(30), day.AddDays(31));
        var waiting = await AskLeaveAsync(other, team, day.AddDays(40), day.AddDays(41));

        await Read(await DecideAsync(owner, team, revoked, approve: true));
        await Read(await DecideAsync(owner, team, given, approve: true));

        var url = $"/shifter/v1/teams/{team}/planner/leave";

        // Nobody deletes somebody else's request, the owner included.
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.Client.DeleteAsync($"{url}/{waiting}")).StatusCode);

        // Taking back an approval needs a reason, and only an approval can be taken back.
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await owner.Client.PostAsJsonAsync($"{url}/{revoked}/revoke", new { note = " " })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await owner.Client.PostAsJsonAsync($"{url}/{waiting}/revoke", new { note = "нет" })).StatusCode);

        var list = await Read(await owner.Client.PostAsJsonAsync($"{url}/{revoked}/revoke", new { note = "ревизия" }));

        Assert.Equal("revoked", Row(list, revoked).GetProperty("status").GetString());
        Assert.Equal("ревизия", Row(list, revoked).GetProperty("decision_note").GetString());
        Assert.Equal(
            owner.Id,
            await WithDbAsync(db => db.LeaveRequests.Where(row => row.Id == revoked).Select(row => row.DecidedByUserId).SingleAsync(Ct)));
        Assert.Contains("Отпуск отменили", pushes.To(asker.Id));

        // The person gives up their own approved time off: the row stays,
        // marked, and whoever approved it hears.
        var mine = await Read(await asker.Client.DeleteAsync($"{url}/{given}"));

        Assert.Equal("withdrawn", Row(mine, given).GetProperty("status").GetString());
        Assert.Equal("withdrawn", Row(await LeaveListAsync(owner, team), given).GetProperty("status").GetString());
        Assert.Contains("Отпуск отменён", pushes.To(owner.Id));

        // Closed is closed.
        Assert.Equal(HttpStatusCode.Conflict, (await asker.Client.DeleteAsync($"{url}/{given}")).StatusCode);

        // A request still waiting is simply gone when its person takes it back.
        await Read(await other.Client.DeleteAsync($"{url}/{waiting}"));
        Assert.False(await WithDbAsync(db => db.LeaveRequests.AnyAsync(row => row.Id == waiting, Ct)));
    }

    [Fact]
    public async Task Time_off_already_taken_is_neither_taken_back_nor_given_up()
    {
        var day = Monday.AddDays(161);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("leavepast", host);

        var taken = await AskLeaveAsync(asker, team, day.AddDays(5), day.AddDays(6));
        var lastDay = await AskLeaveAsync(asker, team, day.AddDays(15), day.AddDays(16));

        await Read(await DecideAsync(owner, team, taken, approve: true));
        await Read(await DecideAsync(owner, team, lastDay, approve: true));

        // One was last week; the other ends today, so a day of it is still ahead.
        await WithDbAsync(db => db.LeaveRequests
            .Where(row => row.Id == taken)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.From, day.AddDays(-7)).SetProperty(row => row.To, day.AddDays(-6)), Ct));
        await WithDbAsync(db => db.LeaveRequests
            .Where(row => row.Id == lastDay)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.From, day.AddDays(-1)).SetProperty(row => row.To, day), Ct));

        var url = $"/shifter/v1/teams/{team}/planner/leave";

        Assert.Equal(
            (HttpStatusCode.Conflict, "leave.past"),
            await RefusalAsync(await owner.Client.PostAsJsonAsync($"{url}/{taken}/revoke", new { note = "ревизия" })));
        Assert.Equal(
            (HttpStatusCode.Conflict, "leave.past"),
            await RefusalAsync(await asker.Client.DeleteAsync($"{url}/{taken}")));

        Assert.Equal(
            LeaveStatus.Approved,
            await WithDbAsync(db => db.LeaveRequests.Where(row => row.Id == taken).Select(row => row.Status).SingleAsync(Ct)));

        // Neither list offers what would be refused, and both still offer it for today's.
        var planner = await LeaveListAsync(owner, team);
        var own = await LeaveListAsync(asker, team);

        Assert.False(Row(planner, taken).GetProperty("can_revoke").GetBoolean());
        Assert.False(Row(own, taken).GetProperty("can_withdraw").GetBoolean());
        Assert.True(Row(planner, lastDay).GetProperty("can_revoke").GetBoolean());
        Assert.True(Row(own, lastDay).GetProperty("can_withdraw").GetBoolean());
    }

    [Fact]
    public async Task Time_off_that_ended_yesterday_in_Kyiv_is_over_though_the_server_is_still_on_that_day()
    {
        var day = Monday.AddDays(238);

        // Half past midnight in Kyiv, still the evening before in UTC.
        var (host, _) = HostAt(AppClock.ToUtc(day.ToDateTime(new TimeOnly(0, 30)), KyivZone));

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("leavemidnight", host);

        var ended = await AskLeaveAsync(asker, team, day.AddDays(5), day.AddDays(6));

        await Read(await DecideAsync(owner, team, ended, approve: true));

        await WithDbAsync(db => db.LeaveRequests
            .Where(row => row.Id == ended)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.From, day.AddDays(-2)).SetProperty(row => row.To, day.AddDays(-1)), Ct));

        var url = $"/shifter/v1/teams/{team}/planner/leave";

        Assert.Equal(
            (HttpStatusCode.Conflict, "leave.past"),
            await RefusalAsync(await owner.Client.PostAsJsonAsync($"{url}/{ended}/revoke", new { note = "ревизия" })));
        Assert.Equal(
            (HttpStatusCode.Conflict, "leave.past"),
            await RefusalAsync(await asker.Client.DeleteAsync($"{url}/{ended}")));

        Assert.False(Row(await LeaveListAsync(owner, team), ended).GetProperty("can_revoke").GetBoolean());
        Assert.False(Row(await LeaveListAsync(asker, team), ended).GetProperty("can_withdraw").GetBoolean());
    }

    [Fact]
    public async Task Time_off_left_behind_by_somebody_who_went_before_leaving_cleared_it_is_not_there_to_answer()
    {
        var day = Monday.AddDays(168);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("leaveleft", host);

        var over = await AskLeaveAsync(asker, team, day.AddDays(-20), day.AddDays(-19));

        await Read(await DecideAsync(owner, team, over, approve: true));

        Assert.Equal(HttpStatusCode.NoContent, (await asker.Client.DeleteAsync($"/shifter/v1/teams/{team}/me")).StatusCode);

        // Rows the way a leaving that cleared nothing would have left them.
        var (waiting, ahead) = await WithDbAsync(async db =>
        {
            var rows = new[]
            {
                new LeaveRequest { TeamId = team, UserId = asker.Id, From = day.AddDays(10), To = day.AddDays(11) },
                new LeaveRequest
                {
                    TeamId = team, UserId = asker.Id, From = day.AddDays(20), To = day.AddDays(21),
                    Status = LeaveStatus.Approved, DecidedByUserId = owner.Id, DecidedAt = DateTime.UtcNow,
                },
            };

            db.LeaveRequests.AddRange(rows);
            await db.SaveChangesAsync(Ct);

            return (rows[0].Id, rows[1].Id);
        });

        var list = await LeaveListAsync(owner, team);
        var ids = list.EnumerateArray().Select(row => row.GetProperty("id").GetInt32()).ToArray();

        Assert.DoesNotContain(waiting, ids);
        Assert.DoesNotContain(ahead, ids);

        // Leave that is over stays as history, under the name they went by.
        Assert.Equal("Бела", Row(list, over).GetProperty("user_name").GetString());

        var (status, code) = await RefusalAsync(await DecideAsync(owner, team, waiting, approve: true));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Equal("team.left", code);
    }

    // ==== The history somebody leaves behind ====

    [Fact]
    public async Task Somebody_who_left_is_named_in_the_history_they_left_behind()
    {
        var day = Monday.AddDays(182);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, other) = await TrioAsync("leftname", host);

        await AssignAsync(owner, team, asker, day.AddDays(-2));

        var swap = await ProposeAsync(
            asker, team, (await PlaceAsync(asker, day.AddDays(5)))[0], (await PlaceAsync(other, day.AddDays(6)))[0]);

        Assert.Equal(HttpStatusCode.NoContent, (await asker.Client.DeleteAsync($"/shifter/v1/teams/{team}/me")).StatusCode);

        var board = await Read(await owner.Client.GetAsync(
            $"/shifter/v1/teams/{team}/planner?from={Iso(day.AddDays(-7))}&to={Iso(day)}"));

        Assert.Equal("Бела", Assert.Single(board.GetProperty("assignments").EnumerateArray()).GetProperty("user_name").GetString());

        var swaps = await Read(await other.Client.GetAsync($"/shifter/v1/teams/{team}/swaps"));

        Assert.Equal(
            "Бела",
            swaps.EnumerateArray().Single(row => row.GetProperty("id").GetInt32() == swap).GetProperty("proposer_name").GetString());
    }

    // ==== The note on a cell ====

    [Fact]
    public async Task A_note_on_a_new_cell_is_trimmed_and_cut_to_length_and_a_copied_week_does_not_carry_a_longer_one()
    {
        var day = Monday.AddDays(196);
        var (host, _) = HostOn(day);

        await using var _ = host;

        var (team, owner, asker, _) = await TrioAsync("cellnote", host);

        var long_ = await AssignAsync(owner, team, asker, day, note: "  " + new string('я', 600) + "  ");
        var blank = await AssignAsync(owner, team, asker, day.AddDays(1), note: "    ");

        var notes = await WithDbAsync(db => db.PlannedAssignments
            .Where(row => row.Id == long_ || row.Id == blank)
            .ToDictionaryAsync(row => row.Id, row => row.Note, Ct));

        Assert.Equal(new string('я', 500), notes[long_]);
        Assert.Null(notes[blank]);

        // One saved before creating cut it, and the week after it copied.
        await WithDbAsync(async db =>
        {
            await db.PlannedAssignments
                .Where(row => row.Id == long_)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Note, new string('ш', 2000)), Ct);

            return 0;
        });

        var weekStart = day.AddDays(7 - (((int)day.DayOfWeek + 6) % 7));

        await Read(await owner.Client.PostAsync(
            $"/shifter/v1/teams/{team}/planner/copy-week?week_start={Iso(weekStart)}", null));

        var copied = await WithDbAsync(db => db.PlannedAssignments
            .Where(row => row.TeamId == team && row.Date == day.AddDays(7))
            .Select(row => row.Note)
            .SingleAsync(Ct));

        Assert.Equal(500, copied!.Length);
    }
}
