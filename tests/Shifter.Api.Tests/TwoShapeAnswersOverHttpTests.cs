using System.Net;
using System.Net.Http.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>
/// The answers that come in a second shape, as they go over the wire: the records that now name them write exactly
/// what the anonymous objects before them wrote, which the clients already read.
/// </summary>
[Collection("api")]
public sealed class TwoShapeAnswersOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Somebody_without_a_seekers_card_reads_an_empty_object()
    {
        var (client, _) = await api.SignInAsync("nocard");

        var response = await client.GetAsync("/shifter/v1/gigs/seeker", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task A_lost_password_for_an_unknown_address_answers_an_empty_object()
    {
        var client = api.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/shifter/v1/auth/password/forgot", new { email = "nobody-here@example.com" }, Ct);

        // No token field holding null: the development token is a second shape, not a field that may be empty.
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("{}", await response.Content.ReadAsStringAsync(Ct));
    }
}
