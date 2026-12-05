using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>The board has a way to complain, a way not to see somebody, and a hand the team can put on it without a line of SQL.</summary>
[Collection("api")]
public sealed class GigModerationOverHttpTests(Api api)
{
    /// <summary>A JPEG frame header saying 320×320 — the board wants photos.</summary>
    private const string Pixel = "data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=";

    private static readonly string Day = DateTime.Today.AddDays(3).ToString("yyyy-MM-dd");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> Read(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(
            response.IsSuccessStatusCode,
            $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");

        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string SomeCity() => $"Місто{Random.Shared.Next(100_000, 999_999)}";

    private async Task<int> IdOfAsync(string login)
    {
        using var scope = api.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>()
            .Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct);
    }

    private Task AgeAsync(string login, int days) => api.AgeAsync(login, days);

    private static async Task<JsonElement> PostGigAsync(HttpClient client, string city, string title = "Бармен на вечер")
        => await Read(await client.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар «Тест»",
            category = "bartender",
            employment = "freelance",
            title,
            details = "Переведите 500 грн за оформление",
            city,
            date = Day,
            start = "18:00",
            end = "23:00",
            pay_amount = 900,
            pay_period = "shift",
            slots = 1,
            photos = new[] { Pixel, Pixel, Pixel },
        }, Ct));

    private static async Task<int[]> BoardAsync(HttpClient client, string city)
    {
        var board = await Read(await client.GetAsync(
            $"/shifter/v1/gigs?from={Day}&to={Day}&employment=freelance&city={Uri.EscapeDataString(city)}", Ct));

        return board.EnumerateArray().Select(gig => gig.GetProperty("id").GetInt32()).ToArray();
    }

    private static async Task<int[]> SeekersAsync(HttpClient client, string city)
    {
        var board = await Read(await client.GetAsync(
            $"/shifter/v1/gigs/seekers?employment=any&city={Uri.EscapeDataString(city)}", Ct));

        return board.EnumerateArray().Select(card => card.GetProperty("id").GetInt32()).ToArray();
    }

    private static async Task<int> CardAsync(HttpClient client, string city)
    {
        var card = await Read(await client.PutAsJsonAsync("/shifter/v1/gigs/seeker", new
        {
            categories = new[] { "bartender" },
            employment = "any",
            city,
            about = "Три года за баром.",
            availability = "пт–вс",
            phone = "+380 67 000 11 22",
            telegram = (string?)null,
            is_active = true,
        }, Ct));

        return card.GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> ReportAsync(
        HttpClient client, string kind, int id, string reason = "fraud", bool block = false)
        => client.PostAsJsonAsync(
            "/shifter/v1/gigs/reports",
            new { kind, id, reason, text = "Просят деньги вперёд", block },
            Ct);

    private static Task<HttpResponseMessage> RespondAsync(HttpClient client, int gigId)
        => client.PostAsJsonAsync(
            $"/shifter/v1/gigs/{gigId}/respond",
            new { message = "Готов", phone = "+380 50 111 22 33", telegram = (string?)null },
            Ct);

    /// <summary>The public page, read the way a stranger reads it, without following the way out.</summary>
    private async Task<HttpStatusCode> PageAsync(string slug)
    {
        using var stranger = api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        return (await stranger.GetAsync($"/g/{slug}", Ct)).StatusCode;
    }

    private async Task<HttpStatusCode> PhotoAsync(string slug)
    {
        using var stranger = api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        return (await stranger.GetAsync($"/g/{slug}/photo", Ct)).StatusCode;
    }

    /// <summary>The same application with these accounts as the board's admins.</summary>
    private WebApplicationFactory<Program> WithAdmins(params int[] ids)
        => api.WithWebHostBuilder(builder =>
            builder.UseSetting("Moderation:AdminUserIds", string.Join(",", ids)));

    [Fact]
    public async Task A_complaint_is_taken_once_per_account_and_thing()
    {
        string city = SomeCity();
        var (owner, _) = await api.SignInAsync("modown");
        var (reader, _) = await api.SignInAsync("modread");
        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        var first = await ReportAsync(reader, "gig", gig);
        var again = await ReportAsync(reader, "gig", gig, reason: "other");
        var own = await ReportAsync(owner, "gig", gig);
        var nonsense = await reader.PostAsJsonAsync(
            "/shifter/v1/gigs/reports", new { kind = "gig", id = gig, reason = "boring" }, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("gig.reported", (await again.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, own.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nonsense.StatusCode);

        // One complaint from one new account takes nothing down.
        Assert.Contains(gig, await BoardAsync(reader, city));
    }

    [Fact]
    public async Task Somebody_blocked_neither_sees_the_listings_and_card_nor_answers()
    {
        string city = SomeCity();
        var (venue, _) = await api.SignInAsync("modvenue");
        var (pest, _) = await api.SignInAsync("modpest");
        var (bystander, _) = await api.SignInAsync("modby");

        int gig = (await PostGigAsync(venue, city)).GetProperty("id").GetInt32();
        int venueCard = await CardAsync(venue, city);
        int pestCard = await CardAsync(pest, city);

        Assert.Contains(gig, await BoardAsync(pest, city));
        Assert.Contains(venueCard, await SeekersAsync(pest, city));

        // The venue blocks the person by the card it saw them on.
        var blocked = await venue.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "seeker", id = pestCard }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, blocked.StatusCode);

        Assert.DoesNotContain(gig, await BoardAsync(pest, city));
        Assert.DoesNotContain(venueCard, await SeekersAsync(pest, city));
        Assert.Equal(HttpStatusCode.NotFound, (await RespondAsync(pest, gig)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pest.GetAsync($"/shifter/v1/gigs/seekers/{venueCard}/contact", Ct)).StatusCode);

        // And the other way round: the venue no longer has them in front of it.
        Assert.DoesNotContain(pestCard, await SeekersAsync(venue, city));

        // Everybody else sees the board as it was.
        Assert.Contains(gig, await BoardAsync(bystander, city));
        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(bystander, gig)).StatusCode);

        // The list says who, by the name the venue saw, and lifting it puts things back.
        var list = await Read(await venue.GetAsync("/shifter/v1/gigs/blocks", Ct));
        var entry = Assert.Single(list.EnumerateArray());

        Assert.Equal("Тест Тестов", entry.GetProperty("label").GetString());

        var lifted = await venue.DeleteAsync($"/shifter/v1/gigs/blocks/{entry.GetProperty("id").GetInt32()}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, lifted.StatusCode);
        Assert.Contains(gig, await BoardAsync(pest, city));
        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(pest, gig)).StatusCode);
    }

    [Fact]
    public async Task A_complaint_can_block_the_poster_at_the_same_time()
    {
        string city = SomeCity();
        var (owner, _) = await api.SignInAsync("modblk");
        var (reader, _) = await api.SignInAsync("modblkr");
        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        var answer = await Read(await ReportAsync(reader, "gig", gig, block: true));

        Assert.True(answer.GetProperty("blocked").GetBoolean());
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
    }

    [Fact]
    public async Task Enough_complaints_from_established_accounts_take_a_listing_off_the_board_and_its_page()
    {
        string city = SomeCity();
        var (owner, ownerLogin) = await api.SignInAsync("modthr");

        await AgeAsync(ownerLogin, 30);

        var posted = await PostGigAsync(owner, city);
        int gig = posted.GetProperty("id").GetInt32();
        string slug = posted.GetProperty("share_slug").GetString()!;

        Assert.Equal(HttpStatusCode.OK, await PageAsync(slug));

        // Accounts made a minute ago are one person with several tabs: their
        // complaints are recorded and do not count on their own.
        for (int i = 0; i < 3; i++)
        {
            var (fresh, _) = await api.SignInAsync($"modnew{i}");

            Assert.Equal(HttpStatusCode.OK, (await ReportAsync(fresh, "gig", gig)).StatusCode);
        }

        var (reader, _) = await api.SignInAsync("modthrr");

        Assert.Contains(gig, await BoardAsync(reader, city));

        // Two established ones are not yet enough; the third is.
        for (int i = 0; i < 3; i++)
        {
            var (old, oldLogin) = await api.SignInAsync($"modold{i}");

            await AgeAsync(oldLogin, 30);
            Assert.Equal(HttpStatusCode.OK, (await ReportAsync(old, "gig", gig)).StatusCode);

            if (i < 2) Assert.Contains(gig, await BoardAsync(reader, city));
        }

        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
        Assert.Equal(HttpStatusCode.Redirect, await PageAsync(slug));
        Assert.Equal(HttpStatusCode.NotFound, await PhotoAsync(slug));
        Assert.Equal(HttpStatusCode.NotFound, (await RespondAsync(reader, gig)).StatusCode);

        // The owner is told, on their own copy.
        var mine = await Read(await owner.GetAsync("/shifter/v1/gigs/mine", Ct));
        var own = mine.EnumerateArray().Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == gig);

        Assert.True(own.GetProperty("gig").GetProperty("hidden").GetBoolean());

        // Reopening it themselves does not bring it back.
        await Read(await owner.PutAsJsonAsync($"/shifter/v1/gigs/{gig}/status", new { status = "open" }, Ct));
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
    }

    [Fact]
    public async Task A_new_account_has_no_public_page_until_it_has_been_around_a_week()
    {
        var (owner, login) = await api.SignInAsync("modyoung");
        string slug = (await PostGigAsync(owner, SomeCity())).GetProperty("share_slug").GetString()!;

        // The board shows it from the start; the page a stranger opens waits.
        Assert.Equal(HttpStatusCode.Redirect, await PageAsync(slug));
        Assert.Equal(HttpStatusCode.NotFound, await PhotoAsync(slug));

        await AgeAsync(login, 6);
        Assert.Equal(HttpStatusCode.Redirect, await PageAsync(slug));

        await AgeAsync(login, 8);
        Assert.Equal(HttpStatusCode.OK, await PageAsync(slug));
        Assert.Equal(HttpStatusCode.OK, await PhotoAsync(slug));
    }

    [Fact]
    public async Task The_public_page_offers_a_complaint_by_its_slug()
    {
        var (owner, login) = await api.SignInAsync("modslug");
        var (reader, _) = await api.SignInAsync("modslugr");

        await AgeAsync(login, 30);

        var posted = await PostGigAsync(owner, SomeCity());
        string slug = posted.GetProperty("share_slug").GetString()!;

        using var stranger = api.CreateClient();
        string page = await stranger.GetStringAsync($"/g/{slug}", Ct);

        Assert.Contains($"/gigs?report={slug}", page);

        var answer = await reader.PostAsJsonAsync(
            "/shifter/v1/gigs/reports", new { kind = "gig", slug, reason = "not-a-job" }, Ct);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        var again = await ReportAsync(reader, "gig", posted.GetProperty("id").GetInt32());

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Moderation_is_not_there_for_anybody_but_the_team()
    {
        var (somebody, _) = await api.SignInAsync("modnobody");

        var reports = await somebody.GetAsync("/shifter/v1/admin/gigs/reports", Ct);
        var hide = await somebody.PostAsync("/shifter/v1/admin/gigs/listings/1/hide", null, Ct);
        var ban = await somebody.PostAsync("/shifter/v1/admin/gigs/users/1/ban", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, reports.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hide.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ban.StatusCode);
    }

    [Fact]
    public async Task The_team_reads_complaints_takes_a_listing_down_and_puts_it_back()
    {
        string city = SomeCity();
        var (_, adminLogin) = await api.SignInAsync("modadmin");
        int adminId = await IdOfAsync(adminLogin);

        using var host = WithAdmins(adminId);

        var (owner, ownerLogin) = await api.SignInAsync("modtarget", host);
        var (reader, _) = await api.SignInAsync("modwatcher", host);

        await AgeAsync(ownerLogin, 30);

        var posted = await PostGigAsync(owner, city);
        int gig = posted.GetProperty("id").GetInt32();
        string slug = posted.GetProperty("share_slug").GetString()!;

        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(reader, "gig", gig)).StatusCode);

        // Signed in as the account named in the setting.
        var team = await TeamClientAsync(host, adminLogin);

        var open = await Read(await team.GetAsync("/shifter/v1/admin/gigs/reports", Ct));
        var row = open.EnumerateArray().Single(entry => entry.GetProperty("target_id").GetInt32() == gig
            && entry.GetProperty("kind").GetString() == "gig");

        Assert.Equal("fraud", row.GetProperty("reason").GetString());
        Assert.Equal("Бармен на вечер", row.GetProperty("target").GetProperty("title").GetString());
        Assert.False(row.GetProperty("target").GetProperty("hidden").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await team.PostAsync($"/shifter/v1/admin/gigs/listings/{gig}/hide", null, Ct)).StatusCode);
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
        Assert.Equal(HttpStatusCode.Redirect, await PageAsync(slug));

        // Taking it down dealt with the complaint.
        var after = await Read(await team.GetAsync("/shifter/v1/admin/gigs/reports", Ct));

        Assert.DoesNotContain(after.EnumerateArray(), entry => entry.GetProperty("id").GetInt32() == row.GetProperty("id").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await team.PostAsync($"/shifter/v1/admin/gigs/listings/{gig}/restore", null, Ct)).StatusCode);
        Assert.Contains(gig, await BoardAsync(reader, city));
        Assert.Equal(HttpStatusCode.OK, await PageAsync(slug));
    }

    [Fact]
    public async Task An_account_the_board_is_closed_to_cannot_post_and_its_listings_leave()
    {
        string city = SomeCity();
        var (_, adminLogin) = await api.SignInAsync("modbanadm");
        int adminId = await IdOfAsync(adminLogin);

        using var host = WithAdmins(adminId);

        var team = await TeamClientAsync(host, adminLogin);
        var (owner, ownerLogin) = await api.SignInAsync("modbanned", host);
        var (reader, _) = await api.SignInAsync("modbanr", host);
        int ownerId = await IdOfAsync(ownerLogin);

        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();
        int card = await CardAsync(owner, city);

        Assert.Equal(HttpStatusCode.NoContent, (await team.PostAsync($"/shifter/v1/admin/gigs/users/{ownerId}/ban", null, Ct)).StatusCode);

        var refused = await owner.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар", category = "bartender", employment = "freelance", title = "Ещё одна",
            city, date = Day, start = "18:00", end = "23:00", pay_amount = 900, pay_period = "shift", slots = 1,
            photos = new[] { Pixel, Pixel, Pixel },
        }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("gig.closed", (await refused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
        Assert.DoesNotContain(card, await SeekersAsync(reader, city));

        Assert.Equal(HttpStatusCode.NoContent, (await team.DeleteAsync($"/shifter/v1/admin/gigs/users/{ownerId}/ban", Ct)).StatusCode);
        Assert.Contains(gig, await BoardAsync(reader, city));
        Assert.Contains(card, await SeekersAsync(reader, city));
    }

    /// <summary>A client on the given host signed in as an account that already exists.</summary>
    private static async Task<HttpClient> TeamClientAsync(WebApplicationFactory<Program> host, string login)
    {
        var client = host.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/shifter/v1/auth/user/login", new { login, password = "Integration1@x" }, Ct);
        var token = (await Read(response)).GetProperty("access_token").GetString();

        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

        return client;
    }
}
