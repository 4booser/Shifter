using System.Net;
using System.Net.Http.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A phone's push token over real HTTP. The row follows the token to another account only for the same installation: the secret the app made once comes with it.</summary>
[Collection("api")]
public sealed class PushDeviceOverHttpTests(Api api)
{
    private const string Device = "/shifter/v1/push/device";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewToken() => $"ExponentPushToken[{Guid.NewGuid():N}]";

    private static string NewSecret() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()) + "0123456789abcdef";

    private static Task<HttpResponseMessage> RegisterAsync(HttpClient client, string token, string? secret, string zone = "Europe/Warsaw")
        => client.PostAsJsonAsync(
            Device,
            new { token, platform = "ios", language = "ru", time_zone = zone, notify_at = "20:30", install_secret = secret },
            Ct);

    private async Task<string?> OwnerAsync(string token)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().DeviceTokens
            .Where(device => device.Token == token)
            .Select(device => device.User!.Login)
            .SingleOrDefaultAsync(Ct);
    }

    [Fact]
    public async Task Another_account_without_the_installation_s_secret_is_refused_and_learns_nothing()
    {
        var owner = await api.SignInAsync("pushowner");
        var other = await api.SignInAsync("pushother");
        string token = NewToken();

        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(owner.Client, token, NewSecret())).StatusCode);

        foreach (string? presented in new[] { null, NewSecret() })
        {
            var refused = await RegisterAsync(other.Client, token, presented, zone: "Asia/Tokyo");
            string body = await refused.Content.ReadAsStringAsync(Ct);

            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.DoesNotContain("Europe/Warsaw", body);
            Assert.DoesNotContain("20:30", body);
            Assert.Equal(owner.Login, await OwnerAsync(token));
        }

        // And the phone's settings are the owner's still, not the ones the
        // refused request carried.
        var again = await owner.Client.PostAsJsonAsync(Device, new { token }, Ct);

        Assert.Equal("Europe/Warsaw", (await again.Content.ReadFromJsonAsync<Dictionary<string, object>>(Ct))!["time_zone"].ToString());
    }

    [Fact]
    public async Task The_same_installation_signed_into_another_account_moves_the_token()
    {
        var before = await api.SignInAsync("pushbefore");
        var after = await api.SignInAsync("pushafter");
        string token = NewToken();
        string secret = NewSecret();

        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(before.Client, token, secret)).StatusCode);

        var moved = await RegisterAsync(after.Client, token, secret);

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(after.Login, await OwnerAsync(token));

        // Moved for good: the account before is the other one now.
        Assert.Equal(HttpStatusCode.Conflict, (await RegisterAsync(before.Client, token, null)).StatusCode);
        Assert.Equal(after.Login, await OwnerAsync(token));
    }

    [Fact]
    public async Task A_row_without_a_secret_that_moved_binds_none_and_can_be_taken_back()
    {
        var first = await api.SignInAsync("pushlegacy");
        var second = await api.SignInAsync("pushclaims");
        string token = NewToken();
        string secret = NewSecret();

        // An app from before secrets registers, and again, as it always has.
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(first.Client, token, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(first.Client, token, null)).StatusCode);

        // The row has no secret, so it moves as it did before, but nothing
        // about the move says whose phone it is: the secret that came with it
        // is not kept, and neither is the one its new account sends next.
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(second.Client, token, secret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(second.Client, token, secret)).StatusCode);
        Assert.Equal(second.Login, await OwnerAsync(token));

        // So the account it came from takes it back, with its old app or its
        // new one.
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(first.Client, token, null)).StatusCode);
        Assert.Equal(first.Login, await OwnerAsync(token));
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(second.Client, token, secret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(first.Client, token, NewSecret())).StatusCode);
        Assert.Equal(first.Login, await OwnerAsync(token));
    }

    [Fact]
    public async Task The_owner_s_own_app_binds_its_secret_to_a_row_that_had_none()
    {
        var owner = await api.SignInAsync("pushbinds");
        var other = await api.SignInAsync("pushlater");
        string token = NewToken();

        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(owner.Client, token, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(owner.Client, token, NewSecret())).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await RegisterAsync(other.Client, token, NewSecret())).StatusCode);
        Assert.Equal(owner.Login, await OwnerAsync(token));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef!")]
    public async Task A_secret_no_installation_would_make_is_refused(string secret)
    {
        var owner = await api.SignInAsync("pushodd");
        string token = NewToken();

        Assert.Equal(HttpStatusCode.BadRequest, (await RegisterAsync(owner.Client, token, secret)).StatusCode);
        Assert.Null(await OwnerAsync(token));
    }

    [Fact]
    public async Task A_phone_is_forgotten_by_a_token_in_the_body_and_only_by_its_owner()
    {
        var owner = await api.SignInAsync("pushforget");
        var other = await api.SignInAsync("pushstranger");
        string token = NewToken();

        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(owner.Client, token, NewSecret())).StatusCode);

        async Task<HttpStatusCode> ForgetAsync(HttpClient client)
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, Device) { Content = JsonContent.Create(new { token }) };

            return (await client.SendAsync(request, Ct)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.NoContent, await ForgetAsync(other.Client));
        Assert.Equal(owner.Login, await OwnerAsync(token));

        Assert.Equal(HttpStatusCode.NoContent, await ForgetAsync(owner.Client));
        Assert.Null(await OwnerAsync(token));

        // The token is no longer an address of its own.
        Assert.Equal(HttpStatusCode.OK, (await RegisterAsync(owner.Client, token, NewSecret())).StatusCode);

        var path = await owner.Client.DeleteAsync($"{Device}/{Uri.EscapeDataString(token)}", Ct);

        Assert.False(path.IsSuccessStatusCode);
        Assert.Equal(owner.Login, await OwnerAsync(token));
    }
}
