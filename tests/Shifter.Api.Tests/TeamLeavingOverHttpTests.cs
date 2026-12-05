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
using Shifter.Domain.Entities.Enums;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Leaving a team: what somebody had ahead of them on its board goes with them, and nothing agreed inside it outlives their leaving.</summary>
[Collection("api")]
public sealed class TeamLeavingOverHttpTests(Api api)
{
    // A stretch of the calendar nothing else in the run comes near, and every
    // test a fortnight from the next.
    private static readonly DateOnly Wednesday = new(2033, 3, 9);

    private static readonly TimeZoneInfo KyivZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Kyiv");

    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd");

    /// <summary>Noon on the Kyiv wall clock, where nobody here has said they are anywhere else.</summary>
    private static DateTime Noon(DateOnly date)
        => AppClock.ToUtc(date.ToDateTime(new TimeOnly(12, 0)), KyivZone);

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

        /// <summary>The titles of everything this person has been sent, in the order it went.</summary>
        public string[] To(int user) => _sent.Where(push => push.User == user).Select(push => push.Title).ToArray();
    }

    /// <summary>The application on a day the test names, with the pushes it would have sent kept instead.</summary>
    private (WebApplicationFactory<Program> Host, Pushes Pushes) HostOn(DateOnly today, Breaker? breaker = null, DateTime? at = null)
    {
        var pushes = new Pushes();

        void Arrange(IServiceCollection services)
        {
            services.AddSingleton(new AppClock(time: new Hands(at ?? Noon(today))));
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

    /// <summary>The refusal as the clients read it: the status, and the name they translate.</summary>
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

    // ==== A crew ====

    private sealed record Person(HttpClient Client, int Id, int Shift);

    /// <summary>The owner, the one who is going to leave, and a colleague who stays.</summary>
    private sealed record Crew(int Team, JsonElement Invite, Person Owner, Person Leaver, Person Mate);

    private async Task<Person> PersonAsync(string who, WebApplicationFactory<Program> host)
    {
        var (client, login) = await api.SignInAsync(who, host);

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
            // Nothing here is to be closed by the clock: these shifts are
            // only ever looked at for being there or not.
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

    private async Task<Crew> CrewAsync(string name, WebApplicationFactory<Program> host)
    {
        var owner = await PersonAsync($"{name}o", host);
        var leaver = await PersonAsync($"{name}x", host);
        var mate = await PersonAsync($"{name}u", host);

        var team = await Read(await owner.Client.PostAsJsonAsync("/shifter/v1/teams", new { name = "Смена" }));

        await JoinAsync(leaver, team, "Ксеня");
        await JoinAsync(mate, team, "Устим");

        return new Crew(team.GetProperty("id").GetInt32(), team, owner, leaver, mate);
    }

    private static Task<HttpResponseMessage> LeaveAsync(Person person, int team)
        => person.Client.DeleteAsync($"/shifter/v1/teams/{team}/me");

    // ==== The board ====

    private static async Task<int> AssignAsync(
        Person planner, int team, Person to, DateOnly date, string? role = null)
        => (await Read(await planner.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/planner/assignments", new
        {
            user_id = to.Id,
            date = Iso(date),
            title = "Бар",
            start = "16:00",
            end = "23:00",
            note = (string?)null,
            role,
        }))).GetProperty("id").GetInt32();

    private static async Task<JsonElement> PublishAsync(Person planner, int team, DateOnly from, DateOnly to)
        => await Read(await planner.Client.PostAsync(
            $"/shifter/v1/teams/{team}/planner/publish?from={Iso(from)}&to={Iso(to)}", null));

    private static async Task<JsonElement> BoardAsync(Person reader, int team, DateOnly from, DateOnly to)
        => await Read(await reader.Client.GetAsync(
            $"/shifter/v1/teams/{team}/planner?from={Iso(from)}&to={Iso(to)}"));

    private static async Task BlockAsync(Person person, int team, DateOnly date, string reason)
        => await Read(await person.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/availability", new { date = Iso(date), reason }));

    /// <summary>Asks for time off and says which request that was.</summary>
    private static async Task<int> AskLeaveAsync(Person person, int team, DateOnly from, DateOnly to)
        => (await Read(await person.Client.PostAsJsonAsync(
                $"/shifter/v1/teams/{team}/planner/leave",
                new { from = Iso(from), to = Iso(to), reason = "поездка" })))
            .EnumerateArray()
            .Single(row => row.GetProperty("from").GetString() == Iso(from))
            .GetProperty("id").GetInt32();

    private static async Task ApproveAsync(Person planner, int team, int request)
        => await Read(await planner.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/leave/{request}/decision",
            new { approve = true, note = (string?)null }));

    // ==== The calendar ====

    /// <summary>Puts the person's shift on a day and says which placement that is.</summary>
    private async Task<int> PlaceAsync(Person person, DateOnly date, bool needsCover = false)
    {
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

    private Task<bool> StandsAsync(int placement)
        => WithDbAsync(db => db.DayShifts.AnyAsync(entry => entry.Id == placement, Ct));

    private static async Task<int> ProposeAsync(Person from, int team, int mine, int theirs)
        => (await Read(await from.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps", new
        {
            my_day_shift_id = mine,
            their_day_shift_id = theirs,
            note = (string?)null,
        }))).GetProperty("id").GetInt32();

    private static Task<HttpResponseMessage> AgreeAsync(Person person, int team, int swap)
        => person.Client.PostAsJsonAsync($"/shifter/v1/teams/{team}/swaps/{swap}/accept", new { });

    private Task<ShiftSwap> SwapAsync(int swap)
        => WithDbAsync(db => db.ShiftSwaps.AsNoTracking().SingleAsync(row => row.Id == swap, Ct));

    private static async Task<int> OfferAsync(Person claimant, int team, int placement)
        => (await Read(await claimant.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/cover/{placement}", new { }))).GetProperty("offer_id").GetInt32();

    /// <summary>What one person has standing in one team, row by row.</summary>
    private sealed record Traces(
        bool Member, string Assignments, string Blocks, string Leave, string Swaps, int OpenOffers);

    private static string Rows(IEnumerable<string> rows) => string.Join(", ", rows);

    private Task<Traces> TracesAsync(int team, Person person)
        => WithDbAsync(async db => new Traces(
            await db.TeamMembers.AnyAsync(row => row.TeamId == team && row.UserId == person.Id, Ct),
            Rows((await db.PlannedAssignments
                .Where(row => row.TeamId == team && row.UserId == person.Id)
                .OrderBy(row => row.Date)
                .Select(row => new { row.Date, row.Status })
                .ToArrayAsync(Ct))
                .Select(row => $"{Iso(row.Date)} {row.Status}")),
            Rows((await db.Availabilities
                .Where(row => row.TeamId == team && row.UserId == person.Id)
                .OrderBy(row => row.Date)
                .Select(row => row.Date)
                .ToArrayAsync(Ct))
                .Select(Iso)),
            Rows((await db.LeaveRequests
                .Where(row => row.TeamId == team && row.UserId == person.Id)
                .OrderBy(row => row.From)
                .Select(row => new { row.From, row.Status })
                .ToArrayAsync(Ct))
                .Select(row => $"{Iso(row.From)} {row.Status}")),
            Rows((await db.ShiftSwaps
                .Where(row => row.TeamId == team
                    && (row.ProposerUserId == person.Id || row.TargetUserId == person.Id))
                .OrderBy(row => row.Id)
                .Select(row => new { row.Status, row.RespondedAt })
                .ToArrayAsync(Ct))
                .Select(row => $"{row.Status}{(row.RespondedAt is null ? "" : " answered")}")),
            await db.CoverOffers.CountAsync(
                row => row.TeamId == team
                    && row.AcceptedAt == null
                    && (row.OwnerUserId == person.Id || row.ClaimantUserId == person.Id),
                Ct)));

    // ==== What goes with the person ====

    [Fact]
    public async Task Leaving_a_team_takes_what_was_ahead_of_them_on_its_board()
    {
        var today = Wednesday;
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leaveall", host);
        var (team, owner, leaver, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        // Four shifts asked of the one who will leave: one already behind
        // them, one still waiting for an answer, one taken, one turned down.
        await AssignAsync(owner, team, leaver, today.AddDays(-2));
        await AssignAsync(owner, team, leaver, today.AddDays(2));
        var taken = await AssignAsync(owner, team, leaver, today.AddDays(4));
        var refused = await AssignAsync(owner, team, leaver, today.AddDays(6));

        await PublishAsync(owner, team, today.AddDays(-2), today.AddDays(6));

        await Read(await leaver.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/assignments/{taken}/accept", new { template_id = leaver.Shift }));
        await Read(await leaver.Client.PostAsync(
            $"/shifter/v1/teams/{team}/planner/assignments/{refused}/decline", null));

        // And what the planner was still only thinking about, for both of them.
        await AssignAsync(owner, team, leaver, today.AddDays(-1));
        await AssignAsync(owner, team, leaver, today);
        await AssignAsync(owner, team, mate, today.AddDays(2));

        await BlockAsync(leaver, team, today.AddDays(-3), "экзамен");
        await BlockAsync(leaver, team, today.AddDays(5), "собеседование в другом баре");
        await BlockAsync(mate, team, today.AddDays(5), "поезд");

        await ApproveAsync(owner, team, await AskLeaveAsync(leaver, team, today.AddDays(-10), today.AddDays(-9)));
        await AskLeaveAsync(leaver, team, today.AddDays(20), today.AddDays(22));
        await ApproveAsync(owner, team, await AskLeaveAsync(leaver, team, today.AddDays(30), today.AddDays(31)));
        await AskLeaveAsync(mate, team, today.AddDays(40), today.AddDays(41));

        // A swap each way, and an offer to cover each way.
        var theirs = await PlaceAsync(leaver, today.AddDays(10));
        var mine = await PlaceAsync(mate, today.AddDays(11));
        var theirSecond = await PlaceAsync(leaver, today.AddDays(12));
        var mineSecond = await PlaceAsync(mate, today.AddDays(13));

        await ProposeAsync(leaver, team, theirs, mine);
        await ProposeAsync(mate, team, mineSecond, theirSecond);

        await OfferAsync(mate, team, await PlaceAsync(leaver, today.AddDays(14), needsCover: true));
        await OfferAsync(leaver, team, await PlaceAsync(mate, today.AddDays(15), needsCover: true));

        Assert.Equal(
            new Traces(
                true,
                Rows(
                [
                    $"{Iso(today.AddDays(-2))} Published",
                    $"{Iso(today.AddDays(-1))} Draft",
                    $"{Iso(today)} Draft",
                    $"{Iso(today.AddDays(2))} Published",
                    $"{Iso(today.AddDays(4))} Accepted",
                    $"{Iso(today.AddDays(6))} Declined",
                ]),
                Rows([Iso(today.AddDays(-3)), Iso(today.AddDays(5))]),
                Rows(
                [
                    $"{Iso(today.AddDays(-10))} Approved",
                    $"{Iso(today.AddDays(20))} Pending",
                    $"{Iso(today.AddDays(30))} Approved",
                ]),
                "Pending, Pending",
                2),
            await TracesAsync(team, leaver));

        var staying = await TracesAsync(team, mate);
        var told = pushes.To(leaver.Id).Length;

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        Assert.Equal(
            new Traces(
                false,
                // What is behind them is the team's history and stays; from
                // today on nothing on the board names them, whatever state it
                // was in.
                Rows([$"{Iso(today.AddDays(-2))} Published", $"{Iso(today.AddDays(-1))} Draft"]),
                // The days they said they could not work were theirs to say.
                "",
                // Time off that is over is history too; a request still
                // waiting, or one granted for days that have not come, has
                // nobody left to be for.
                $"{Iso(today.AddDays(-10))} Approved",
                "Cancelled answered, Cancelled answered",
                0),
            await TracesAsync(team, leaver));

        // Nothing of anybody's calendar moved: the shifts in those swaps and
        // offers are all where they were.
        foreach (var placement in new[] { theirs, mine, theirSecond, mineSecond })
            Assert.True(await StandsAsync(placement));

        // The colleague who stays keeps everything but the offer they made on
        // a shift that is no longer on this rota, and both swaps are called off.
        Assert.Equal(
            staying with { Swaps = "Cancelled answered, Cancelled answered", OpenOffers = 0 },
            await TracesAsync(team, mate));

        // They are told the swaps are off; the one who left is told nothing more.
        Assert.Equal(new[] { "Обмен отменён", "Обмен отменён" }, pushes.To(mate.Id).TakeLast(2).ToArray());
        Assert.Equal(told, pushes.To(leaver.Id).Length);
    }

    [Fact]
    public async Task What_was_planned_for_somebody_is_not_published_to_them_once_they_have_left()
    {
        var today = Wednesday.AddDays(14);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavepub", host);
        var (team, owner, leaver, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        await AssignAsync(owner, team, leaver, today.AddDays(3));
        await AssignAsync(owner, team, mate, today.AddDays(3));

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        var published = await PublishAsync(owner, team, today, today.AddDays(7));

        // One shift, one person: the week went to the colleague who is there.
        Assert.Equal(1, published.GetProperty("published").GetInt32());
        Assert.Equal(1, published.GetProperty("people").GetInt32());
        Assert.Equal(["Вам предложили смены"], pushes.To(mate.Id));
        Assert.Empty(pushes.To(leaver.Id));
    }

    // ==== What was left behind all the same ====

    /// <summary>A row naming somebody who has already left: what leaving used to leave behind, and what a request arriving at the same moment still can.</summary>
    private Task StrayAsync(Func<ShifterDbContext, Task> add)
        => WithDbAsync(async db =>
        {
            await add(db);

            return await db.SaveChangesAsync(Ct);
        });

    private Task<int> StrayAssignmentAsync(
        int team, Person of, DateOnly date, AssignmentStatus status, PlanRole role = PlanRole.Unset)
        => WithDbAsync(async db =>
        {
            var row = new PlannedAssignment
            {
                TeamId = team,
                UserId = of.Id,
                Date = date,
                Title = "Бар",
                StartTime = new TimeOnly(16, 0),
                EndTime = new TimeOnly(23, 0),
                Status = status,
                Role = role,
            };

            db.PlannedAssignments.Add(row);

            await db.SaveChangesAsync(Ct);

            return row.Id;
        });

    [Fact]
    public async Task A_draft_left_behind_by_somebody_who_left_is_neither_published_nor_counted()
    {
        var today = Wednesday.AddDays(28);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavestray", host);
        var (team, owner, leaver, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        var stray = await StrayAssignmentAsync(team, leaver, today.AddDays(3), AssignmentStatus.Draft, PlanRole.Bar);

        await AssignAsync(owner, team, mate, today.AddDays(3), "bar");

        // The planner's board counts one person behind the bar that day, not two.
        var board = await BoardAsync(owner, team, today, today.AddDays(7));
        var day = Assert.Single(board.GetProperty("coverage").EnumerateArray());
        var bar = Assert.Single(day.GetProperty("roles").EnumerateArray());

        Assert.Equal(1, bar.GetProperty("count").GetInt32());
        Assert.Equal(0, day.GetProperty("unset").GetInt32());

        var published = await PublishAsync(owner, team, today, today.AddDays(7));

        Assert.Equal(1, published.GetProperty("published").GetInt32());
        Assert.Equal(1, published.GetProperty("people").GetInt32());
        Assert.Empty(pushes.To(leaver.Id));

        // Still only a thought of the planner's: nobody was asked.
        Assert.Equal(
            AssignmentStatus.Draft,
            await WithDbAsync(db => db.PlannedAssignments
                .Where(row => row.Id == stray)
                .Select(row => row.Status)
                .SingleAsync(Ct)));
    }

    [Fact]
    public async Task Taking_back_a_shift_once_asked_of_somebody_who_left_tells_them_nothing()
    {
        var today = Wednesday.AddDays(42);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavedrop", host);
        var (team, owner, leaver) = (crew.Team, crew.Owner, crew.Leaver);

        // Asked last week, never answered, and kept as what happened.
        var past = await AssignAsync(owner, team, leaver, today.AddDays(-5));

        await PublishAsync(owner, team, today.AddDays(-7), today);

        Assert.Equal(["Вам предложили смены"], pushes.To(leaver.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        // And one still ahead that leaving did not get to.
        var ahead = await StrayAssignmentAsync(team, leaver, today.AddDays(5), AssignmentStatus.Published);

        foreach (var row in new[] { past, ahead })
        {
            Assert.Equal(
                HttpStatusCode.NoContent,
                (await owner.Client.DeleteAsync($"/shifter/v1/teams/{team}/planner/assignments/{row}")).StatusCode);
        }

        // The plan changed for a team they are no longer part of.
        Assert.Equal(["Вам предложили смены"], pushes.To(leaver.Id));
    }

    [Fact]
    public async Task The_answer_to_a_shift_planned_by_somebody_who_left_does_not_follow_them_out()
    {
        var today = Wednesday.AddDays(56);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leaveplanner", host);
        var (team, owner, planner, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        await Read(await owner.Client.PutAsJsonAsync(
            $"/shifter/v1/teams/{team}/planner/members/{planner.Id}/manager", new { is_manager = true }));

        var first = await AssignAsync(planner, team, mate, today.AddDays(2));
        var second = await AssignAsync(planner, team, mate, today.AddDays(3));

        await PublishAsync(planner, team, today, today.AddDays(7));

        // While the one who planned it is there, they hear the answer.
        await Read(await mate.Client.PostAsync(
            $"/shifter/v1/teams/{team}/planner/assignments/{first}/decline", null));

        Assert.Equal(["Отказ от смены"], pushes.To(planner.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(planner, team)).StatusCode);

        // The shifts they planned for others stay on the board, and are answered.
        await Read(await mate.Client.PostAsync(
            $"/shifter/v1/teams/{team}/planner/assignments/{second}/decline", null));

        // Who turned down what, on which evening, is the team's business.
        Assert.Equal(["Отказ от смены"], pushes.To(planner.Id));
    }

    [Fact]
    public async Task The_days_somebody_blocked_are_not_shown_once_they_have_left()
    {
        var today = Wednesday.AddDays(70);
        var (host, _) = HostOn(today);

        await using var __ = host;

        var crew = await CrewAsync("leaveblocks", host);
        var (team, leaver, mate) = (crew.Team, crew.Leaver, crew.Mate);

        await BlockAsync(mate, team, today.AddDays(4), "поезд");

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        await StrayAsync(db => db.Availabilities.AddAsync(new Availability
        {
            TeamId = team,
            UserId = leaver.Id,
            Date = today.AddDays(3),
            Reason = "собеседование в другом баре",
        }, Ct).AsTask());

        // Somebody who joined after they were gone, and the people they worked with.
        var newcomer = await PersonAsync("leaveblocksn", host);

        await JoinAsync(newcomer, crew.Invite, "Гнат");

        foreach (var reader in new[] { newcomer, mate, crew.Owner })
        {
            var listed = await Read(await reader.Client.GetAsync(
                $"/shifter/v1/teams/{team}/planner/availability?from={Iso(today)}&to={Iso(today.AddDays(7))}"));
            var onBoard = (await BoardAsync(reader, team, today, today.AddDays(7))).GetProperty("blocked");

            foreach (var blocks in new[] { listed, onBoard })
            {
                var block = Assert.Single(blocks.EnumerateArray());

                Assert.Equal(mate.Id, block.GetProperty("user_id").GetInt32());
                Assert.Equal("поезд", block.GetProperty("reason").GetString());
            }
        }
    }

    // ==== A swap, and the person on the other side of it ====

    [Fact]
    public async Task A_swap_offered_before_leaving_cannot_be_agreed_to_afterwards()
    {
        var today = Wednesday.AddDays(84);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leaveswap", host);
        var (team, leaver, mate) = (crew.Team, crew.Leaver, crew.Mate);

        var theirs = await PlaceAsync(leaver, today.AddDays(1));
        var mine = await PlaceAsync(mate, today.AddDays(2));
        var swap = await ProposeAsync(leaver, team, theirs, mine);

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        // The offer went with the one who made it.
        var refusal = await AgreeAsync(mate, team, swap);

        Assert.Equal(HttpStatusCode.Conflict, refusal.StatusCode);
        Assert.Equal(SwapStatus.Cancelled, (await SwapAsync(swap)).Status);

        // The shift of somebody no longer in the team is on their own
        // calendar, and nobody in the team takes it off.
        Assert.True(await StandsAsync(theirs));
        Assert.True(await StandsAsync(mine));
        Assert.DoesNotContain("Обмен принят 🤝", pushes.To(leaver.Id));

        // And they cannot look it up or take it back themselves any more.
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await leaver.Client.GetAsync($"/shifter/v1/teams/{team}/swaps")).StatusCode);
    }

    /// <summary>Puts a swap back to waiting, the way one was left when its proposer walked out before leaving called anything off.</summary>
    private Task WaitingAgainAsync(int swap)
        => WithDbAsync(db => db.ShiftSwaps
            .Where(row => row.Id == swap)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(row => row.Status, SwapStatus.Pending)
                    .SetProperty(row => row.RespondedAt, (DateTime?)null),
                Ct));

    [Fact]
    public async Task A_swap_still_waiting_on_somebody_who_left_is_refused_and_called_off()
    {
        var today = Wednesday.AddDays(98);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavestale", host);
        var (team, leaver, mate) = (crew.Team, crew.Leaver, crew.Mate);

        var theirs = await PlaceAsync(leaver, today.AddDays(1));
        var mine = await PlaceAsync(mate, today.AddDays(2));
        var swap = await ProposeAsync(leaver, team, theirs, mine);

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        await WaitingAgainAsync(swap);

        var told = pushes.To(leaver.Id).Length;

        // Straight to the answer, before any list has had a look at it.
        Assert.Equal(
            (HttpStatusCode.Conflict, "team.left"),
            await RefusalAsync(await AgreeAsync(mate, team, swap)));

        var row = await SwapAsync(swap);

        Assert.Equal(SwapStatus.Cancelled, row.Status);
        Assert.NotNull(row.RespondedAt);
        Assert.True(await StandsAsync(theirs));
        Assert.True(await StandsAsync(mine));
        Assert.Equal(told, pushes.To(leaver.Id).Length);
    }

    [Fact]
    public async Task A_swap_still_waiting_on_somebody_who_left_is_gone_from_the_list_before_anybody_tries()
    {
        var today = Wednesday.AddDays(112);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavelist", host);
        var (team, leaver, mate) = (crew.Team, crew.Leaver, crew.Mate);

        // One they offered and one they were asked for.
        var offered = await ProposeAsync(
            leaver, team, await PlaceAsync(leaver, today.AddDays(1)), await PlaceAsync(mate, today.AddDays(2)));
        var asked = await ProposeAsync(
            mate, team, await PlaceAsync(mate, today.AddDays(3)), await PlaceAsync(leaver, today.AddDays(4)));

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        await WaitingAgainAsync(offered);
        await WaitingAgainAsync(asked);

        var told = pushes.To(leaver.Id).Length;

        var list = await Read(await mate.Client.GetAsync($"/shifter/v1/teams/{team}/swaps"));

        Assert.All(
            list.EnumerateArray(),
            swap => Assert.Equal("cancelled", swap.GetProperty("status").GetString()));
        Assert.Equal(2, list.GetArrayLength());

        // And a no to an offer whose maker has left is not sent after them.
        await WaitingAgainAsync(offered);

        await Read(await mate.Client.PostAsJsonAsync(
            $"/shifter/v1/teams/{team}/swaps/{offered}/withdraw", new { }));

        Assert.Equal(told, pushes.To(leaver.Id).Length);
    }

    [Fact]
    public async Task An_offer_to_cover_from_somebody_who_left_is_refused_the_way_their_swap_is()
    {
        var today = Wednesday.AddDays(126);
        var (host, pushes) = HostOn(today);

        await using var _ = host;

        var crew = await CrewAsync("leavecover", host);
        var (team, leaver, mate) = (crew.Team, crew.Leaver, crew.Mate);

        var placement = await PlaceAsync(mate, today.AddDays(2), needsCover: true);

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);

        // An offer of theirs that leaving did not get to.
        var offer = await WithDbAsync(async db =>
        {
            var row = new CoverOffer
            {
                TeamId = team,
                OwnerUserId = mate.Id,
                ClaimantUserId = leaver.Id,
                DayShiftId = placement,
                Date = today.AddDays(2),
                ShiftName = "Вечер",
                StartTime = new TimeOnly(11, 0),
                EndTime = new TimeOnly(22, 0),
            };

            db.CoverOffers.Add(row);

            await db.SaveChangesAsync(Ct);

            return row.Id;
        });

        Assert.Equal(
            (HttpStatusCode.Conflict, "team.left"),
            await RefusalAsync(await mate.Client.PostAsJsonAsync(
                $"/shifter/v1/teams/{team}/cover/offers/{offer}/accept", new { })));

        // The shift is still its owner's to work, and the offer is gone.
        Assert.True(await StandsAsync(placement));
        Assert.False(await WithDbAsync(db => db.CoverOffers.AnyAsync(row => row.Id == offer, Ct)));
        Assert.DoesNotContain("Смена ваша", pushes.To(leaver.Id));
    }

    // ==== Leaving is one write ====

    [Fact]
    public async Task A_leaving_that_fails_half_way_leaves_the_person_and_their_board_as_they_were()
    {
        var today = Wednesday.AddDays(140);
        var breaker = new Breaker();
        var (host, pushes) = HostOn(today, breaker);

        await using var _ = host;

        var crew = await CrewAsync("leavehalf", host);
        var (team, owner, leaver, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        await AssignAsync(owner, team, leaver, today.AddDays(2));
        await BlockAsync(leaver, team, today.AddDays(5), "поезд");
        await AskLeaveAsync(leaver, team, today.AddDays(20), today.AddDays(22));

        var swap = await ProposeAsync(
            leaver, team, await PlaceAsync(leaver, today.AddDays(10)), await PlaceAsync(mate, today.AddDays(11)));

        await OfferAsync(leaver, team, await PlaceAsync(mate, today.AddDays(15), needsCover: true));

        var before = await TracesAsync(team, leaver);
        var told = pushes.To(mate.Id).Length;

        // Calling the swaps off is the last thing leaving does.
        breaker.Arm("UPDATE \"ShiftSwaps\"");

        var failed = await LeaveAsync(leaver, team);

        breaker.Disarm();

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, breaker.Tripped);

        // Still in the team, with everything they had in it, and nobody was
        // told about a swap that is in fact still waiting.
        Assert.Equal(before, await TracesAsync(team, leaver));
        Assert.Equal(SwapStatus.Pending, (await SwapAsync(swap)).Status);
        Assert.Equal(told, pushes.To(mate.Id).Length);

        // Asked again, it goes through whole.
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);
        Assert.Equal(
            new Traces(false, "", "", "", "Cancelled answered", 0),
            await TracesAsync(team, leaver));
    }

    [Fact]
    public async Task A_leaving_cut_off_once_at_its_last_step_goes_through_on_the_retry()
    {
        var today = Wednesday.AddDays(154);
        var breaker = new Breaker();
        var (host, pushes) = HostOn(today, breaker);

        await using var _ = host;

        var crew = await CrewAsync("leaveretry", host);
        var (team, owner, leaver, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        await AssignAsync(owner, team, leaver, today.AddDays(2));

        await ProposeAsync(
            leaver, team, await PlaceAsync(leaver, today.AddDays(10)), await PlaceAsync(mate, today.AddDays(11)));

        // The connection goes with everything else already written.
        breaker.Stumble("UPDATE \"ShiftSwaps\"");

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(leaver, team)).StatusCode);
        Assert.Equal(1, breaker.Tripped);

        Assert.Equal(
            new Traces(false, "", "", "", "Cancelled answered", 0),
            await TracesAsync(team, leaver));

        // Told once, by the attempt that landed.
        Assert.Single(pushes.To(mate.Id), title => title == "Обмен отменён");
    }

    // ==== The owner and the heir at the same moment ====

    [Fact]
    public async Task The_owner_closing_their_account_while_the_heir_leaves_waits_its_turn()
    {
        var today = Wednesday.AddDays(182);
        var breaker = new Breaker();
        var (host, _) = HostOn(today, breaker);

        await using var __ = host;

        var crew = await CrewAsync("leaverace", host);
        var (team, owner, heir, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);
        var login = await WithDbAsync(db => db.Users.Where(row => row.Id == owner.Id).Select(row => row.Login).SingleAsync(Ct));

        Task<HttpResponseMessage>? closing = null;

        // The heir's leaving has claimed the team and is about to take its own
        // member row. The owner's account going now used to take the heir's
        // row first, to make them the owner, and then wait for the team: each
        // held what the other wanted next, until the database gave up on one.
        breaker.Before("DELETE FROM \"TeamMembers\"", async () =>
        {
            closing = owner.Client.SendAsync(
                new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
                {
                    Content = JsonContent.Create(new { password = "Integration1@x", confirm_login = login }),
                },
                Ct);

            await Task.WhenAny(closing, Task.Delay(TimeSpan.FromMilliseconds(500), Ct));
        });

        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(heir, team)).StatusCode);
        Assert.NotNull(closing);
        Assert.Equal(HttpStatusCode.NoContent, (await closing).StatusCode);
        Assert.Equal(0, breaker.Deadlocks);

        // The account waited for the leaving and then found the heir gone:
        // the team is the colleague's who stayed, and they run it.
        var (owned, members) = await WithDbAsync(async db => (
            await db.Teams.Where(row => row.Id == team).Select(row => row.OwnerUserId).SingleAsync(Ct),
            await db.TeamMembers.Where(row => row.TeamId == team).Select(row => new { row.UserId, row.IsManager }).ToArrayAsync(Ct)));

        Assert.Equal(mate.Id, owned);
        Assert.Equal(mate.Id, Assert.Single(members).UserId);
        Assert.True(members[0].IsManager);
    }

    [Fact]
    public async Task My_assignments_after_midnight_start_from_the_day_that_has_begun()
    {
        var today = Wednesday.AddDays(196);

        // Half past midnight in Kyiv: still yesterday by the calendar in UTC.
        var (host, _) = HostOn(today, at: AppClock.ToUtc(today.ToDateTime(new TimeOnly(0, 30)), KyivZone));

        await using var __ = host;

        var crew = await CrewAsync("minemidnight", host);
        var member = crew.Leaver;

        await StrayAssignmentAsync(crew.Team, member, today.AddDays(-1), AssignmentStatus.Published);
        await StrayAssignmentAsync(crew.Team, member, today, AssignmentStatus.Published);

        var mine = await Read(await member.Client.GetAsync($"/shifter/v1/teams/{crew.Team}/planner/mine"));

        Assert.Equal(
            [Iso(today)],
            mine.EnumerateArray().Select(row => row.GetProperty("date").GetString()).ToArray());
    }

    // ==== The owner ====

    [Fact]
    public async Task The_owner_deleting_the_team_takes_everything_on_its_board_with_it()
    {
        var today = Wednesday.AddDays(168);
        var (host, _) = HostOn(today);

        await using var __ = host;

        var crew = await CrewAsync("leaveowner", host);
        var (team, owner, member, mate) = (crew.Team, crew.Owner, crew.Leaver, crew.Mate);

        await AssignAsync(owner, team, member, today.AddDays(2));
        await BlockAsync(member, team, today.AddDays(5), "поезд");
        await AskLeaveAsync(member, team, today.AddDays(20), today.AddDays(22));

        var theirs = await PlaceAsync(member, today.AddDays(10));
        var mine = await PlaceAsync(mate, today.AddDays(11));

        await ProposeAsync(member, team, theirs, mine);
        await OfferAsync(member, team, await PlaceAsync(mate, today.AddDays(15), needsCover: true));

        // Ending the team is its own act: an owner leaving hands it on, and
        // only deleting it takes it away from everybody.
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/shifter/v1/teams/{team}")).StatusCode);

        Assert.Equal(
            (0, 0, 0, 0, 0, 0, 0),
            await WithDbAsync(async db => (
                await db.Teams.CountAsync(row => row.Id == team, Ct),
                await db.TeamMembers.CountAsync(row => row.TeamId == team, Ct),
                await db.PlannedAssignments.CountAsync(row => row.TeamId == team, Ct),
                await db.Availabilities.CountAsync(row => row.TeamId == team, Ct),
                await db.LeaveRequests.CountAsync(row => row.TeamId == team, Ct),
                await db.ShiftSwaps.CountAsync(row => row.TeamId == team, Ct),
                await db.CoverOffers.CountAsync(row => row.TeamId == team, Ct))));

        // What people had on their own calendars is theirs and stays.
        Assert.True(await StandsAsync(theirs));
        Assert.True(await StandsAsync(mine));

        foreach (var person in new[] { owner, member, mate })
        {
            Assert.Empty((await Read(await person.Client.GetAsync("/shifter/v1/teams"))).EnumerateArray());
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await person.Client.GetAsync(
                    $"/shifter/v1/teams/{team}/rota?from={Iso(today)}&to={Iso(today.AddDays(7))}")).StatusCode);
        }
    }
}
