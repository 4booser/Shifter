using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Google.Apis.Auth;

using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Shifter.Application.Features.Auth.Services;

using Xunit;

using static Shifter.Api.Tests.Sessions;

namespace Shifter.Api.Tests;

/// <summary>Signing in with Google, with Google itself stood in for: a credential here is "ok:subject:email" or anything else, which Google would refuse.</summary>
[Collection("api")]
public sealed class GoogleSignInOverHttpTests(Api api)
{
    private sealed class StandIn : IGoogleCredentials
    {
        public Task<GoogleJsonWebSignature.Payload> ValidateAsync(string credential, string[] audiences)
        {
            string[] parts = credential.Split(':');

            if (parts.Length != 3 || parts[0] != "ok" || audiences.Length == 0)
                throw new InvalidJwtException("JWT invalid, unable to verify signature.");

            return Task.FromResult(new GoogleJsonWebSignature.Payload
            {
                Subject = parts[1],
                Email = parts[2],
                GivenName = "Гугл",
                FamilyName = "Тестов",
            });
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(Api api) =>
        api.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGoogleCredentials>();
            services.AddSingleton<IGoogleCredentials, StandIn>();
        }));

    private static Task<HttpResponseMessage> GoogleAsync(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string credential)
        => host.CreateClient().PostAsJsonAsync("/shifter/v1/auth/google", new { credential }, Ct);

    private static async Task<int> WhoAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, HttpResponseMessage signedIn)
    {
        Assert.True(signedIn.StatusCode == HttpStatusCode.OK, await signedIn.Content.ReadAsStringAsync(Ct));

        var pair = await PairAsync(signedIn);
        var me = await host.As(pair.Access).GetFromJsonAsync<JsonElement>("/shifter/v1/auth/me", Ct);

        return me.GetProperty("id").GetInt32();
    }

    private static string Subject() => $"g{Random.Shared.NextInt64(1_000_000_000, 9_999_999_999)}";

    [Fact]
    public async Task A_new_google_account_is_created_and_the_same_one_signs_back_into_it()
    {
        await using var host = Host(api);

        string subject = Subject();
        string email = $"{subject}@gmail.test";

        int created = await WhoAsync(host, await GoogleAsync(host, $"ok:{subject}:{email}"));
        int again = await WhoAsync(host, await GoogleAsync(host, $"ok:{subject}:{email}"));

        Assert.Equal(created, again);

        var profile = await host.As((await PairAsync(await GoogleAsync(host, $"ok:{subject}:{email}"))).Access)
            .GetFromJsonAsync<JsonElement>("/shifter/v1/account", Ct);

        Assert.True(profile.GetProperty("google_linked").GetBoolean());
        Assert.False(profile.GetProperty("has_password").GetBoolean());
    }

    /// <summary>An address is no proof of who owns an account here: nothing links accounts by email, so a Google account with the same address as a password account gets one of its own.</summary>
    [Fact]
    public async Task A_google_account_with_the_address_of_a_password_account_does_not_enter_it()
    {
        await using var host = Host(api);

        var signed = await api.SignInAsync("samemail");
        string email = $"{signed.Login}@example.test";

        Assert.Equal(
            HttpStatusCode.OK,
            (await signed.Client.PutAsJsonAsync("/shifter/v1/account/avatar/email", new { email }, Ct)).StatusCode);

        var mine = await signed.Client.GetFromJsonAsync<JsonElement>("/shifter/v1/auth/me", Ct);

        int google = await WhoAsync(host, await GoogleAsync(host, $"ok:{Subject()}:{email}"));

        Assert.NotEqual(mine.GetProperty("id").GetInt32(), google);
    }

    [Fact]
    public async Task A_credential_google_would_refuse_gets_401()
    {
        await using var host = Host(api);

        var refused = await GoogleAsync(host, "expired-or-forged");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(
            "Google sign-in could not be verified.",
            (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("message").GetString());

        Assert.Equal(HttpStatusCode.BadRequest, (await GoogleAsync(host, "")).StatusCode);
    }
}
