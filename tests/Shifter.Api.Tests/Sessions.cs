using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Mvc.Testing;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>Signing in and out by hand, with the tokens in view, for the tests about what a session can do and when it stops.</summary>
public static class Sessions
{
    public const string Password = "Integration1@x";

    public sealed record Pair(string Access, string Refresh);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<string> RegisterAsync(WebApplicationFactory<Program> host, string who)
    {
        var login = $"{who}{Random.Shared.Next(100_000, 999_999)}";

        var registered = await host.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/user/register",
            new { login, password = Password, first_name = "Тест", last_name = "Тестов" },
            Ct);

        Assert.True(registered.IsSuccessStatusCode, $"register: {await registered.Content.ReadAsStringAsync(Ct)}");

        // Registering signs in as well; that session is put away, so every
        // device a test has is one it made on purpose.
        var made = await PairAsync(registered);

        await host.CreateClient().PostAsJsonAsync("/shifter/v1/auth/logout", new { refresh_token = made.Refresh }, Ct);

        return login;
    }

    /// <summary>One more sign-in for the login: another device.</summary>
    public static async Task<Pair> EnterAsync(WebApplicationFactory<Program> host, string login, string password = Password)
    {
        var response = await host.CreateClient().PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login, password }, Ct);

        Assert.True(response.IsSuccessStatusCode, $"login: {await response.Content.ReadAsStringAsync(Ct)}");

        return await PairAsync(response);
    }

    public static async Task<Pair> PairAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);

        return new Pair(
            body.GetProperty("access_token").GetString()!,
            body.GetProperty("refresh_token").GetString()!);
    }

    public static HttpClient As(this WebApplicationFactory<Program> host, string access)
    {
        var client = host.CreateClient();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);

        return client;
    }

    /// <summary>What reading the profile with this access token answers.</summary>
    public static async Task<HttpStatusCode> ProfileAsync(this WebApplicationFactory<Program> host, string access)
        => (await host.As(access).GetAsync("/shifter/v1/account", Ct)).StatusCode;

    public static Task<HttpResponseMessage> RefreshAsync(this WebApplicationFactory<Program> host, string refresh)
        => host.CreateClient().PostAsJsonAsync("/shifter/v1/auth/refresh", new { refresh_token = refresh }, Ct);

    /// <summary>A renewal named with the client's own attempt, as the phone names both offers of one renewal.</summary>
    public static Task<HttpResponseMessage> RefreshAsync(this WebApplicationFactory<Program> host, string refresh, string attempt)
        => host.CreateClient().PostAsJsonAsync("/shifter/v1/auth/refresh", new { refresh_token = refresh, attempt }, Ct);
}
