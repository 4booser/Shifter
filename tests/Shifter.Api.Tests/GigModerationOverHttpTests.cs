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

    private static async Task<JsonElement> PostGigAsync(
        HttpClient client, string city, string title = "Бармен на вечер", string? date = null)
        => await Read(await client.PostAsJsonAsync("/shifter/v1/gigs", new
        {
            venue = "Бар «Тест»",
            category = "bartender",
            employment = "freelance",
            title,
            details = "Переведите 500 грн за оформление",
            city,
            date = date ?? Day,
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

    /// <summary>The same complaint sent twice at once, the second asking to hide the poster: the first is the complaint, and the hiding still happens.</summary>
    [Fact]
    public async Task A_complaint_that_lost_a_race_to_the_same_one_still_blocks_the_poster()
    {
        string city = SomeCity();
        var breaker = new Breaker();
        await using var host = breaker.On(api);
        var (owner, _) = await api.SignInAsync("modrace", host);
        var (reader, _) = await api.SignInAsync("modracer", host);
        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        HttpResponseMessage? other = null;

        breaker.Before("INSERT INTO \"GigReports\"", async () => other = await ReportAsync(reader, "gig", gig));

        var mine = await ReportAsync(reader, "gig", gig, block: true);

        Assert.Equal(HttpStatusCode.OK, other!.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, mine.StatusCode);
        Assert.Equal("gig.reported", (await mine.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString());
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

        // Nor complain on the board it is closed out of.
        int readerGig = (await PostGigAsync(reader, city)).GetProperty("id").GetInt32();
        var complaint = await ReportAsync(owner, "gig", readerGig);

        Assert.Equal(HttpStatusCode.Forbidden, complaint.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await team.DeleteAsync($"/shifter/v1/admin/gigs/users/{ownerId}/ban", Ct)).StatusCode);
        Assert.Contains(gig, await BoardAsync(reader, city));
        Assert.Contains(card, await SeekersAsync(reader, city));
    }

    [Fact]
    public async Task A_complaint_or_a_block_reaches_only_what_the_person_was_shown()
    {
        string city = SomeCity();
        var (owner, _) = await api.SignInAsync("modseen");
        var (reader, _) = await api.SignInAsync("modseenr");
        var (replier, _) = await api.SignInAsync("modseenw");

        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(replier, gig)).StatusCode);
        await Read(await owner.PutAsJsonAsync($"/shifter/v1/gigs/{gig}/status", new { status = "closed" }, Ct));

        // A closed listing is off the board: an id is not a way to reach it,
        // and its owner's name does not come back in the list of the hidden.
        Assert.Equal(HttpStatusCode.NotFound, (await ReportAsync(reader, "gig", gig)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await reader.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "gig", id = gig }, Ct)).StatusCode);

        // Somebody who answered it saw it, and can still complain.
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(replier, "gig", gig)).StatusCode);

        // A card that is not on the board gives no name either.
        var (quiet, _) = await api.SignInAsync("modseenq");
        int card = await CardAsync(quiet, city);

        await Read(await quiet.PutAsJsonAsync("/shifter/v1/gigs/seeker", new
        {
            categories = new[] { "bartender" }, employment = "any", city,
            about = (string?)null, availability = (string?)null,
            phone = (string?)null, telegram = (string?)null, is_active = false,
        }, Ct));

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await reader.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "seeker", id = card }, Ct)).StatusCode);
        Assert.Empty((await Read(await reader.GetAsync("/shifter/v1/gigs/blocks", Ct))).EnumerateArray());

    }

    [Fact]
    public async Task A_review_is_complained_about_by_the_person_it_is_about()
    {
        string city = SomeCity();
        var (venue, venueLogin) = await api.SignInAsync("modrev");
        var (worker, _) = await api.SignInAsync("modrevw");
        var (stranger, _) = await api.SignInAsync("modrevs");
        int venueId = await IdOfAsync(venueLogin);

        int gig = (await PostGigAsync(venue, city, date: DateTime.Today.ToString("yyyy-MM-dd"))).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(worker, gig)).StatusCode);

        var mine = await Read(await venue.GetAsync("/shifter/v1/gigs/mine", Ct));
        int reply = mine.EnumerateArray()
            .Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == gig)
            .GetProperty("replies")[0].GetProperty("id").GetInt32();

        await Read(await venue.PostAsJsonAsync($"/shifter/v1/gigs/{gig}/replies/{reply}/accept", new { }, Ct));

        int review = (await Read(await worker.PostAsJsonAsync(
            $"/shifter/v1/gigs/{gig}/reviews",
            new { target_user_id = venueId, rating = 1, chips = Array.Empty<string>(), text = "Хамят" },
            Ct))).GetProperty("id").GetInt32();

        // Somebody else gets nothing out of the id: not that it exists, not whose it is.
        Assert.Equal(HttpStatusCode.NotFound, (await ReportAsync(stranger, "review", review, "abuse")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(venue, "review", review, "abuse")).StatusCode);
    }

    [Fact]
    public async Task Hiding_the_poster_still_works_once_the_listing_complained_about_is_gone()
    {
        string city = SomeCity();
        var (owner, _) = await api.SignInAsync("modgone");
        var (reader, _) = await api.SignInAsync("modgoner");
        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(reader, "gig", gig)).StatusCode);
        await Read(await owner.PutAsJsonAsync($"/shifter/v1/gigs/{gig}/status", new { status = "closed" }, Ct));

        // Off the board now, but the reader was shown it and complained:
        // they can still hide whoever posted it.
        Assert.Equal(HttpStatusCode.Conflict, (await ReportAsync(reader, "gig", gig, block: true)).StatusCode);
        Assert.Single((await Read(await reader.GetAsync("/shifter/v1/gigs/blocks", Ct))).EnumerateArray());
    }

    [Fact]
    public async Task Hiding_a_card_leaves_its_owner_free_to_take_the_reader_on()
    {
        string city = SomeCity();
        var (venue, _) = await api.SignInAsync("modcard");
        var (worker, _) = await api.SignInAsync("modcardw");

        int gig = (await PostGigAsync(venue, city)).GetProperty("id").GetInt32();
        int venueCard = await CardAsync(venue, city);

        // The worker hid the venue's card, not its listings, and answered one.
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await worker.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "seeker", id = venueCard }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(worker, gig)).StatusCode);

        var mine = await Read(await venue.GetAsync("/shifter/v1/gigs/mine", Ct));
        int reply = mine.EnumerateArray()
            .Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == gig)
            .GetProperty("replies")[0].GetProperty("id").GetInt32();

        Assert.Equal(
            HttpStatusCode.OK,
            (await venue.PostAsJsonAsync($"/shifter/v1/gigs/{gig}/replies/{reply}/accept", new { }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Hiding_a_venue_leaves_its_owner_s_card_where_it_was()
    {
        string city = SomeCity();
        var (venue, _) = await api.SignInAsync("modkind");
        var (reader, _) = await api.SignInAsync("modkindr");

        int gig = (await PostGigAsync(venue, city)).GetProperty("id").GetInt32();
        int venueCard = await CardAsync(venue, city);
        int readerCard = await CardAsync(reader, city);

        Assert.Equal(HttpStatusCode.OK, (await RespondAsync(reader, gig)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await reader.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "gig", id = gig }, Ct)).StatusCode);

        // The venue is gone, and with it the reply the reader had sent it…
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
        var replies = await Read(await reader.GetAsync("/shifter/v1/gigs/replies", Ct));
        Assert.DoesNotContain(replies.EnumerateArray(), row => row.GetProperty("id").GetInt32() == gig);

        // …but the owner's card stays: its vanishing would tell whose venue it was.
        // Nor does the reputation behind the card stop answering.
        Assert.Contains(venueCard, await SeekersAsync(reader, city));

        var cards = await Read(await reader.GetAsync(
            $"/shifter/v1/gigs/seekers?employment=any&city={Uri.EscapeDataString(city)}", Ct));
        int venueId = cards.EnumerateArray()
            .Single(row => row.GetProperty("id").GetInt32() == venueCard)
            .GetProperty("user_id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/shifter/v1/gigs/reputation/{venueId}", Ct)).StatusCode);

        // The person hidden loses sight of the one who hid them, whole.
        Assert.DoesNotContain(readerCard, await SeekersAsync(venue, city));

        // Hiding the card as well is a second line, and then it goes too.
        Assert.Equal(
            HttpStatusCode.NoContent,
            (await reader.PostAsJsonAsync("/shifter/v1/gigs/blocks", new { kind = "seeker", id = venueCard }, Ct)).StatusCode);
        Assert.DoesNotContain(venueCard, await SeekersAsync(reader, city));
        Assert.Equal(2, (await Read(await reader.GetAsync("/shifter/v1/gigs/blocks", Ct))).GetArrayLength());
    }

    [Fact]
    public async Task A_complaint_counts_by_how_old_the_account_was_when_it_made_it()
    {
        string city = SomeCity();
        var (owner, ownerLogin) = await api.SignInAsync("modlate");

        await AgeAsync(ownerLogin, 30);

        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();
        var (reader, _) = await api.SignInAsync("modlater");

        // Three accounts made a minute ago complain…
        for (int i = 0; i < 3; i++)
        {
            var (fresh, freshLogin) = await api.SignInAsync($"modlate{i}");

            Assert.Equal(HttpStatusCode.OK, (await ReportAsync(fresh, "gig", gig)).StatusCode);

            // …and a month goes by, for the account and for its complaint alike.
            await PassAsync(freshLogin, 30);
        }

        // An established account complains now. The three are old by now, but
        // were a minute old when they spoke: one voice, not four.
        var (old, oldLogin) = await api.SignInAsync("modlateold");

        await AgeAsync(oldLogin, 30);
        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(old, "gig", gig)).StatusCode);
        Assert.Contains(gig, await BoardAsync(reader, city));
    }

    [Fact]
    public async Task A_second_complaint_that_asks_to_hide_the_person_still_hides_them()
    {
        string city = SomeCity();
        var (owner, _) = await api.SignInAsync("modagain");
        var (reader, _) = await api.SignInAsync("modagainr");
        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await ReportAsync(reader, "gig", gig)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReportAsync(reader, "gig", gig, block: true)).StatusCode);
        Assert.DoesNotContain(gig, await BoardAsync(reader, city));
    }

    [Fact]
    public async Task A_listing_taken_down_stops_working_for_those_who_already_answered()
    {
        string city = SomeCity();
        var (_, adminLogin) = await api.SignInAsync("moddownadm");
        int adminId = await IdOfAsync(adminLogin);

        using var host = WithAdmins(adminId);

        var team = await TeamClientAsync(host, adminLogin);
        var (owner, _) = await api.SignInAsync("moddown", host);
        var (worker, _) = await api.SignInAsync("moddownw", host);

        int gig = (await PostGigAsync(owner, city)).GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.OK, (await worker.PostAsJsonAsync(
            $"/shifter/v1/gigs/{gig}/respond",
            new { message = "Спрошу", phone = (string?)null, telegram = (string?)null, quiet = true },
            Ct)).StatusCode);

        var mine = await Read(await owner.GetAsync("/shifter/v1/gigs/mine", Ct));
        int reply = mine.EnumerateArray()
            .Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == gig)
            .GetProperty("replies")[0].GetProperty("id").GetInt32();

        Assert.Equal(HttpStatusCode.NoContent, (await team.PostAsync($"/shifter/v1/admin/gigs/listings/{gig}/hide", null, Ct)).StatusCode);

        // The worker's list lets it go, and their contacts do not go to it.
        var replies = await Read(await worker.GetAsync("/shifter/v1/gigs/replies", Ct));

        Assert.DoesNotContain(replies.EnumerateArray(), row => row.GetProperty("id").GetInt32() == gig);
        Assert.Equal(HttpStatusCode.NotFound, (await worker.PostAsJsonAsync(
            $"/shifter/v1/gigs/{gig}/respond/open",
            new { message = (string?)null, phone = "+380501234567", telegram = (string?)null, quiet = false },
            Ct)).StatusCode);

        // And the owner books nobody new through it.
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await owner.PostAsJsonAsync($"/shifter/v1/gigs/{gig}/replies/{reply}/accept", new { }, Ct)).StatusCode);
    }

    /// <summary>Time going by for an account and everything it complained about: both are as many days older.</summary>
    private async Task PassAsync(string login, int days)
    {
        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();
        int id = await db.Users.Where(user => user.Login == login).Select(user => user.Id).SingleAsync(Ct);

        await db.Users.Where(user => user.Id == id)
            .ExecuteUpdateAsync(row => row.SetProperty(user => user.CreatedAt, user => user.CreatedAt.AddDays(-days)), Ct);
        await db.GigReports.Where(report => report.ReporterUserId == id)
            .ExecuteUpdateAsync(row => row.SetProperty(report => report.CreatedAt, report => report.CreatedAt.AddDays(-days)), Ct);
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
