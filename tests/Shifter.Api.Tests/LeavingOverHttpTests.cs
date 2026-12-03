using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Leaving: deleting a place, and deleting an account.</summary>
[Collection("api")]
public sealed class LeavingOverHttpTests(Api api)
{
    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<int> PlaceAsync(HttpClient client, string name)
    {
        var place = await Read(await client.PostAsJsonAsync("/shifter/v1/locations", new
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
        }));

        return place.GetProperty("id").GetInt32();
    }

    /// <summary>A place somebody has been paid at can still be deleted, and the payment survives it.</summary>
    [Fact]
    public async Task A_place_that_has_paid_you_can_still_be_deleted()
    {
        var (client, _) = await api.SignInAsync("leave");

        var place = await PlaceAsync(client, "Бар, которого не станет");

        var payout = await Read(await client.PostAsJsonAsync("/shifter/v1/payouts", new
        {
            period_from = new DateOnly(2026, 4, 1),
            period_to = new DateOnly(2026, 4, 30),
            amount = 18_400m,
            received_on = new DateOnly(2026, 5, 10),
            note = "апрель",
            location_id = place,
        }));

        var id = payout.GetProperty("id").GetInt32();

        var gone = await client.DeleteAsync($"/shifter/v1/locations/{place}?detach=true");

        Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);

        var payouts = await Read(await client.GetAsync(
            "/shifter/v1/payouts?from=2026-04-01&to=2026-05-31"));

        var kept = payouts.EnumerateArray()
            .SingleOrDefault(row => row.GetProperty("id").GetInt32() == id);

        Assert.Equal(JsonValueKind.Object, kept.ValueKind);
        Assert.Equal(18_400m, kept.GetProperty("amount").GetDecimal());
    }

    /// <summary>An account whose shifts have breaks can be deleted.</summary>
    [Fact]
    public async Task An_account_with_a_break_on_a_shift_can_be_deleted()
    {
        var (client, login) = await api.SignInAsync("leave");

        var place = await PlaceAsync(client, "Смена с перерывом");

        (await client.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Вечер",
            symbol = (string?)null,
            location_id = place,
            start_time = "16:00",
            end_time = "00:00",
            salary_period = "hour",
            salary_amount = 180m,
            // The whole point: thirty unpaid minutes is one Break row.
            break_minutes = 30,
        })).EnsureSuccessStatusCode();

        var request = new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
        {
            Content = JsonContent.Create(new
            {
                password = "Integration1@x",
                confirm_login = login,
            }),
        };

        var gone = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
    }

    /// <summary>The names on a roster are the owner's data and have no account of their own to stay behind in.</summary>
    [Fact]
    public async Task Leaving_takes_a_roster_and_every_name_on_it()
    {
        var (client, login) = await api.SignInAsync("leave");

        var roster = await Read(await client.PostAsJsonAsync("/shifter/v1/rosters", new { title = "Кальянная" }));
        var id = roster.GetProperty("id").GetInt32();

        var person = await Read(await client.PostAsJsonAsync(
            $"/shifter/v1/rosters/{id}/people",
            new { name = "Толик", position = "Кальяны", colour = "#1f3a5f" }));

        (await client.PutAsJsonAsync($"/shifter/v1/rosters/{id}/cells", new
        {
            set = new[]
            {
                new
                {
                    person_id = person.GetProperty("id").GetInt32(),
                    date = "2026-11-02",
                    start_time = "11:00",
                    end_time = "22:00",
                },
            },
        })).EnsureSuccessStatusCode();

        var slug = (await Read(await client.PostAsync($"/shifter/v1/rosters/{id}/share", null)))
            .GetProperty("share_slug").GetString();

        var request = new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
        {
            Content = JsonContent.Create(new
            {
                password = "Integration1@x",
                confirm_login = login,
            }),
        };

        var gone = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await api.CreateClient().GetAsync($"/r/{slug}")).StatusCode);
    }

    // ==== An account that runs a crew ====

    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> UserIdAsync(string login)
        => WithDbAsync(db => db.Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(TestContext.Current.CancellationToken));

    private static Task<HttpResponseMessage> DeleteAccountAsync(HttpClient client, string login)
        => client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
        {
            Content = JsonContent.Create(new { password = "Integration1@x", confirm_login = login }),
        });

    private static async Task<JsonElement> TeamAsync(HttpClient owner, string name = "Смена")
        => await Read(await owner.PostAsJsonAsync("/shifter/v1/teams", new { name }));

    private static async Task JoinAsync(HttpClient client, JsonElement team, string name)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = name,
        }));

    /// <summary>Who runs the team now, and which of its people may plan the rota.</summary>
    private Task<(int Owner, int[] Managers, int[] Members)> CrewAsync(int team)
        => WithDbAsync(async db =>
        {
            var members = await db.TeamMembers
                .AsNoTracking()
                .Where(member => member.TeamId == team)
                .OrderBy(member => member.Id)
                .ToArrayAsync(TestContext.Current.CancellationToken);

            return (
                await db.Teams
                    .Where(row => row.Id == team)
                    .Select(row => row.OwnerUserId)
                    .SingleAsync(TestContext.Current.CancellationToken),
                members.Where(member => member.IsManager).Select(member => member.UserId).ToArray(),
                members.Select(member => member.UserId).ToArray());
        });

    [Fact]
    public async Task The_owner_of_a_crew_deletes_their_account_and_the_crew_passes_to_its_manager()
    {
        var (owner, ownerLogin) = await api.SignInAsync("crewowner");
        var (longest, longestLogin) = await api.SignInAsync("crewfirst");
        var (manager, managerLogin) = await api.SignInAsync("crewboss");

        var team = await TeamAsync(owner);
        var id = team.GetProperty("id").GetInt32();

        // Joined in this order, and the later of the two trusted with the rota.
        await JoinAsync(longest, team, "Олег");
        await JoinAsync(manager, team, "Ира");

        var managerId = await UserIdAsync(managerLogin);
        var longestId = await UserIdAsync(longestLogin);

        (await owner.PutAsJsonAsync(
            $"/shifter/v1/teams/{id}/planner/members/{managerId}/manager",
            new { is_manager = true })).EnsureSuccessStatusCode();

        // The first time of asking, not the second.
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(owner, ownerLogin)).StatusCode);

        var crew = await CrewAsync(id);

        // A manager before the longest-standing member: already trusted with it.
        Assert.Equal(managerId, crew.Owner);
        Assert.Equal(new[] { managerId }, crew.Managers);
        Assert.Equal(new[] { longestId, managerId }, crew.Members);

        Assert.False(await WithDbAsync(db => db.Users.AnyAsync(
            user => user.Login == ownerLogin, TestContext.Current.CancellationToken)));

        // And the new owner can do what only an owner can: change the code.
        var theirs = (await Read(await manager.GetAsync("/shifter/v1/teams"))).EnumerateArray().Single();

        Assert.True(theirs.GetProperty("is_owner").GetBoolean());
        Assert.Equal(2, theirs.GetProperty("member_count").GetInt32());

        await Read(await manager.PostAsync($"/shifter/v1/teams/{id}/code", null));
    }

    [Fact]
    public async Task With_no_manager_the_crew_passes_to_whoever_has_been_there_longest()
    {
        var (owner, ownerLogin) = await api.SignInAsync("crewowner");
        var (longest, longestLogin) = await api.SignInAsync("crewfirst");
        var (newer, newerLogin) = await api.SignInAsync("crewnewer");

        var team = await TeamAsync(owner);
        var id = team.GetProperty("id").GetInt32();

        await JoinAsync(longest, team, "Олег");
        await JoinAsync(newer, team, "Ира");

        var longestId = await UserIdAsync(longestLogin);
        var newerId = await UserIdAsync(newerLogin);

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(owner, ownerLogin)).StatusCode);

        var crew = await CrewAsync(id);

        // Whoever inherits can plan the rota too, or the team would have an
        // owner the board does not answer to.
        Assert.Equal(longestId, crew.Owner);
        Assert.Equal(new[] { longestId }, crew.Managers);
        Assert.Equal(new[] { longestId, newerId }, crew.Members);

        var theirs = (await Read(await longest.GetAsync("/shifter/v1/teams"))).EnumerateArray().Single();

        Assert.True(theirs.GetProperty("is_owner").GetBoolean());
    }

    [Fact]
    public async Task An_owner_alone_in_their_crew_deletes_their_account_and_the_crew_goes_too()
    {
        var (owner, login) = await api.SignInAsync("crewsolo");

        var team = await TeamAsync(owner, "Одна");
        var id = team.GetProperty("id").GetInt32();

        Assert.Equal(1, team.GetProperty("member_count").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(owner, login)).StatusCode);

        Assert.False(await WithDbAsync(db => db.Teams.AnyAsync(
            row => row.Id == id, TestContext.Current.CancellationToken)));
        Assert.False(await WithDbAsync(db => db.TeamMembers.AnyAsync(
            member => member.TeamId == id, TestContext.Current.CancellationToken)));
        Assert.False(await WithDbAsync(db => db.Users.AnyAsync(
            user => user.Login == login, TestContext.Current.CancellationToken)));
    }

    /// <summary>Everything about a person that leaving has to clear by hand, counted.</summary>
    private Task<(int Memberships, int Chats, int Reviews, int Swaps, bool Exists)> TracesAsync(int userId)
        => WithDbAsync(async db => (
            await db.TeamMembers.CountAsync(
                member => member.UserId == userId, TestContext.Current.CancellationToken),
            await db.TelegramLinks.CountAsync(
                link => link.UserId == userId, TestContext.Current.CancellationToken),
            await db.GigReviews.CountAsync(
                review => review.AuthorUserId == userId || review.TargetUserId == userId,
                TestContext.Current.CancellationToken),
            await db.ShiftSwaps.CountAsync(
                swap => swap.ProposerUserId == userId || swap.TargetUserId == userId,
                TestContext.Current.CancellationToken),
            await db.Users.AnyAsync(user => user.Id == userId, TestContext.Current.CancellationToken)));

    [Fact]
    public async Task A_deletion_that_fails_at_the_last_step_changes_nothing()
    {
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var (leaving, login) = await api.SignInAsync("crewhalf", host);
        var (member, memberLogin) = await api.SignInAsync("crewstays", host);
        var (venue, venueLogin) = await api.SignInAsync("crewvenue", host);

        // The person leaving runs one crew and belongs to another.
        var own = await TeamAsync(leaving);
        var ownId = own.GetProperty("id").GetInt32();

        await JoinAsync(member, own, "Олег");
        await JoinAsync(leaving, await TeamAsync(venue, "Чужая"), "Гость");

        var leavingId = await UserIdAsync(login);
        var memberId = await UserIdAsync(memberLogin);
        var venueId = await UserIdAsync(venueLogin);

        var listing = (await Read(await venue.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар",
            category = "bartender",
            employment = "freelance",
            photos = new[] { Pixel, Pixel, Pixel },
            schedule = (string?)null,
            title = "Бармен",
            details = (string?)null,
            date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7).ToString("yyyy-MM-dd"),
            start = "18:00",
            end = "23:00",
            pay_amount = 200m,
            pay_period = "hour",
            pay_percent = (decimal?)null,
            city = "Одеса",
            slots = 1,
            urgent = false,
        }))).GetProperty("id").GetInt32();

        // The three things that name a person by id with no key behind them,
        // which leaving therefore clears by hand: a Telegram chat, a review,
        // an offered swap.
        await WithDbAsync(async db =>
        {
            db.TelegramLinks.Add(new TelegramLink { UserId = leavingId, ChatId = 7_000_000 + leavingId });

            db.GigReviews.Add(new GigReview
            {
                ListingId = listing,
                AuthorUserId = leavingId,
                TargetUserId = venueId,
                Rating = 5,
            });

            db.ShiftSwaps.Add(new ShiftSwap
            {
                TeamId = ownId,
                ProposerUserId = leavingId,
                TargetUserId = memberId,
                ProposerDate = new DateOnly(2031, 2, 3),
                ProposerShiftName = "Вечер",
                TargetDate = new DateOnly(2031, 2, 4),
                TargetShiftName = "Вечер",
            });

            return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var before = await TracesAsync(leavingId);

        Assert.Equal((2, 1, 1, 1, true), before);

        // The account row is the last thing to go.
        breaker.Arm("DELETE FROM \"Users\"");

        var failed = await DeleteAccountAsync(leaving, login);

        breaker.Disarm();

        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.Equal(1, breaker.Tripped);

        // Nothing went ahead of it: the memberships, the chat, the review and
        // the swap are all still there, and the crew is still theirs to run.
        Assert.Equal(before, await TracesAsync(leavingId));

        var crew = await CrewAsync(ownId);

        Assert.Equal(leavingId, crew.Owner);
        Assert.Empty(crew.Managers);

        // Asked again, with a fresh sign-in, it goes through whole.
        var again = host.CreateClient();
        var signedIn = await Read(await again.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login, password = "Integration1@x" }));

        again.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", signedIn.GetProperty("access_token").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(again, login)).StatusCode);
        Assert.Equal((0, 0, 0, 0, false), await TracesAsync(leavingId));

        crew = await CrewAsync(ownId);

        Assert.Equal(memberId, crew.Owner);
        Assert.Equal(new[] { memberId }, crew.Managers);
    }

    [Fact]
    public async Task A_deletion_cut_off_once_at_the_last_step_goes_through_on_the_retry()
    {
        var breaker = new Breaker();

        await using var host = breaker.On(api);

        var (leaving, login) = await api.SignInAsync("crewretry", host);
        var (member, memberLogin) = await api.SignInAsync("crewkeeps", host);

        var own = await TeamAsync(leaving);
        var ownId = own.GetProperty("id").GetInt32();

        await JoinAsync(member, own, "Олег");

        var leavingId = await UserIdAsync(login);
        var memberId = await UserIdAsync(memberLogin);

        // The connection goes with everything but the account row written,
        // the crew already handed on among it.
        breaker.Stumble("DELETE FROM \"Users\"");

        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAccountAsync(leaving, login)).StatusCode);
        Assert.Equal(1, breaker.Tripped);

        // The first attempt was undone and the second did all of it again:
        // the account is gone, and the crew has one owner, who is its one
        // member and was made a manager once.
        Assert.Equal((0, 0, 0, 0, false), await TracesAsync(leavingId));

        var crew = await CrewAsync(ownId);

        Assert.Equal(memberId, crew.Owner);
        Assert.Equal(new[] { memberId }, crew.Managers);
        Assert.Equal(new[] { memberId }, crew.Members);
    }
}
