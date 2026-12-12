using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Gigs;
using Shifter.Infrastructure.Persistence.DbContexts;

using Xunit;

namespace Shifter.Api.Tests;

/// <summary>A listing's photos are addresses in every list of listings, each one fetched once, without a sign-in, and
/// kept; the board comes a page at a time.</summary>
[Collection("api")]
public sealed class GigPhotosOverHttpTests(Api api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A JPEG frame header saying 320×320, followed by as much picture as asked for.</summary>
    private static byte[] Jpeg(int bytes, int seed)
    {
        var header = Convert.FromBase64String("/9j/wAARCAFAAUADASIAAhEBAxEB/9k=");
        var body = new byte[bytes];

        new Random(seed).NextBytes(body);

        return [.. header, .. body];
    }

    private static string DataUrl(byte[] jpeg) => "data:image/jpeg;base64," + Convert.ToBase64String(jpeg);

    private static object Listing(string city, string date, IEnumerable<string> photos, string title = "Бармен на вечер") => new
    {
        venue = "Бар на углу",
        category = "bartender",
        employment = "freelance",
        photos = photos.ToArray(),
        title,
        date,
        start = "18:00",
        end = "23:00",
        pay_amount = 30m,
        pay_period = "hour",
        city,
        slots = 1,
    };

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);

        Assert.True(response.IsSuccessStatusCode, text);

        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static string[] PhotosOf(JsonElement gig)
        => gig.GetProperty("photos").EnumerateArray().Select(photo => photo.GetString()!).ToArray();

    private static string City() => $"Фотоград{Random.Shared.Next(100_000, 999_999)}";

    [Fact]
    public async Task Twenty_listings_on_the_board_are_words_not_pictures()
    {
        var (owner, _) = await api.SignInAsync("photo-board");
        var (worker, _) = await api.SignInAsync("photo-reader");
        var city = City();

        // Photos the size a phone sends: about 40 000 characters each, which
        // made each listing on the board weigh over a hundred kilobytes.
        int first = 0;

        for (var at = 0; at < 20; at++)
        {
            var gig = await ReadAsync(await owner.PostAsJsonAsync(
                "/shifter/v1/gigs",
                Listing(city, "2027-03-10", Enumerable.Range(0, 3).Select(n => DataUrl(Jpeg(30_000, at * 10 + n)))),
                Ct));

            if (at == 0) first = gig.GetProperty("id").GetInt32();

            Assert.All(PhotosOf(gig), photo => Assert.DoesNotContain("data:", photo));
        }

        (await worker.PostAsJsonAsync($"/shifter/v1/gigs/{first}/respond", new { quiet = true }, Ct)).EnsureSuccessStatusCode();

        var board = await worker.GetAsync(
            $"/shifter/v1/gigs?from=2027-03-01&to=2027-03-31&employment=freelance&city={Uri.EscapeDataString(city)}", Ct);
        var boardText = await board.Content.ReadAsStringAsync(Ct);

        Assert.Equal(20, JsonDocument.Parse(boardText).RootElement.GetArrayLength());
        Assert.DoesNotContain("data:", boardText);
        Assert.True(boardText.Length < 50_000, $"The board of twenty weighs {boardText.Length} bytes.");

        var mine = await (await owner.GetAsync("/shifter/v1/gigs/mine", Ct)).Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("data:", mine);
        Assert.Equal(20, JsonDocument.Parse(mine).RootElement.GetArrayLength());

        var replies = await (await worker.GetAsync("/shifter/v1/gigs/replies", Ct)).Content.ReadAsStringAsync(Ct);

        Assert.DoesNotContain("data:", replies);
        Assert.Single(JsonDocument.Parse(replies).RootElement.EnumerateArray());
    }

    [Fact]
    public async Task A_photo_opens_without_a_sign_in_and_is_kept()
    {
        var (owner, _) = await api.SignInAsync("photo-open");
        var jpegs = Enumerable.Range(0, 3).Select(n => Jpeg(5_000, 100 + n)).ToArray();

        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(City(), "2027-03-11", jpegs.Select(DataUrl)), Ct));
        var photos = PhotosOf(gig);

        Assert.Equal(3, photos.Length);

        // Whole addresses: a build from before carries them straight into an
        // image view, which has no page to read a path against.
        Assert.All(photos, photo => Assert.StartsWith("http://localhost/shifter/v1/gigs/photos/", photo));

        var stranger = api.CreateClient();

        for (var at = 0; at < 3; at++)
        {
            var answer = await stranger.GetAsync(photos[at], Ct);

            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Equal("image/jpeg", answer.Content.Headers.ContentType?.MediaType);
            Assert.Equal(jpegs[at], await answer.Content.ReadAsByteArrayAsync(Ct));
            Assert.Contains("immutable", answer.Headers.CacheControl?.ToString());
            Assert.Equal(TimeSpan.FromDays(365), answer.Headers.CacheControl?.MaxAge);
            Assert.NotNull(answer.Headers.ETag);

            using var again = new HttpRequestMessage(HttpMethod.Get, photos[at]);

            again.Headers.IfNoneMatch.Add(answer.Headers.ETag!);

            var kept = await stranger.SendAsync(again, Ct);

            Assert.Equal(HttpStatusCode.NotModified, kept.StatusCode);
            Assert.Empty(await kept.Content.ReadAsByteArrayAsync(Ct));
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await stranger.GetAsync("/shifter/v1/gigs/photos/0123456789abcdef0123456789abcdef", Ct)).StatusCode);
    }

    [Fact]
    public async Task An_edit_that_keeps_the_photos_sends_their_addresses_and_keeps_them()
    {
        var (owner, _) = await api.SignInAsync("photo-edit");
        var city = City();
        var jpegs = Enumerable.Range(0, 4).Select(n => Jpeg(5_000, 200 + n)).ToArray();

        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(city, "2027-03-12", jpegs.Take(3).Select(DataUrl)), Ct));
        var id = gig.GetProperty("id").GetInt32();
        var photos = PhotosOf(gig);

        // Reordered, the first one let go, a new one added: the body carries
        // one picture and two lines.
        var body = Listing(city, "2027-03-12", [photos[2], photos[1], DataUrl(jpegs[3])], "Бармен на закрытие");
        var sent = JsonSerializer.Serialize(body);

        Assert.True(sent.Length < 10_000, $"The edit sent {sent.Length} characters.");

        var edited = await ReadAsync(await owner.PutAsJsonAsync($"/shifter/v1/gigs/{id}", body, Ct));
        var now = PhotosOf(edited);

        Assert.Equal("Бармен на закрытие", edited.GetProperty("title").GetString());
        Assert.Equal([photos[2], photos[1]], now.Take(2));
        Assert.DoesNotContain(now[2], photos);

        var stranger = api.CreateClient();

        Assert.Equal(jpegs[2], await stranger.GetByteArrayAsync(now[0], Ct));
        Assert.Equal(jpegs[1], await stranger.GetByteArrayAsync(now[1], Ct));
        Assert.Equal(jpegs[3], await stranger.GetByteArrayAsync(now[2], Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(photos[0], Ct)).StatusCode);

        // And saved again exactly as it came back, which is what the edit form
        // does when nobody touches the photos.
        var unchanged = await ReadAsync(await owner.PutAsJsonAsync(
            $"/shifter/v1/gigs/{id}", Listing(city, "2027-03-12", now, "Бармен на закрытие"), Ct));

        Assert.Equal(now, PhotosOf(unchanged));
    }

    [Fact]
    public async Task A_repost_takes_the_old_listings_photos_and_nobody_else_can()
    {
        var (owner, _) = await api.SignInAsync("photo-repost");
        var (other, _) = await api.SignInAsync("photo-thief");
        var city = City();
        var jpegs = Enumerable.Range(0, 3).Select(n => Jpeg(5_000, 300 + n)).ToArray();

        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(city, "2027-03-13", jpegs.Select(DataUrl)), Ct));
        var photos = PhotosOf(gig);

        var repost = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(city, "2027-03-14", photos), Ct));
        var copied = PhotosOf(repost);

        // Copies with addresses of their own: editing either listing later
        // leaves the other's photos alone.
        Assert.Empty(copied.Intersect(photos));

        var stranger = api.CreateClient();

        for (var at = 0; at < 3; at++)
            Assert.Equal(jpegs[at], await stranger.GetByteArrayAsync(copied[at], Ct));

        // Seen on the board is not the same as owned.
        var refused = await other.PostAsJsonAsync("/shifter/v1/gigs", Listing(city, "2027-03-15", photos), Ct);
        var answer = await refused.Content.ReadFromJsonAsync<JsonElement>(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(GigRules.PhotoUnknown, answer.GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_board_comes_a_page_at_a_time()
    {
        var (owner, _) = await api.SignInAsync("photo-pages");
        var city = City();
        var photos = Enumerable.Range(0, 3).Select(n => DataUrl(Jpeg(100, 400 + n))).ToArray();
        var ids = new List<int>();

        for (var day = 1; day <= 5; day++)
        {
            var gig = await ReadAsync(await owner.PostAsJsonAsync(
                "/shifter/v1/gigs", Listing(city, $"2027-04-0{day}", photos), Ct));

            ids.Add(gig.GetProperty("id").GetInt32());
        }

        async Task<int[]> PageAsync(string paging)
        {
            var page = await ReadAsync(await owner.GetAsync(
                $"/shifter/v1/gigs?from=2027-04-01&to=2027-04-30&employment=freelance&city={Uri.EscapeDataString(city)}{paging}",
                Ct));

            return page.EnumerateArray().Select(gig => gig.GetProperty("id").GetInt32()).ToArray();
        }

        Assert.Equal(ids, await PageAsync(""));
        Assert.Equal(ids.Take(2), await PageAsync("&limit=2"));
        Assert.Equal(ids.Skip(2).Take(2), await PageAsync("&offset=2&limit=2"));
        Assert.Equal(ids.Skip(4), await PageAsync("&offset=4&limit=2"));
        Assert.Empty(await PageAsync("&offset=6&limit=2"));

        // However much is asked for, a page has a ceiling.
        Assert.Equal(ids, await PageAsync("&limit=100000"));
        Assert.Equal(GigService.BoardPageMax, 100);
    }

    /// <summary>The listings that were posted before photos had rows of their own: the migration moves them over, and
    /// the release runs the same once more for any posted by the release before it during the deploy.</summary>
    [Fact]
    public async Task Photos_kept_inside_the_listing_are_carried_over()
    {
        var (owner, login) = await api.SignInAsync("photo-legacy");

        await api.AgeAsync(login, 30);

        var jpegs = Enumerable.Range(0, 3).Select(n => Jpeg(2_000, 500 + n)).ToArray();
        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(City(), "2027-03-16", jpegs.Select(DataUrl)), Ct));
        var id = gig.GetProperty("id").GetInt32();
        var slug = gig.GetProperty("share_slug").GetString()!;

        // As the release before this one left it: the photos in the row, in
        // the column the model no longer maps, and nothing in GigPhotos. One
        // entry that never was a picture rides along.
        var legacy = JsonSerializer.Serialize(new[]
        {
            DataUrl(jpegs[0]),
            "data:image/jpeg;base64,!!not base64!!",
            DataUrl(jpegs[1]),
            DataUrl(jpegs[2]),
        });

        using (var scope = api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

            await db.GigPhotos.Where(photo => photo.ListingId == id).ExecuteDeleteAsync(Ct);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"GigListings\" SET \"PhotosJson\" = {legacy} WHERE \"Id\" = {id}", Ct);

            await LegacyGigPhotoCatchUp.RunAsync(db, Ct);

            // Run twice, it finds nothing more to do.
            await LegacyGigPhotoCatchUp.RunAsync(db, Ct);

            Assert.Equal(3, await db.GigPhotos.CountAsync(photo => photo.ListingId == id, Ct));
        }

        var mine = await ReadAsync(await owner.GetAsync("/shifter/v1/gigs/mine", Ct));
        var photos = PhotosOf(mine.EnumerateArray().Single(row => row.GetProperty("gig").GetProperty("id").GetInt32() == id).GetProperty("gig"));
        var stranger = api.CreateClient();

        Assert.Equal(3, photos.Length);

        for (var at = 0; at < 3; at++)
            Assert.Equal(jpegs[at], await stranger.GetByteArrayAsync(photos[at], Ct));

        // The public page's preview image is still the first of them.
        var cover = await stranger.GetAsync($"/g/{slug}/photo", Ct);

        Assert.Equal(HttpStatusCode.OK, cover.StatusCode);
        Assert.Equal(jpegs[0], await cover.Content.ReadAsByteArrayAsync(Ct));
        Assert.NotNull(cover.Headers.ETag);
        Assert.NotNull(cover.Headers.CacheControl?.MaxAge);

        using var again = new HttpRequestMessage(HttpMethod.Get, $"/g/{slug}/photo");

        again.Headers.IfNoneMatch.Add(cover.Headers.ETag!);

        Assert.Equal(HttpStatusCode.NotModified, (await stranger.SendAsync(again, Ct)).StatusCode);
    }

    /// <summary>A rollback returns to the release that read photos from the listing's own row: before the table goes,
    /// each listing's set is written back there, in order, as data URLs that release takes.</summary>
    [Fact]
    public async Task A_rollback_writes_the_photos_back_into_the_listing()
    {
        var (owner, _) = await api.SignInAsync("photo-back");

        // Big enough that Postgres would break its base64 into lines.
        var jpegs = Enumerable.Range(0, 3).Select(n => Jpeg(3_000, 700 + n)).ToArray();
        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs", Listing(City(), "2027-03-18", jpegs.Select(DataUrl)), Ct));
        var id = gig.GetProperty("id").GetInt32();
        var kept = PhotosOf(gig);

        // Edited since: the order changed, which only the table knows.
        await ReadAsync(await owner.PutAsJsonAsync(
            $"/shifter/v1/gigs/{id}", Listing(City(), "2027-03-18", [kept[2], kept[0], kept[1]]), Ct));

        using var scope = api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ShifterDbContext>();

        await db.Database.ExecuteSqlRawAsync(Shifter.Infrastructure.Persistence.LegacyGigPhotos.CopyBackSql, Ct);

        var json = await db.Database
            .SqlQuery<string>($"SELECT \"PhotosJson\" AS \"Value\" FROM \"GigListings\" WHERE \"Id\" = {id}")
            .SingleAsync(Ct);

        Assert.Equal([DataUrl(jpegs[2]), DataUrl(jpegs[0]), DataUrl(jpegs[1])], JsonSerializer.Deserialize<string[]>(json));
    }

    [Fact]
    public async Task A_listing_taken_down_stops_serving_its_photos()
    {
        var (owner, _) = await api.SignInAsync("photo-down");
        var gig = await ReadAsync(await owner.PostAsJsonAsync(
            "/shifter/v1/gigs",
            Listing(City(), "2027-03-17", Enumerable.Range(0, 3).Select(n => DataUrl(Jpeg(1_000, 600 + n)))),
            Ct));
        var id = gig.GetProperty("id").GetInt32();
        var photo = PhotosOf(gig)[0];
        var stranger = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync(photo, Ct)).StatusCode);

        using (var scope = api.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().GigListings
                .Where(row => row.Id == id)
                .ExecuteUpdateAsync(row => row.SetProperty(listing => listing.HiddenAt, DateTime.UtcNow), Ct);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(photo, Ct)).StatusCode);
    }
}
