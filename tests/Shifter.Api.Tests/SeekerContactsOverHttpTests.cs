using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The board of people looking for work is a list of who they are. How to reach one of them is asked for card by card, by an account with somebody behind it, a limited number of times an hour, and each asking is written down.</summary>
[Collection("api")]
public sealed class SeekerContactsOverHttpTests(Api api)
{
    private const string Phone = "+380 67 000 11 22";
    private const string Telegram = "@looking_for_work";

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    /// <summary>Somebody with a card on the board, in a city of their own so that a test reads its own card and nobody else's.</summary>
    private async Task<(HttpClient Client, int CardId, int UserId, string City, string Login)> LookingAsync(
        string who, bool active = true)
    {
        var (client, login) = await api.SignInAsync(who);
        string city = $"Місто{Random.Shared.Next(100_000, 999_999)}";

        var card = await Read(await client.PutAsJsonAsync("/shifter/v1/gigs/seeker", new
        {
            categories = new[] { "bartender" },
            employment = "any",
            city,
            about = "Три года за баром.",
            availability = "пт–вс вечера",
            pay_amount = (decimal?)null,
            pay_period = (string?)null,
            phone = Phone,
            telegram = Telegram,
            is_active = active,
        }));

        return (client, card.GetProperty("id").GetInt32(), card.GetProperty("user_id").GetInt32(), city, login);
    }

    private static async Task<JsonElement> CardOnTheBoardAsync(HttpClient reader, string city, int cardId)
    {
        var board = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs/seekers?employment=any&city={Uri.EscapeDataString(city)}"));

        return board.EnumerateArray().Single(card => card.GetProperty("id").GetInt32() == cardId);
    }

    private async Task<(DateTime At, int Viewer)[]> ShownAsync(int cardId)
    {
        using var scope = api.Services.CreateScope();

        var rows = await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().GigContactViews
            .AsNoTracking()
            .Where(view => view.SeekerId == cardId)
            .OrderBy(view => view.Id)
            .Select(view => new { view.ViewedAt, view.ViewerUserId })
            .ToArrayAsync();

        return rows.Select(row => (row.ViewedAt, row.ViewerUserId)).ToArray();
    }

    private static async Task<int> IdOfAsync(HttpClient client) =>
        (await Read(await client.GetAsync("/shifter/v1/account"))).GetProperty("id").GetInt32();

    [Fact]
    public async Task The_board_lists_people_without_how_to_reach_them()
    {
        var looking = await LookingAsync("seeker-list");
        var (venue, _) = await api.SignInAsync("venue-list");

        var card = await CardOnTheBoardAsync(venue, looking.City, looking.CardId);

        // Who they are and what they do is all there.
        Assert.Equal("Три года за баром.", card.GetProperty("about").GetString());
        Assert.False(card.GetProperty("is_me").GetBoolean());

        // The two fields are still in the answer, as a client written before
        // this expects, and say nothing.
        Assert.Equal(JsonValueKind.Null, card.GetProperty("phone").ValueKind);
        Assert.Equal(JsonValueKind.Null, card.GetProperty("telegram").ValueKind);

        // Nowhere else in the answer either.
        string whole = await (await venue.GetAsync(
            $"/shifter/v1/gigs/seekers?employment=any&city={Uri.EscapeDataString(looking.City)}"))
            .Content.ReadAsStringAsync();

        Assert.DoesNotContain("000 11 22", whole);
        Assert.DoesNotContain("looking_for_work", whole);

        // Reading the board is not asking for anybody's contacts.
        Assert.Empty(await ShownAsync(looking.CardId));
    }

    [Fact]
    public async Task A_person_sees_their_own_card_whole()
    {
        var looking = await LookingAsync("seeker-own");

        var onTheBoard = await CardOnTheBoardAsync(looking.Client, looking.City, looking.CardId);

        Assert.True(onTheBoard.GetProperty("is_me").GetBoolean());
        Assert.Equal(Phone, onTheBoard.GetProperty("phone").GetString());
        Assert.Equal(Telegram, onTheBoard.GetProperty("telegram").GetString());

        var mine = await Read(await looking.Client.GetAsync("/shifter/v1/gigs/seeker"));

        Assert.Equal(Phone, mine.GetProperty("phone").GetString());
        Assert.Equal(Telegram, mine.GetProperty("telegram").GetString());

        // Asking for their own contacts answers, and is nobody being shown
        // anything.
        var own = await Read(await looking.Client.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));

        Assert.Equal(Phone, own.GetProperty("phone").GetString());
        Assert.Empty(await ShownAsync(looking.CardId));
    }

    [Fact]
    public async Task A_contact_is_given_by_a_request_of_its_own_and_written_down()
    {
        var looking = await LookingAsync("seeker-open");
        var (venue, _) = await api.SignInAsync("venue-open");
        int venueId = await IdOfAsync(venue);
        DateTime before = DateTime.UtcNow.AddSeconds(-5);

        var contact = await Read(await venue.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));

        Assert.Equal(Phone, contact.GetProperty("phone").GetString());
        Assert.Equal(Telegram, contact.GetProperty("telegram").GetString());

        var shown = Assert.Single(await ShownAsync(looking.CardId));

        Assert.Equal(venueId, shown.Viewer);
        Assert.InRange(shown.At, before, DateTime.UtcNow.AddSeconds(5));

        // Each asking is its own line: who and when, every time.
        await Read(await venue.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));

        var (second, _) = await api.SignInAsync("venue-open2");

        await Read(await second.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));

        var all = await ShownAsync(looking.CardId);

        Assert.Equal([venueId, venueId, await IdOfAsync(second)], all.Select(row => row.Viewer).ToArray());

        // And the board still says nothing afterwards: having asked once does
        // not put the number back into the list.
        var card = await CardOnTheBoardAsync(venue, looking.City, looking.CardId);

        Assert.Equal(JsonValueKind.Null, card.GetProperty("phone").ValueKind);
    }

    [Fact]
    public async Task A_demonstration_account_is_refused_a_contact()
    {
        var looking = await LookingAsync("seeker-demo");

        var demo = api.CreateClient();
        var started = await Read(await demo.PostAsync("/shifter/v1/demo", null));

        demo.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", started.GetProperty("access_token").GetString());

        // It can look at the board like anybody else.
        var card = await CardOnTheBoardAsync(demo, looking.City, looking.CardId);

        Assert.Equal(JsonValueKind.Null, card.GetProperty("phone").ValueKind);

        var refused = await demo.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact");

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        string body = await refused.Content.ReadAsStringAsync();

        Assert.DoesNotContain("000 11 22", body);
        Assert.DoesNotContain("looking_for_work", body);
        Assert.Equal(
            "A demo account cannot open contacts. Sign up to see them.",
            JsonDocument.Parse(body).RootElement.GetProperty("message").GetString());

        // Nothing was shown, so nothing is written down.
        Assert.Empty(await ShownAsync(looking.CardId));
    }

    [Fact]
    public async Task A_card_that_is_hidden_or_not_there_has_no_contact_to_give()
    {
        var hidden = await LookingAsync("seeker-hidden", active: false);
        var (venue, _) = await api.SignInAsync("venue-hidden");

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await venue.GetAsync($"/shifter/v1/gigs/seekers/{hidden.CardId}/contact")).StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await venue.GetAsync("/shifter/v1/gigs/seekers/2000000000/contact")).StatusCode);

        Assert.Empty(await ShownAsync(hidden.CardId));

        // Hidden from the board, and still the owner's to read.
        var own = await Read(await hidden.Client.GetAsync($"/shifter/v1/gigs/seekers/{hidden.CardId}/contact"));

        Assert.Equal(Phone, own.GetProperty("phone").GetString());
    }

    [Fact]
    public async Task Nobody_is_given_a_contact_without_signing_in()
    {
        var looking = await LookingAsync("seeker-anon");

        var refused = await api.CreateClient().GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact");

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Empty(await ShownAsync(looking.CardId));
    }

    [Fact]
    public async Task The_twenty_first_contact_in_an_hour_is_refused_and_not_given()
    {
        await using var host = api.WithShippedLimits();

        var looking = await LookingAsync("seeker-limit");
        var (venue, _) = await api.SignInAsync("venue-limit", host, Api.SomeAddress());

        for (var asked = 1; asked <= 20; asked++)
        {
            var given = await venue.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact");

            Assert.True(given.StatusCode == HttpStatusCode.OK, $"contact {asked}: {(int)given.StatusCode}");
        }

        var refused = await venue.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.InRange(refused.Headers.RetryAfter?.Delta ?? TimeSpan.Zero, TimeSpan.FromMinutes(54), TimeSpan.FromHours(1));
        Assert.DoesNotContain("000 11 22", await refused.Content.ReadAsStringAsync());

        // Twenty were shown and twenty are on the record.
        Assert.Equal(20, (await ShownAsync(looking.CardId)).Length);

        // The same count as answering an advert: one allowance an hour for
        // everything that passes a contact from one person to another.
        var answer = await venue.PostAsJsonAsync("/shifter/v1/gigs/2000000000/respond", new { quiet = true });

        Assert.Equal(HttpStatusCode.TooManyRequests, answer.StatusCode);

        // The board itself is not part of it, and neither is anybody else.
        Assert.Equal(
            HttpStatusCode.OK,
            (await venue.GetAsync("/shifter/v1/gigs/seekers?employment=any")).StatusCode);

        var (other, _) = await api.SignInAsync("venue-limit2", host, Api.SomeAddress());

        Assert.Equal(
            HttpStatusCode.OK,
            (await other.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact")).StatusCode);
    }

    [Fact]
    public async Task The_record_leaves_with_either_of_the_people_in_it()
    {
        var looking = await LookingAsync("seeker-leave");
        var (venue, venueLogin) = await api.SignInAsync("venue-leave");
        var (stays, _) = await api.SignInAsync("venue-stays");

        await Read(await venue.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));
        await Read(await stays.GetAsync($"/shifter/v1/gigs/seekers/{looking.CardId}/contact"));

        static Task<HttpResponseMessage> LeaveAsync(HttpClient client, string login) =>
            client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/shifter/v1/account")
            {
                Content = JsonContent.Create(new { password = "Integration1@x", confirm_login = login }),
            });

        // Whoever looked can go, and takes their own line with them.
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(venue, venueLogin)).StatusCode);
        Assert.Equal([await IdOfAsync(stays)], (await ShownAsync(looking.CardId)).Select(row => row.Viewer).ToArray());

        // And the person on the card can go, with everything about the card.
        Assert.Equal(HttpStatusCode.NoContent, (await LeaveAsync(looking.Client, looking.Login)).StatusCode);
        Assert.Empty(await ShownAsync(looking.CardId));
    }
}
