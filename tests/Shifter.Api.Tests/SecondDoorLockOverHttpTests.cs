using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

    [Fact]
    public async Task A_backup_code_given_at_once_on_several_processes_lets_exactly_one_in()
    {
        var signed = await _api.SignInAsync("backuponce");

        var setup = await signed.Client.PostAsync("/shifter/v1/auth/2fa/setup", null);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("secret").GetString()!;

        var enabled = await signed.Client.PostAsJsonAsync("/shifter/v1/auth/2fa/enable", new { code = CodeFor(secret) });
        var backups = (await enabled.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("backup_codes").EnumerateArray().Select(code => code.GetString()!).ToArray();

        // Each sign-in on its own process, each with its own ticket, all
        // offering the same backup code at the same moment. The muster holds
        // each one at the point where it gives up its ticket until all have
        // read the account, so none of them can have seen another's answer.
        const int Racers = 4;
        var muster = new Muster(Racers);
        var hosts = Enumerable.Range(0, Racers)
            .Select(_ => _api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<ShifterDbContext>(options => options.AddInterceptors(muster)))))
            .ToArray();

        try
        {
            var clients = hosts.Select(host => host.CreateClient()).ToArray();
            var tickets = new string[Racers];

            for (var i = 0; i < Racers; i++)
            {
                var challenge = await clients[i].PostAsJsonAsync(
                    "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password });

                tickets[i] = (await challenge.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ticket").GetString()!;
            }

            muster.Armed = true;

            var answers = await Task.WhenAll(Enumerable.Range(0, Racers).Select(i =>
                clients[i].PostAsJsonAsync("/shifter/v1/auth/user/login/2fa", new { ticket = tickets[i], code = backups[0] })));

            Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.OK);

            var refused = answers.Where(answer => answer.StatusCode != HttpStatusCode.OK).ToArray();

            Assert.Equal(Racers - 1, refused.Length);

            foreach (var answer in refused)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
                Assert.Equal("auth.code", (await answer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }

            // Struck off for good, and only that one: the others still open
            // the door, and a turned-away sign-in kept its ticket for them.
            var loser = Array.FindIndex(answers, answer => answer.StatusCode != HttpStatusCode.OK);

            var spent = await clients[loser].PostAsJsonAsync(
                "/shifter/v1/auth/user/login/2fa", new { ticket = tickets[loser], code = backups[0] });

            Assert.Equal(HttpStatusCode.Unauthorized, spent.StatusCode);

            var next = await clients[loser].PostAsJsonAsync(
                "/shifter/v1/auth/user/login/2fa", new { ticket = tickets[loser], code = backups[1] });

            Assert.Equal(HttpStatusCode.OK, next.StatusCode);
            Assert.Equal(Racers - 2, await TicketsAsync(signed.Login));
        }
        finally
        {
            foreach (var host in hosts) await host.DisposeAsync();
        }
    }

    /// <summary>Holds the statement that spends a sign-in ticket until as many requests as asked for have reached it, then lets them all go.</summary>
    private sealed class Muster(int count) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public volatile bool Armed;

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed
                && command.CommandText.Contains("DELETE", StringComparison.Ordinal)
                && command.CommandText.Contains("\"TicketHash\" =", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _arrived) == count) _all.TrySetResult();

                await _all.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }

            return result;
        }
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
