using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The words a person reads at the worst moment now travel with a machine name, so each client can say them in…</summary>
[Collection("api")]
public sealed class ErrorCodesOverHttpTests
{
    private readonly Api _api;

    public ErrorCodesOverHttpTests(Api api)
    {
        _api = api;
    }

    [Fact]
    public async Task A_wrong_password_answers_with_its_code()
    {
        var signed = await _api.SignInAsync("coded");
        var anonymous = _api.CreateClient();

        var miss = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login = signed.Login, password = "WrongWrong1@" });
        var body = await miss.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("auth.invalid", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_shut_door_answers_auth_locked()
    {
        var signed = await _api.SignInAsync("codedlock");
        var anonymous = _api.CreateClient();

        for (var i = 0; i < 5; i++)
            await anonymous.PostAsJsonAsync(
                "/shifter/v1/auth/user/login", new { login = signed.Login, password = "WrongWrong1@" });

        var shut = await anonymous.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login = signed.Login, password = "WrongWrong1@" });
        var body = await shut.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("auth.locked", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_wrong_current_password_answers_auth_current()
    {
        var signed = await _api.SignInAsync("codedpw");

        var miss = await signed.Client.PutAsJsonAsync(
            "/shifter/v1/account/password",
            new { current_password = "NotItAtAll1@", new_password = "Fresh1@xxxx" });
        var body = await miss.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("auth.current", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_field_refused_by_a_rule_shared_with_others_answers_the_shared_code()
    {
        var (signed, _) = await _api.SignInAsync("codedfield");

        var refused = await signed.PostAsJsonAsync("/shifter/v1/locations", new { name = " " });
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.Equal("Name is empty.", body.GetProperty("message").GetString());
        Assert.Equal("field.required", body.GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/shifter/v1/locations/2147483000", "location.missing")]
    [InlineData("/shifter/v1/rosters/2147483000", "roster.missing")]
    public async Task Something_that_is_not_there_answers_with_what_it_was(string address, string code)
    {
        var (signed, _) = await _api.SignInAsync("codedgone");

        var gone = await signed.DeleteAsync(address);
        var body = await gone.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(404, body.GetProperty("status").GetInt32());
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_shift_template_refused_by_the_rule_the_import_shares_carries_its_code()
    {
        var (signed, _) = await _api.SignInAsync("codedshift");

        var refused = await signed.PostAsJsonAsync("/shifter/v1/shifts", new
        {
            name = "Bar",
            start_time = "09:00",
            end_time = "09:00",
            salary_period = "hour",
            salary_amount = 10m,
            break_minutes = 0,
        });
        var body = await refused.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(400, body.GetProperty("status").GetInt32());
        Assert.Equal("Start and end time must differ.", body.GetProperty("message").GetString());
        Assert.Equal("time.same", body.GetProperty("code").GetString());
    }
}
