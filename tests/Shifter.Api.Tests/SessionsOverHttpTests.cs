using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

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

        var again = await api.RefreshAsync(phone.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);

        // The renewal it led to, and the other device as well.
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(renewed.Refresh)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        // Their access tokens with them, not a quarter of an hour later.
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(renewed.Access));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(laptop.Access));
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
