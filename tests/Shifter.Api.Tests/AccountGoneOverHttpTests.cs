using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Auth.Services;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

using static Shifter.Api.Tests.Sessions;

namespace Shifter.Api.Tests;

/// <summary>What is left of an account after it goes: no access token of it is let in anywhere, and nothing of its sign-ins stays in the token database.</summary>
[Collection("api")]
public sealed class AccountGoneOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> IdOfAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
            .Where(user => user.Login == login)
            .Select(user => user.Id)
            .SingleAsync(Ct);
    }

    private async Task<int> TokenRowsAsync(int userId)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<TokensDbContext>().Tokens
            .CountAsync(token => token.UserId == userId, Ct);
    }

    [Fact]
    public async Task Another_device_of_a_deleted_account_is_turned_away_everywhere()
    {
        var login = await RegisterAsync(api, "goneacc");
        var phone = await EnterAsync(api, login);
        var laptop = await EnterAsync(api, login);
        var id = await IdOfAsync(login);

        // Seen live first, so a remembered answer is what has to give way.
        Assert.Equal(HttpStatusCode.OK, await api.ProfileAsync(laptop.Access));

        using var delete = new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
        {
            Content = JsonContent.Create(new { password = Password, confirm_login = login }),
        };

        Assert.Equal(HttpStatusCode.NoContent, (await api.As(phone.Access).SendAsync(delete, Ct)).StatusCode);

        var client = api.As(laptop.Access);
        var day = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");

        (string What, Func<Task<HttpResponseMessage>> Ask)[] everywhere =
        [
            ("GET /account", () => client.GetAsync("/shifter/v1/account", Ct)),
            ("GET /rosters", () => client.GetAsync("/shifter/v1/rosters", Ct)),
            ("POST /rosters", () => client.PostAsJsonAsync("/shifter/v1/rosters", new { name = "Бар" }, Ct)),
            ("GET /days", () => client.GetAsync($"/shifter/v1/days?from={day}&to={day}", Ct)),
            ("PUT /days", () => client.PutAsJsonAsync($"/shifter/v1/days/{day}", new { shifts = Array.Empty<object>(), sales = Array.Empty<object>(), tips = 0m }, Ct)),
            ("GET /webhooks", () => client.GetAsync("/shifter/v1/webhooks", Ct)),
            ("POST /webhooks", () => client.PostAsJsonAsync("/shifter/v1/webhooks", new { name = "Касса" }, Ct)),
            ("GET /feed", () => client.GetAsync("/shifter/v1/feed", Ct)),
            ("POST /feed", () => client.PostAsync("/shifter/v1/feed", null, Ct)),
            ("PUT /auth/goal", () => client.PutAsJsonAsync("/shifter/v1/auth/goal", new { monthly_goal = 1000m }, Ct)),
            ("POST /telegram/link-code", () => client.PostAsync("/shifter/v1/telegram/link-code", null, Ct)),
        ];

        foreach (var (what, ask) in everywhere)
        {
            var answer = await ask();
            var body = await answer.Content.ReadAsStringAsync(Ct);

            Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{what}: {(int)answer.StatusCode} {body}");
            Assert.Equal(
                "This account no longer exists.",
                JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.RefreshAsync(laptop.Refresh)).StatusCode);

        // And nothing of the sign-ins is left: which device, and when.
        Assert.Equal(0, await TokenRowsAsync(id));
    }

    [Fact]
    public async Task A_swept_demonstration_leaves_no_token_rows()
    {
        var client = api.CreateClient();

        client.DefaultRequestHeaders.Add("X-Forwarded-For", Api.SomeAddress());

        var started = await client.PostAsync("/shifter/v1/demo", null, Ct);
        var pair = await PairAsync(started);

        var me = await api.As(pair.Access).GetFromJsonAsync<JsonElement>("/shifter/v1/auth/me", Ct);
        int id = me.GetProperty("id").GetInt32();

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

            await db.Users
                .Where(user => user.Id == id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.DemoUntil, DateTime.UtcNow.AddDays(-1)), Ct);
        }

        Assert.True(await TokenRowsAsync(id) > 0);

        // The hourly sweep takes yesterday's, whether or not anybody asks for
        // a new one.
        using (var scope = api.Services.CreateScope())
        {
            await Shifter.Application.Features.Demo.DemoSweeper.SweepAsync(scope.ServiceProvider, DateTime.UtcNow, Ct);
        }

        Assert.Equal(0, await TokenRowsAsync(id));
        Assert.Equal(HttpStatusCode.Unauthorized, await api.ProfileAsync(pair.Access));
    }

    [Fact]
    public async Task The_daily_sweep_drops_rows_a_month_past_their_expiry_for_everybody()
    {
        var login = await RegisterAsync(api, "sweepme");
        await EnterAsync(api, login);
        var id = await IdOfAsync(login);

        using var scope = api.Services.CreateScope();

        var tokens = scope.ServiceProvider.GetRequiredService<TokensDbContext>();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        // Somebody who was deleted long ago, as far as this database knows:
        // no account in it has this id.
        const int gone = int.MaxValue - 7;

        tokens.Tokens.Add(new JwtToken
        {
            UserId = gone,
            Token = Guid.NewGuid().ToString("N"),
            UserAgent = "Firefox on a phone that is long gone",
            CreatedAt = DateTime.UtcNow.AddDays(-60),
            ExpiresAt = DateTime.UtcNow.AddDays(-40),
        });

        db.PasswordResets.Add(new PasswordReset
        {
            UserId = id,
            TokenHash = Guid.NewGuid().ToString("N"),
            CreatedAt = DateTime.UtcNow.AddDays(-45),
            ExpiresAt = DateTime.UtcNow.AddDays(-45),
        });

        await tokens.SaveChangesAsync(Ct);
        await db.SaveChangesAsync(Ct);

        await SignInSweeper.SweepAsync(scope.ServiceProvider, DateTime.UtcNow, Ct);

        Assert.Equal(0, await TokenRowsAsync(gone));
        Assert.False(await tokens.Tokens.AnyAsync(token => token.ExpiresAt < DateTime.UtcNow.AddDays(-30), Ct));
        Assert.False(await db.PasswordResets.AnyAsync(reset => reset.ExpiresAt < DateTime.UtcNow.AddDays(-30), Ct));

        // A live sign-in is not touched.
        Assert.True(await TokenRowsAsync(id) > 0);
    }
}
