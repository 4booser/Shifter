using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The door over real HTTP: five wrong passwords from one address shut it there for the right one too; wrong passwords from elsewhere do not shut the owner out; a successful entry or a used reset link clears the count.</summary>
[Collection("api")]
public sealed class LoginLockOverHttpTests
{
    private const string Password = "Integration1@x";

    private readonly Api _api;

    public LoginLockOverHttpTests(Api api)
    {
        _api = api;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> KnockAsync(HttpClient client, string login, string password) =>
        client.PostAsJsonAsync("/shifter/v1/auth/user/login", new { login, password }, Ct);

    /// <summary>A caller of its own, arriving from the address given.</summary>
    private HttpClient From(string address)
    {
        var client = _api.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", address);

        return client;
    }

    [Fact]
    public async Task Five_misses_from_one_address_shut_it_even_for_the_right_password()
    {
        var signed = await _api.SignInAsync("lockme");
        var guesser = From(Api.SomeAddress());

        for (var i = 0; i < 5; i++)
        {
            var miss = await KnockAsync(guesser, signed.Login, "WrongWrong1@");

            Assert.Equal(HttpStatusCode.Unauthorized, miss.StatusCode);
        }

        var shut = await KnockAsync(guesser, signed.Login, Password);

        Assert.Equal(HttpStatusCode.TooManyRequests, shut.StatusCode);
        Assert.True(shut.Headers.RetryAfter?.Delta > TimeSpan.Zero,
            "429 without a Retry-After is a door with no sign on it");

        // Shut to that address, not to the owner somewhere else.
        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(From(Api.SomeAddress()), signed.Login, Password)).StatusCode);

        // And the lock is on that login, not on the world: a neighbour walks in.
        var neighbour = await _api.SignInAsync("bystander");

        Assert.NotNull(neighbour.Client.DefaultRequestHeaders.Authorization);
    }

    /// <summary>Guessing one login from many addresses: none of them gets five tries at it, past a count for the login as a whole strangers are kept out, and the owner — from an address or a device they signed in from before — is not.</summary>
    [Fact]
    public async Task Misses_from_other_addresses_do_not_shut_the_owner_out()
    {
        var signed = await _api.SignInAsync("siege");

        string home = Api.SomeAddress();
        var phone = From(home);

        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(phone, signed.Login, Password)).StatusCode);

        for (var i = 0; i < Shifter.Application.Features.Auth.Services.LoginThrottle.SharedLimit + 5; i++)
            await KnockAsync(From(Api.SomeAddress()), signed.Login, "WrongWrong1@");

        // The guessing is slowed: a stranger is turned away even with the
        // right password, and told for how long.
        var stranger = await KnockAsync(From(Api.SomeAddress()), signed.Login, Password);

        Assert.Equal(HttpStatusCode.TooManyRequests, stranger.StatusCode);
        Assert.True(stranger.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        // The owner, from home, is not.
        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(From(home), signed.Login, Password)).StatusCode);

        // Nor from a new address on the phone that signed in before: it
        // carries the mark it was given then.
        phone.DefaultRequestHeaders.Remove("X-Forwarded-For");
        phone.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(phone, signed.Login, Password)).StatusCode);
    }

    [Fact]
    public async Task A_mark_earned_by_one_login_opens_nothing_for_another()
    {
        var mine = await _api.SignInAsync("markmine");
        var theirs = await _api.SignInAsync("marktheirs");

        var phone = From(Api.SomeAddress());

        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(phone, mine.Login, Password)).StatusCode);

        for (var i = 0; i < Shifter.Application.Features.Auth.Services.LoginThrottle.SharedLimit; i++)
            await KnockAsync(From(Api.SomeAddress()), theirs.Login, "WrongWrong1@");

        phone.DefaultRequestHeaders.Remove("X-Forwarded-For");
        phone.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        Assert.Equal(HttpStatusCode.TooManyRequests, (await KnockAsync(phone, theirs.Login, Password)).StatusCode);
    }

    /// <summary>Two accounts whose logins differ only in case are two accounts here, and signing into one clears nothing for the other.</summary>
    [Fact]
    public async Task Signing_into_a_login_that_differs_in_case_clears_nothing_for_the_other()
    {
        var upper = $"Case{Random.Shared.Next(100_000, 999_999)}";
        var lower = upper.ToLowerInvariant();

        foreach (var login in new[] { upper, lower })
        {
            var made = await _api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/register",
                new { login, password = Password, first_name = "Тест", last_name = "Тестов" },
                Ct);

            Assert.True(made.IsSuccessStatusCode, await made.Content.ReadAsStringAsync(Ct));
        }

        var here = From(Api.SomeAddress());

        for (var i = 0; i < 4; i++) await KnockAsync(here, upper, "WrongWrong1@");

        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(here, lower, Password)).StatusCode);

        await KnockAsync(here, upper, "WrongWrong1@");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await KnockAsync(here, upper, Password)).StatusCode);
    }

    [Fact]
    public async Task A_successful_entry_clears_the_count()
    {
        var signed = await _api.SignInAsync("comeback");
        var client = _api.CreateClient();

        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++)
            {
                var miss = await KnockAsync(client, signed.Login, "WrongWrong1@");

                Assert.Equal(HttpStatusCode.Unauthorized, miss.StatusCode);
            }

            // Eight misses in total by the second round — but never five in a
            // row, because each right password wiped the slate.
            var entry = await KnockAsync(client, signed.Login, Password);

            Assert.Equal(HttpStatusCode.OK, entry.StatusCode);
        }
    }

    [Fact]
    public async Task A_used_reset_link_opens_the_door()
    {
        var signed = await _api.SignInAsync("unlockme");
        var email = $"{signed.Login}@example.test";

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct)).StatusCode);

        var here = From(Api.SomeAddress());

        for (var i = 0; i < 5; i++) await KnockAsync(here, signed.Login, "WrongWrong1@");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await KnockAsync(here, signed.Login, Password)).StatusCode);

        var asked = await _api.CreateClient().PostAsJsonAsync("/shifter/v1/auth/password/forgot", new { email }, Ct);
        var token = (await asked.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("dev_token").GetString();

        var reset = await _api.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/password/reset", new { token, password = "Another1@pass" }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await KnockAsync(here, signed.Login, "Another1@pass")).StatusCode);
    }
}
