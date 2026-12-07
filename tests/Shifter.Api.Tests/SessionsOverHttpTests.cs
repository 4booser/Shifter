using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

using Xunit;

using static Shifter.Api.Tests.Sessions;

namespace Shifter.Api.Tests;

/// <summary>A session from sign-in to its end, over real HTTP: renewing it, signing it out, throwing it out from the devices list, and what an access token can still do after each.</summary>
[Collection("api")]
public sealed class SessionsOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<JsonElement[]> SessionsAsync(string access)
        => (await ReadAsync(await api.As(access).GetAsync("/shifter/v1/account/sessions", Ct)))
            .GetProperty("sessions").EnumerateArray().ToArray();

    private async Task<JwtToken> RowAsync(string login, Func<TokensDbContext, int, Task<JwtToken>> pick)
    {
        using var scope = api.Services.CreateScope();

        var user = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .SingleAsync(row => row.Login == login, Ct);

        return await pick(scope.ServiceProvider.GetRequiredService<TokensDbContext>(), user.Id);
    }

    /// <summary>Moves every spent row of the login back past the grace a just-renewed token gets, as if the replay came later.</summary>
    private Task AgeSpentAsync(string login)
        => RowAsync(login, async (tokens, userId) =>
        {
            await tokens.Tokens
                .Where(row => row.UserId == userId && row.RevokedAt != null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.RevokedAt, row => row.RevokedAt!.Value.AddMinutes(-1)), Ct);

            return null!;
        });

    // ==== Renewing ====

    [Fact]
    public async Task A_refresh_hands_back_a_new_pair_and_spends_the_old_refresh_token()
    {
        var login = await RegisterAsync(api, "renew");
        var first = await EnterAsync(api, login);

        var renewed = await api.RefreshAsync(first.Refresh);
        var second = await PairAsync(renewed);

        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.NotEqual(first.Refresh, second.Refresh);
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(second.Access));

        // Still one device: the renewal continues the sign-in, it does not
        // add one.
        Assert.Single(await SessionsAsync(second.Access));
    }

    /// <summary>A renewal does not take the ground from under requests still in flight with the access token it replaced, and it is no reason to suspect anybody.</summary>
    [Fact]
    public async Task Requests_with_the_old_access_token_keep_working_through_a_renewal()
    {
        var login = await RegisterAsync(api, "inflight");
        var first = await EnterAsync(api, login);

        // Seen live once, so the renewal below has an answer to get wrong.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(first.Access));

        var during = Enumerable.Range(0, 12)
            .Select(_ => api.As(first.Access).GetAsync("/shifter/v1/account", Ct))
            .ToArray();

        var renewal = api.RefreshAsync(first.Refresh);

        var answers = await Task.WhenAll(during);
        var second = await PairAsync(await renewal);

        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.OK, answer.StatusCode));

        // And after it, both tokens: the old one until its own expiry.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(first.Access));
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(second.Access));

        // Nothing was taken for a theft: the session is still there to renew.
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(second.Refresh)).StatusCode);
    }

    [Fact]
    public async Task A_spent_refresh_token_presented_again_ends_every_session_of_the_account()
    {
        var login = await RegisterAsync(api, "replay");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var renewed = await PairAsync(await api.RefreshAsync(phone.Refresh));

        await AgeSpentAsync(login);

        var again = await api.RefreshAsync(phone.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);

        // The renewal it led to, and the other device as well.
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        // Their access tokens with them, not a quarter of an hour later.
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(renewed.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
    }

    /// <summary>
    /// A client that got no answer offers the same token again under the same
    /// attempt. Arriving long after the first offer spent the token, it is
    /// still the client asking twice: refused, and nothing else ends.
    /// </summary>
    [Fact]
    public async Task A_spent_token_offered_again_late_by_the_attempt_that_spent_it_ends_nothing()
    {
        var login = await RegisterAsync(api, "again");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var renewed = await PairAsync(await api.RefreshAsync(phone.Refresh, "attempt-1"));

        // Thirty seconds on, well past the grace a token offered twice gets.
        await RowAsync(login, async (tokens, userId) =>
        {
            await tokens.Tokens
                .Where(row => row.UserId == userId && row.RevokedAt != null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.RevokedAt, row => row.RevokedAt!.Value.AddSeconds(-30)), Ct);

            return null!;
        });

        var again = await api.RefreshAsync(phone.Refresh, "attempt-1");

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);

        // The pair the first offer got, and the other device, stay good.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(renewed.Access));
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
    }

    /// <summary>The same late offer with another attempt, or with none, is the replay it always was.</summary>
    [Theory]
    [InlineData("attempt-2")]
    [InlineData(null)]
    public async Task A_spent_token_offered_late_under_another_attempt_ends_every_session(string? attempt)
    {
        var login = await RegisterAsync(api, attempt is null ? "noattempt" : "otherattempt");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var renewed = await PairAsync(await api.RefreshAsync(phone.Refresh, "attempt-1"));

        await AgeSpentAsync(login);

        var again = attempt is null ? await api.RefreshAsync(phone.Refresh) : await api.RefreshAsync(phone.Refresh, attempt);

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
    }

    /// <summary>One token is one renewal, however many requests carry it at once; the ones that lose are told no and nothing else ends.</summary>
    [Fact]
    public async Task Simultaneous_renewals_with_one_token_give_one_pair_and_end_nothing()
    {
        var login = await RegisterAsync(api, "volley");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => api.RefreshAsync(phone.Refresh)));

        var won = answers.Where(answer => answer.StatusCode == HttpStatusCode.OK).ToArray();

        Assert.Single(won);
        Assert.All(
            answers.Where(answer => answer.StatusCode != HttpStatusCode.OK),
            answer => Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode));

        var renewed = await PairAsync(won[0]);

        // One live row per device: the laptop's, and the winner's successor
        // for the phone. A volley that forked would leave several.
        var live = new List<JwtToken>();

        await RowAsync(login, async (tokens, userId) =>
        {
            live.AddRange(await tokens.Tokens.Where(row => row.UserId == userId && row.RevokedAt == null).ToListAsync(Ct));

            return null!;
        });

        Assert.Equal(2, live.Count);
        Assert.Equal(2, live.Select(row => row.SessionId).Distinct().Count());

        // The losers ended nothing: the renewed phone, the laptop and the
        // devices list are as they would be after one renewal.
        Assert.Equal(2, (await SessionsAsync(renewed.Access)).Length);
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
    }

    /// <summary>Two renewals that both read the token while it was live: the database lets one of them spend it.</summary>
    [Fact]
    public async Task Of_two_renewals_that_both_read_the_token_live_only_one_spends_it()
    {
        var login = await RegisterAsync(api, "twoleft");
        await EnterAsync(api, login);

        using var first = api.Services.CreateScope();
        using var second = api.Services.CreateScope();

        var userId = (await first.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .SingleAsync(row => row.Login == login, Ct)).Id;

        async Task<(ITokenCommand Command, JwtToken Row)> ReadLiveAsync(IServiceScope scope)
        {
            var row = await scope.ServiceProvider.GetRequiredService<TokensDbContext>().Tokens
                .SingleAsync(token => token.UserId == userId && token.RevokedAt == null, Ct);

            return (scope.ServiceProvider.GetRequiredService<ITokenCommand>(), row);
        }

        var one = await ReadLiveAsync(first);
        var other = await ReadLiveAsync(second);

        JwtToken Next() => new() { UserId = userId, Token = Guid.NewGuid().ToString("N") };

        var successor = Next();

        Assert.True(await one.Command.RotateAsync(one.Row, successor, Ct));
        Assert.False(await other.Command.RotateAsync(other.Row, Next(), Ct));

        // The winner tried again, as a retry does when the commit went through
        // and its answer did not: still its own renewal, and no second pair.
        Assert.True(await one.Command.RotateAsync(one.Row, successor, Ct));

        using var check = api.Services.CreateScope();

        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<TokensDbContext>().Tokens
            .CountAsync(token => token.UserId == userId && token.RevokedAt == null, Ct));
    }

    /// <summary>The same token a moment after it was renewed: a request that left with the renewal and came second, told no and nothing more.</summary>
    [Fact]
    public async Task A_token_presented_just_after_its_renewal_is_refused_and_ends_nothing()
    {
        var login = await RegisterAsync(api, "second");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var renewed = await PairAsync(await api.RefreshAsync(phone.Refresh));

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(phone.Refresh)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(renewed.Access));
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
    }

    [Fact]
    public async Task A_token_presented_again_after_a_volley_still_ends_every_session()
    {
        var login = await RegisterAsync(api, "volleyagain");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => api.RefreshAsync(phone.Refresh)));
        var renewed = await PairAsync(answers.Single(answer => answer.StatusCode == HttpStatusCode.OK));

        await AgeSpentAsync(login);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(phone.Refresh)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(renewed.Access));
    }

    [Fact]
    public async Task Unknown_and_expired_refresh_tokens_get_the_same_refusal()
    {
        var login = await RegisterAsync(api, "expired");
        var pair = await EnterAsync(api, login);

        await RowAsync(login, async (tokens, userId) =>
        {
            await tokens.Tokens
                .Where(row => row.UserId == userId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ExpiresAt, DateTime.UtcNow.AddMinutes(-1)), Ct);

            return null!;
        });

        var expired = await api.RefreshAsync(pair.Refresh);
        var unknown = await api.RefreshAsync(Convert.ToBase64String(Guid.NewGuid().ToByteArray()));

        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);

        var said = (await expired.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("message").GetString();

        Assert.Equal(said, (await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("message").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await api.RefreshAsync("")).StatusCode);
    }

    // ==== Signing out ====

    [Fact]
    public async Task Signing_out_ends_that_session_and_leaves_the_other_be()
    {
        var login = await RegisterAsync(api, "logout");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var first = await ReadAsync(await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/logout", new { refresh_token = phone.Refresh }, Ct));

        Assert.Equal(1, first.GetProperty("revoked").GetInt32());

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(phone.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(phone.Access));

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));
        Assert.Single(await SessionsAsync(laptop.Access));

        // Twice is not an error, and touches nothing.
        var second = await ReadAsync(await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/logout", new { refresh_token = phone.Refresh }, Ct));

        Assert.Equal(0, second.GetProperty("revoked").GetInt32());

        // A signed-out token presented to refresh is a device that has not
        // caught up, not a theft: the other device is left alone.
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
    }

    [Fact]
    public async Task Signing_out_everywhere_ends_every_session_and_their_access_tokens_at_once()
    {
        var login = await RegisterAsync(api, "everywhere");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var neighbour = await EnterAsync(api, await RegisterAsync(api, "neighbour"));

        // Seen live first, so a remembered answer is what has to give way.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));

        var done = await ReadAsync(await api.As(phone.Access).PostAsJsonAsync("/shifter/v1/auth/logout/all", new { }, Ct));

        Assert.Equal(2, done.GetProperty("revoked").GetInt32());

        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(phone.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        // Writes too, not only the profile.
        var write = await api.As(laptop.Access).PutAsJsonAsync("/shifter/v1/auth/goal", new { monthly_goal = 1000m }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, write.StatusCode);

        // Somebody else's sessions are somebody else's.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(neighbour.Access));
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(neighbour.Refresh)).StatusCode);

        // And the account itself is fine: signing in again works.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync((await EnterAsync(api, login)).Access));
    }

    /// <summary>The account id behind a login, and the push rows a test puts on it by hand.</summary>
    private async Task<int> UserIdAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return (await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .SingleAsync(row => row.Login == login, Ct)).Id;
    }

    private async Task<T> WithDbAsync<T>(Func<ShifterDbContext, Task<T>> work)
    {
        using var scope = api.Services.CreateScope();

        return await work(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private Task<int> AddPhoneAsync(int user, string token) => WithDbAsync(db =>
    {
        db.DeviceTokens.Add(new DeviceToken { UserId = user, Token = token, Platform = "ios" });

        return db.SaveChangesAsync(Ct);
    });

    private Task<int> AddBrowserAsync(int user) => WithDbAsync(db =>
    {
        db.PushSubscriptions.Add(new PushSubscription
        {
            UserId = user,
            Endpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}",
            P256dh = "key",
            Auth = "auth",
            TimeZone = "Europe/Kyiv",
            Language = "ru",
            NotifyAt = "19:00",
        });

        return db.SaveChangesAsync(Ct);
    });

    private Task<int> PhonesAsync(int user)
        => WithDbAsync(db => db.DeviceTokens.CountAsync(row => row.UserId == user, Ct));

    private Task<int> BrowsersAsync(int user)
        => WithDbAsync(db => db.PushSubscriptions.CountAsync(row => row.UserId == user, Ct));

    [Fact]
    public async Task Signing_out_with_the_phone_s_push_token_stops_its_reminders_without_an_access_token()
    {
        var login = await RegisterAsync(api, "phoneout");
        int user = await UserIdAsync(login);
        var phone = await EnterAsync(api, login);
        var tablet = await EnterAsync(api, login);

        string token = $"ExponentPushToken[{Guid.NewGuid():N}]";
        string other = $"ExponentPushToken[{Guid.NewGuid():N}]";

        // The phone registers itself the way the app does.
        var registered = await api.As(phone.Access).PostAsJsonAsync(
            "/shifter/v1/push/device", new { token, platform = "ios" }, Ct);

        Assert.True(registered.IsSuccessStatusCode);
        await AddPhoneAsync(user, other);

        // Somebody else's phone, named by mistake or on purpose, is theirs.
        var neighbour = await UserIdAsync(await RegisterAsync(api, "phoneneighbour"));
        string theirs = $"ExponentPushToken[{Guid.NewGuid():N}]";

        await AddPhoneAsync(neighbour, theirs);

        // No bearer at all: the access token is long gone by the time somebody
        // signs out of a phone they have not opened for an hour.
        var done = await ReadAsync(await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/logout", new { refresh_token = phone.Refresh, device_token = token }, Ct));

        Assert.Equal(1, done.GetProperty("revoked").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(phone.Refresh)).StatusCode);
        Assert.Equal(0, await WithDbAsync(db => db.DeviceTokens.CountAsync(row => row.Token == token, Ct)));

        // The account's other phone keeps its reminders.
        Assert.Equal(1, await PhonesAsync(user));

        await ReadAsync(await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/logout", new { refresh_token = tablet.Refresh, device_token = theirs }, Ct));

        Assert.Equal(1, await PhonesAsync(neighbour));
    }

    [Fact]
    public async Task Signing_out_without_a_push_token_leaves_the_phones_be()
    {
        var login = await RegisterAsync(api, "plainout");
        int user = await UserIdAsync(login);
        var laptop = await EnterAsync(api, login);

        await AddPhoneAsync(user, $"ExponentPushToken[{Guid.NewGuid():N}]");

        await ReadAsync(await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/logout", new { refresh_token = laptop.Refresh }, Ct));

        Assert.Equal(1, await PhonesAsync(user));
    }

    [Fact]
    public async Task Signing_out_everywhere_stops_the_reminders_on_every_phone_and_browser_of_the_account()
    {
        var login = await RegisterAsync(api, "pusheverywhere");
        int user = await UserIdAsync(login);
        var phone = await EnterAsync(api, login);

        await AddPhoneAsync(user, $"ExponentPushToken[{Guid.NewGuid():N}]");
        await AddPhoneAsync(user, $"ExponentPushToken[{Guid.NewGuid():N}]");
        await AddBrowserAsync(user);

        int neighbour = await UserIdAsync(await RegisterAsync(api, "pushneighbour"));

        await AddPhoneAsync(neighbour, $"ExponentPushToken[{Guid.NewGuid():N}]");
        await AddBrowserAsync(neighbour);

        await ReadAsync(await api.As(phone.Access).PostAsJsonAsync("/shifter/v1/auth/logout/all", new { }, Ct));

        Assert.Equal(0, await PhonesAsync(user));
        Assert.Equal(0, await BrowsersAsync(user));
        Assert.Equal(1, await PhonesAsync(neighbour));
        Assert.Equal(1, await BrowsersAsync(neighbour));
    }

    // ==== The devices list ====

    [Fact]
    public async Task The_devices_list_shows_only_your_own_live_sessions()
    {
        var login = await RegisterAsync(api, "devices");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);
        var gone = await EnterAsync(api, login);

        await api.CreateClient().PostAsJsonAsync("/shifter/v1/auth/logout", new { refresh_token = gone.Refresh }, Ct);
        await EnterAsync(api, await RegisterAsync(api, "stranger"));

        var listed = await SessionsAsync(phone.Access);

        Assert.Equal(2, listed.Length);
        Assert.All(listed, row => Assert.True(row.TryGetProperty("user_agent", out _)));
    }

    [Fact]
    public async Task Throwing_out_one_device_stops_its_access_token_and_no_other()
    {
        var login = await RegisterAsync(api, "throwout");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));

        // The newest first: the laptop signed in last.
        var listed = await SessionsAsync(phone.Access);
        var laptopId = listed[0].GetProperty("id").GetInt32();

        var thrown = await api.As(phone.Access).DeleteAsync($"/shifter/v1/account/sessions/{laptopId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, thrown.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(phone.Access));
        Assert.Single(await SessionsAsync(phone.Access));

        // Nobody else's id answers to this account.
        var stranger = await EnterAsync(api, await RegisterAsync(api, "notyours"));
        var theirs = (await SessionsAsync(stranger.Access))[0].GetProperty("id").GetInt32();

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await api.As(phone.Access).DeleteAsync($"/shifter/v1/account/sessions/{theirs}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(stranger.Access));
    }

    /// <summary>The list may be a renewal behind: the row it showed is already spent and its successor carries the device on. Throwing out the row the list showed still throws out the device.</summary>
    [Fact]
    public async Task Throwing_out_a_device_that_renewed_since_the_list_was_read_still_throws_it_out()
    {
        var login = await RegisterAsync(api, "moved");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var laptopId = (await SessionsAsync(phone.Access))[0].GetProperty("id").GetInt32();

        var renewed = await PairAsync(await api.RefreshAsync(laptop.Refresh));

        await api.As(phone.Access).DeleteAsync($"/shifter/v1/account/sessions/{laptopId}", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(renewed.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(phone.Access));
    }

    // ==== A new password ====

    [Fact]
    public async Task A_new_password_signs_out_the_other_devices_and_keeps_this_one()
    {
        var login = await RegisterAsync(api, "newpw");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));

        var changed = await api.As(phone.Access).PutAsJsonAsync(
            "/shifter/v1/account/password",
            new { current_password = Password, new_password = "Another1@pass" },
            Ct);

        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        // The laptop's late refresh above was no reason to end the phone's.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(phone.Access));
        Assert.Equal(HttpStatusCode.OK, (await api.RefreshAsync(phone.Refresh)).StatusCode);
    }

    [Fact]
    public async Task A_reset_password_ends_every_session_and_their_access_tokens()
    {
        var login = await RegisterAsync(api, "resetall");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);

        var email = $"{login}@example.test";

        Assert.Equal(
            HttpStatusCode.OK,
            (await api.As(phone.Access).PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct)).StatusCode);

        var asked = await ReadAsync(await api.CreateClient().PostAsJsonAsync("/shifter/v1/auth/password/forgot", new { email }, Ct));
        var token = asked.GetProperty("dev_token").GetString();

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));

        var reset = await api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/password/reset", new { token, password = "Another1@pass" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(phone.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);
    }

    // ==== A token from before sign-ins had an id ====

    /// <summary>Tokens a release before this one issued do not name their sign-in. They keep working until they expire, so nobody is signed out by the release itself.</summary>
    [Fact]
    public async Task An_access_token_that_names_no_session_still_works_while_the_account_does()
    {
        var login = await RegisterAsync(api, "oldtoken");
        var pair = await EnterAsync(api, login);

        int userId = (await RowAsync(login, (tokens, id) => tokens.Tokens.FirstAsync(row => row.UserId == id, Ct))).UserId;

        using var scope = api.Services.CreateScope();

        var jwt = scope.ServiceProvider.GetRequiredService<Shifter.Application.Features.Auth.Services.Interfaces.IJwtService>();

        var old = jwt.GenerateAccessToken(
        [
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.NameIdentifier, userId.ToString()),
            new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, login),
        ]);

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(old));

        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(pair.Access));
    }
}
