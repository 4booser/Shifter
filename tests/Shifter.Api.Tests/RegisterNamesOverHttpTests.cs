using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A name at sign-up over real HTTP: the first name is required, the surname is not, the way the profile and Google sign-in already have it.</summary>
[Collection("api")]
public sealed class RegisterNamesOverHttpTests(Api api)
{
    private const string Register = "/shifter/v1/auth/user/register";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string NewLogin() => $"names{Random.Shared.Next(100_000, 999_999)}";

    /// <summary>The surname the account reads back about itself after signing up with this body.</summary>
    private async Task<JsonElement> LastNameAfterAsync(object body)
    {
        var client = api.CreateClient();
        var registered = await client.PostAsJsonAsync(Register, body, Ct);

        Assert.True(
            registered.StatusCode == HttpStatusCode.OK,
            $"{(int)registered.StatusCode}: {await registered.Content.ReadAsStringAsync(Ct)}");

        var token = (await registered.Content.ReadFromJsonAsync<JsonElement>(Ct))
            .GetProperty("access_token").GetString();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var profile = await client.GetFromJsonAsync<JsonElement>("/shifter/v1/account", Ct);

        return profile.GetProperty("last_name");
    }

    [Fact]
    public async Task The_readme_example_with_a_null_surname_signs_up()
    {
        var lastName = await LastNameAfterAsync(
            new { first_name = "Аня", last_name = (string?)null, login = NewLogin(), password = "secret123" });

        Assert.Equal(JsonValueKind.Null, lastName.ValueKind);
    }

    [Fact]
    public async Task No_surname_field_at_all_signs_up()
    {
        var lastName = await LastNameAfterAsync(
            new { first_name = "Аня", login = NewLogin(), password = "secret123" });

        Assert.Equal(JsonValueKind.Null, lastName.ValueKind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_surname_is_stored_as_none(string blank)
    {
        var lastName = await LastNameAfterAsync(
            new { first_name = "Аня", last_name = blank, login = NewLogin(), password = "secret123" });

        Assert.Equal(JsonValueKind.Null, lastName.ValueKind);
    }

    [Fact]
    public async Task A_given_surname_is_kept_trimmed()
    {
        var lastName = await LastNameAfterAsync(
            new { first_name = "Аня", last_name = "  Ковальчук ", login = NewLogin(), password = "secret123" });

        Assert.Equal("Ковальчук", lastName.GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Without_a_first_name_it_is_refused(string? first)
    {
        var refused = await api.CreateClient().PostAsJsonAsync(
            Register, new { first_name = first, last_name = "Ковальчук", login = NewLogin(), password = "secret123" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_surname_longer_than_the_profile_takes_is_refused()
    {
        var refused = await api.CreateClient().PostAsJsonAsync(
            Register,
            new { first_name = "Аня", last_name = new string('к', 61), login = NewLogin(), password = "secret123" },
            Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }
}
