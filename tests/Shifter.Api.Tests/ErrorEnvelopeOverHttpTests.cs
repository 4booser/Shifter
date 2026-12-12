using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// Every refusal under /shifter/ is the one body, {status, error, code, message}, whoever refuses: the bearer check,
/// the limiter, the routing, the reading of the body, or a handler. The code is what a client says it by.
/// </summary>
[Collection("api")]
public sealed class ErrorEnvelopeOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The body, holding all four fields, with the status it was sent under.</summary>
    private static async Task<JsonElement> EnvelopeAsync(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {text}");
        Assert.StartsWith("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = JsonDocument.Parse(text).RootElement.Clone();

        Assert.Equal((int)status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("error").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.True(body.TryGetProperty("code", out var given), text);
        Assert.Equal(code, given.ValueKind == JsonValueKind.Null ? null : given.GetString());

        return body;
    }

    [Fact]
    public async Task Without_a_token()
    {
        var body = await EnvelopeAsync(
            await api.CreateClient().GetAsync("/shifter/v1/gigs/mine", Ct), HttpStatusCode.Unauthorized, "auth.required");

        Assert.Equal("Unauthorized", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task At_an_address_the_api_does_not_have()
    {
        var (client, _) = await api.SignInAsync("env-nowhere");

        await EnvelopeAsync(await client.GetAsync("/shifter/v1/nope", Ct), HttpStatusCode.NotFound, "route.unknown");

        // Asked without a token too: nothing is there to sign in to.
        await EnvelopeAsync(await api.CreateClient().GetAsync("/shifter/v1/nope", Ct), HttpStatusCode.NotFound, "route.unknown");
    }

    [Fact]
    public async Task With_a_method_the_address_does_not_take()
    {
        var (client, _) = await api.SignInAsync("env-method");

        var body = await EnvelopeAsync(
            await client.DeleteAsync("/shifter/v1/gigs/mine", Ct), HttpStatusCode.MethodNotAllowed, "route.method");

        Assert.Equal("Method Not Allowed", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_bare_refusal_from_a_controller()
    {
        // A photo's address that names nothing: the controller answers with a
        // status alone, and the body is put around it.
        await EnvelopeAsync(
            await api.CreateClient().GetAsync($"/shifter/v1/gigs/photos/{new string('0', 32)}", Ct),
            HttpStatusCode.NotFound,
            "request.not_found");
    }

    [Fact]
    public async Task Turned_away_by_the_limiter()
    {
        await using var host = api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimits:ApiBurst", "1");
            builder.UseSetting("RateLimits:ApiPerPeriod", "1");
        });

        var stranger = host.CreateClient();
        HttpResponseMessage? refused = null;

        for (var i = 0; i < 6 && refused is null; i++)
        {
            var response = await stranger.GetAsync("/shifter/v1/gigs/mine", Ct);

            if (response.StatusCode == HttpStatusCode.TooManyRequests) refused = response;
        }

        Assert.NotNull(refused);

        var body = await EnvelopeAsync(refused!, HttpStatusCode.TooManyRequests, "rate.limited");

        Assert.Equal("Too Many Requests", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Refused_by_a_handler_with_a_code_of_its_own()
    {
        var (owner, _) = await api.SignInAsync("env-owner");
        var (member, _) = await api.SignInAsync("env-member");

        var team = JsonDocument.Parse(await (await owner.PostAsJsonAsync("/shifter/v1/teams", new { name = "Кухня" }, Ct))
            .Content.ReadAsStringAsync(Ct)).RootElement.Clone();

        var joined = await member.PostAsJsonAsync("/shifter/v1/teams/join", new
        {
            invite_code = team.GetProperty("invite_code").GetString(),
            display_name = "Повар",
        }, Ct);

        Assert.True(joined.IsSuccessStatusCode, await joined.Content.ReadAsStringAsync(Ct));

        // Only the owner hands out a new code.
        await EnvelopeAsync(
            await member.PostAsync($"/shifter/v1/teams/{team.GetProperty("id").GetInt32()}/code", null, Ct),
            HttpStatusCode.Forbidden,
            "team.owner_only");

        // And a code that names no team.
        await EnvelopeAsync(
            await member.PostAsJsonAsync("/shifter/v1/teams/join", new { invite_code = "ZZZZZZ", display_name = "Я" }, Ct),
            HttpStatusCode.NotFound,
            "team.code_unknown");
    }

    [Fact]
    public async Task Registering_a_login_somebody_has()
    {
        var (_, login) = await api.SignInAsync("env-taken");

        await EnvelopeAsync(
            await api.CreateClient().PostAsJsonAsync(
                "/shifter/v1/auth/user/register",
                new { login, password = "Integration1@x", first_name = "Тест", last_name = "Тестов" },
                Ct),
            HttpStatusCode.Conflict,
            "auth.login_taken");
    }

    /// <summary>A body cut off halfway, which used to reach the handler as nothing and fail there as the server's own
    /// fault on most of these, and as a refusal about a title nobody left out on the roster.</summary>
    [Theory]
    // The roster's body is optional, so an empty one is its handler's to
    // answer, and it does: a roster needs a title.
    [InlineData("/shifter/v1/rosters", false)]
    [InlineData("/shifter/v1/locations", true)]
    [InlineData("/shifter/v1/gigs", true)]
    [InlineData("/shifter/v1/shifts", true)]
    [InlineData("/shifter/v1/payouts", true)]
    [InlineData("/shifter/v1/webhooks", true)]
    [InlineData("/shifter/v1/teams", true)]
    public async Task A_body_that_is_not_json(string path, bool required)
    {
        var (client, _) = await api.SignInAsync("env-broken");

        await EnvelopeAsync(
            await client.PostAsync(path, new StringContent("{bad", Encoding.UTF8, "application/json"), Ct),
            HttpStatusCode.BadRequest,
            "request.malformed");

        if (!required) return;

        // Nothing at all where a body is required.
        await EnvelopeAsync(
            await client.PostAsync(path, new StringContent("", Encoding.UTF8, "application/json"), Ct),
            HttpStatusCode.BadRequest,
            "request.malformed");
    }

    [Fact]
    public async Task A_field_of_the_wrong_kind()
    {
        var (client, _) = await api.SignInAsync("env-kind");

        await EnvelopeAsync(
            await client.PostAsJsonAsync("/shifter/v1/teams", new { name = new[] { 1, 2 } }, Ct),
            HttpStatusCode.BadRequest,
            "request.malformed");
    }
}
