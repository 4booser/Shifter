using System.Net.Http.Json;
using System.Text.Json;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>An event sent again: a write held without a network can reach the server, lose its answer on the way back and go a second time. Under the name the client gave it, it is made once.</summary>
[Collection("api")]
public sealed class EventRepeatsOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Day = "2031-08-14";

    private static object Body(Guid? clientId, string name = "Стоматолог") => new
    {
        name,
        symbol = (string?)null,
        colour = "#64748b",
        start_date = Day,
        end_date = Day,
        start_time = (string?)null,
        end_time = (string?)null,
        note = (string?)null,
        kind = "ordinary",
        cost = 300,
        client_id = clientId,
    };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<JsonElement[]> EventsAsync(HttpClient client)
        => (await ReadAsync(await client.GetAsync($"/shifter/v1/events?from={Day}&to={Day}", Ct)))
            .EnumerateArray().ToArray();

    [Fact]
    public async Task Sent_twice_under_one_name_it_is_made_once_and_both_answers_name_it()
    {
        var (client, _) = await api.SignInAsync("eventonce");
        var key = Guid.NewGuid();

        var first = await ReadAsync(await client.PostAsJsonAsync("/shifter/v1/events", Body(key), Ct));
        var again = await ReadAsync(await client.PostAsJsonAsync("/shifter/v1/events", Body(key), Ct));

        Assert.Equal(first.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        Assert.Single(await EventsAsync(client));
    }

    [Fact]
    public async Task Sent_twice_at_the_same_moment_it_is_still_made_once()
    {
        var (client, _) = await api.SignInAsync("eventvolley");
        var key = Guid.NewGuid();

        var answers = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(_ => client.PostAsJsonAsync("/shifter/v1/events", Body(key), Ct)));

        var ids = new HashSet<int>();

        foreach (var answer in answers) ids.Add((await ReadAsync(answer)).GetProperty("id").GetInt32());

        Assert.Single(ids);
        Assert.Single(await EventsAsync(client));
    }

    [Fact]
    public async Task Without_a_name_every_send_makes_an_event_as_before()
    {
        var (client, _) = await api.SignInAsync("eventplain");

        await ReadAsync(await client.PostAsJsonAsync("/shifter/v1/events", Body(null), Ct));
        await ReadAsync(await client.PostAsJsonAsync("/shifter/v1/events", Body(null), Ct));

        Assert.Equal(2, (await EventsAsync(client)).Length);
    }

    [Fact]
    public async Task One_account_s_name_for_an_event_is_nothing_to_another()
    {
        var (mine, _) = await api.SignInAsync("eventmine");
        var (theirs, _) = await api.SignInAsync("eventtheirs");
        var key = Guid.NewGuid();

        var made = await ReadAsync(await mine.PostAsJsonAsync("/shifter/v1/events", Body(key), Ct));
        var other = await ReadAsync(await theirs.PostAsJsonAsync("/shifter/v1/events", Body(key, "Английский"), Ct));

        Assert.NotEqual(made.GetProperty("id").GetInt32(), other.GetProperty("id").GetInt32());
        Assert.Equal("Английский", other.GetProperty("name").GetString());
        Assert.Single(await EventsAsync(theirs));
    }
}
