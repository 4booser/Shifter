using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The calendar subscription: a secret link that hands one person's shifts to whoever holds it, and to nobody once it is changed or switched off.</summary>
[Collection("api")]
public sealed class FeedOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> IssueAsync(HttpClient owner)
    {
        var issued = await owner.PostAsync("/shifter/v1/feed", null, Ct);

        Assert.Equal(HttpStatusCode.OK, issued.StatusCode);

        return (await issued.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("token").GetString()!;
    }

    private Task<HttpResponseMessage> ReadAsync(string token) =>
        api.CreateClient().GetAsync($"/feed/{token}.ics", Ct);

    [Fact]
    public async Task The_link_gives_the_calendar_and_its_owner_sees_the_same_link()
    {
        var (owner, _) = await api.SignInAsync("feedown");
        var token = await IssueAsync(owner);

        var read = await ReadAsync(token);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("text/calendar", read.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("BEGIN:VCALENDAR", await read.Content.ReadAsStringAsync(Ct));

        var current = await owner.GetFromJsonAsync<JsonElement>("/shifter/v1/feed", Ct);

        Assert.Equal(token, current.GetProperty("token").GetString());
    }

    [Fact]
    public async Task A_new_link_retires_the_old_one()
    {
        var (owner, _) = await api.SignInAsync("feedrot");
        var old = await IssueAsync(owner);
        var fresh = await IssueAsync(owner);

        Assert.NotEqual(old, fresh);
        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(old)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReadAsync(fresh)).StatusCode);
    }

    [Fact]
    public async Task A_switched_off_link_answers_nothing()
    {
        var (owner, _) = await api.SignInAsync("feedoff");
        var token = await IssueAsync(owner);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync("/shifter/v1/feed", Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);

        var current = await owner.GetFromJsonAsync<JsonElement>("/shifter/v1/feed", Ct);

        Assert.Equal(JsonValueKind.Null, current.GetProperty("token").ValueKind);
    }

    [Theory]
    [InlineData("made-up")]
    [InlineData("too-short")]
    [InlineData("too-long")]
    public async Task A_link_nobody_was_given_answers_nothing(string which)
    {
        string token = which switch
        {
            "too-short" => "abc",
            "too-long" => new string('a', 65),
            _ => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray()),
        };

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);
    }

    [Fact]
    public async Task The_link_of_an_inactive_account_answers_nothing()
    {
        var (owner, login) = await api.SignInAsync("feedidle");
        var token = await IssueAsync(owner);

        using (var scope = api.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Users
                .Where(user => user.Login == login)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.IsActive, false), Ct);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ReadAsync(token)).StatusCode);
    }
}
