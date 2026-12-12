using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Application.Features.Auth.Services;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

using static Shifter.Api.Tests.Sessions;

namespace Shifter.Api.Tests;

/// <summary>
/// An account removed after a request has read it and before the request
/// writes a row of the account's own: the request is answered as any request
/// from an account that is gone, with the code that says so.
/// </summary>
[Collection("api")]
public sealed class AccountGoneMidWriteOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Has the database remove the account at the very moment the next row of
    /// <paramref name="table"/> for it is written, which is the race with a
    /// deletion made certain: the row's key to the account then finds nobody.
    /// Only that account's rows set it off, and it is taken away when disposed.
    /// The removal goes back with the write the database refuses, so what a
    /// test can read is the answer, not the account's absence.
    /// </summary>
    public static async Task<IAsyncDisposable> GoesAsItWritesAsync(WebApplicationFactory<Program> host, string table, int userId)
    {
        var name = $"gone_{table.ToLowerInvariant()}_{userId}";

        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

            await db.Database.ExecuteSqlRawAsync(
                $$"""
                CREATE FUNCTION {{name}}() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    DELETE FROM "Users" WHERE "Id" = NEW."UserId";
                    RETURN NEW;
                END $$;
                CREATE TRIGGER {{name}} BEFORE INSERT ON "{{table}}"
                    FOR EACH ROW WHEN (NEW."UserId" = {{userId}}) EXECUTE FUNCTION {{name}}();
                """,
                Ct);
        }

        return new Undo(host, table, name);
    }

    private sealed class Undo(WebApplicationFactory<Program> host, string table, string name) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            using var scope = host.Services.CreateScope();

            await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database.ExecuteSqlRawAsync(
                $"""DROP TRIGGER IF EXISTS {name} ON "{table}"; DROP FUNCTION IF EXISTS {name}();""");
        }
    }

    private async Task<int> IdOfAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct);
    }

    private static async Task AssertGoneAsync(HttpResponseMessage answer)
    {
        var body = await answer.Content.ReadAsStringAsync(Ct);

        Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{(int)answer.StatusCode} {body}");
        Assert.Equal(ErrorCodes.AuthNoAccount, JsonDocument.Parse(body).RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_password_sign_in_of_an_account_removed_before_its_session_is_written_is_told_the_account_is_gone()
    {
        var login = await RegisterAsync(api, "gonesignin");
        var id = await IdOfAsync(login);

        await using (await GoesAsItWritesAsync(api, "Tokens", id))
        {
            await AssertGoneAsync(await api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login, password = Password }, Ct));
        }
    }

    [Fact]
    public async Task A_renewal_of_an_account_removed_before_the_next_session_is_written_is_told_the_account_is_gone()
    {
        var login = await RegisterAsync(api, "gonerenew");
        var pair = await EnterAsync(api, login);
        var id = await IdOfAsync(login);

        await using (await GoesAsItWritesAsync(api, "Tokens", id))
        {
            await AssertGoneAsync(await api.RefreshAsync(pair.Refresh));
        }
    }

    [Fact]
    public async Task A_password_half_of_an_account_removed_before_its_ticket_is_written_is_told_the_account_is_gone()
    {
        var signed = await api.SignInAsync("goneticket");

        var setup = await signed.Client.PostAsync("/shifter/v1/auth/2fa/setup", null, Ct);
        var secret = (await setup.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("secret").GetString()!;

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PostAsJsonAsync(
                "/shifter/v1/auth/2fa/enable",
                new { code = Totp.Compute(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30) },
                Ct)).StatusCode);

        var id = await IdOfAsync(signed.Login);

        await using (await GoesAsItWritesAsync(api, "SignInTickets", id))
        {
            await AssertGoneAsync(await api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login = signed.Login, password = Password }, Ct));
        }
    }

    [Fact]
    public async Task A_photo_count_for_an_account_removed_before_it_is_written_says_the_account_is_gone()
    {
        var id = await IdOfAsync(await RegisterAsync(api, "gonephoto"));

        await using (await GoesAsItWritesAsync(api, "PhotoReadings", id))
        {
            using var scope = api.Services.CreateScope();

            var refused = await Assert.ThrowsAsync<UnauthorizedException>(() => scope.ServiceProvider
                .GetRequiredService<IPhotoReadingCount>()
                .TakeAsync(id, DateOnly.FromDateTime(DateTime.UtcNow), 5, Ct));

            Assert.Equal(ErrorCodes.AuthNoAccount, refused.Code);
        }
    }
}
