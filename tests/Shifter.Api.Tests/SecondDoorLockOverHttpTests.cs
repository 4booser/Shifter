using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Auth.Services;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The doors behind the front door.</summary>
[Collection("api")]
public sealed class SecondDoorLockOverHttpTests
{
    private const string Password = "Integration1@x";

    private readonly Api _api;

    public SecondDoorLockOverHttpTests(Api api)
    {
        _api = api;
    }

    private static string CodeFor(string secret) =>
        Totp.Compute(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);

    [Fact]
    public async Task Five_wrong_codes_shut_the_second_door_even_for_the_true_code()
    {
        var signed = await _api.SignInAsync("secondlock");

        var setup = await signed.Client.PostAsync("/shifter/v1/auth/2fa/setup", null);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("secret").GetString()!;

        var enabled = await signed.Client.PostAsJsonAsync(
            "/shifter/v1/auth/2fa/enable", new { code = CodeFor(secret) });

        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        // The password half; it hands over a ticket instead of tokens now.
        var anonymous = _api.CreateClient();
        var challenge = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password });
        var ticket = (await challenge.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;

        for (var i = 0; i < 5; i++)
        {
            var miss = await anonymous.PostAsJsonAsync(
                "/shifter/v1/auth/user/login/2fa", new { ticket, code = "000000" });

            Assert.Equal(HttpStatusCode.Unauthorized, miss.StatusCode);
        }

        var shut = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login/2fa", new { ticket, code = CodeFor(secret) });

        Assert.Equal(HttpStatusCode.TooManyRequests, shut.StatusCode);

        // A fresh ticket does not reopen it: the lock follows the account,
        // not the ticket — or minting tickets would reset the count.
        var again = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password });
        var freshTicket = (await again.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("ticket").GetString()!;
        var stillShut = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login/2fa", new { ticket = freshTicket, code = CodeFor(secret) });

        Assert.Equal(HttpStatusCode.TooManyRequests, stillShut.StatusCode);
    }

    [Fact]
    public async Task A_ticket_given_out_before_a_restart_is_taken_by_another_process_and_only_once()
    {
        var signed = await _api.SignInAsync("ticketmove");

        var setup = await signed.Client.PostAsync("/shifter/v1/auth/2fa/setup", null);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("secret").GetString()!;

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PostAsJsonAsync("/shifter/v1/auth/2fa/enable", new { code = CodeFor(secret) })).StatusCode);

        // The password half on one process, which then goes, as in a deploy.
        string ticket;

        await using (var before = _api.WithWebHostBuilder(_ => { }))
        {
            var challenge = await before.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password });

            ticket = (await challenge.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString()!;
        }

        // Kept where the next process can read it, not in this one's memory:
        // every host in this suite shares one process, so only the table
        // tells a restart that kept the ticket from one that lost it.
        Assert.Equal(1, await TicketsAsync(signed.Login));

        // The code half on the process that came up after it.
        await using var after = _api.WithWebHostBuilder(_ => { });

        var passed = await after.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/user/login/2fa", new { ticket, code = CodeFor(secret) });

        Assert.Equal(HttpStatusCode.OK, passed.StatusCode);

        // And the ticket is spent everywhere: the one beside it refuses it.
        await using var beside = _api.WithWebHostBuilder(_ => { });

        var again = await beside.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/user/login/2fa", new { ticket, code = CodeFor(secret) });

        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
        Assert.Equal("auth.ticket", (await again.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(0, await TicketsAsync(signed.Login));
    }

    private async Task<int> TicketsAsync(string login)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        return await db.SignInTickets.CountAsync(
            ticket => db.Users.Any(user => user.Id == ticket.UserId && user.Login == login));
    }

    [Fact]
    public async Task Guessing_the_current_password_from_a_stolen_token_hits_a_wall()
    {
        var signed = await _api.SignInAsync("oracle");

        for (var i = 0; i < 5; i++)
        {
            var miss = await signed.Client.PutAsJsonAsync(
                "/shifter/v1/account/password",
                new { current_password = $"NotIt{i}aaaa@", new_password = "Fresh1@xxxx" });

            Assert.Equal(HttpStatusCode.Unauthorized, miss.StatusCode);
        }

        var shut = await signed.Client.PutAsJsonAsync(
            "/shifter/v1/account/password",
            new { current_password = Password, new_password = "Fresh1@xxxx" });

        Assert.Equal(HttpStatusCode.TooManyRequests, shut.StatusCode);
    }
}
