using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

using WebPush;

using Xunit;

using PushSubscription = Shifter.Domain.Entities.PushSubscription;

namespace Shifter.Api.Tests;

/// <summary>A browser's push subscription over real HTTP. Its address is one a push service gave out: asked when the subscription is stored, and again when it is used.</summary>
[Collection("api")]
public sealed class PushSubscriptionOverHttpTests(Api api)
{
    private const string Subscription = "/shifter/v1/push/subscription";

    /// <summary>One address from each service a browser subscribes with: Chrome, Firefox, Edge on Windows, Safari.</summary>
    private static readonly string[] Services =
    [
        "https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ:APA91bHPRgkF3JUikC4ENAHEeMrd41Zxv3hVZjC9KtT8OvPVGJ-hQMRKRrZuJAEcl7B338qju59zJMjw2DELjz",
        "https://updates.push.services.mozilla.com/wpush/v2/gAAAAABnZ3J5c2FsdC1fLWFuZC1zb21lLW1vcmUtb2YtdGhlLXNhbWU_",
        "https://wns2-par02p.notify.windows.com/w/?token=BQYAAADhNlYkN%2fUuSH2TiP%2bZ1xk9w0fVX5Ig4Xl6dJqmKkVbR3nM0d%3d",
        "https://web.push.apple.com/QGuVnqsq1dWhT5cPGnjmI7TdVdYKnvQ0xVh8lyoLCZVuCGC0Rc4Ugy-fU9zjq",
    ];

    /// <summary>The application with keys of its own for the browser channel, whatever the settings file holds, and without a second scheduler ticking over the tables every test here shares.</summary>
    private WebApplicationFactory<Program> WithPush()
    {
        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        return api.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Push:PublicKey", keys.PublicKey);
            builder.UseSetting("Push:PrivateKey", keys.PrivateKey);

            builder.ConfigureTestServices(services => services.Remove(services.Single(
                entry => !entry.IsKeyedService && entry.ImplementationType == typeof(PushScheduler))));
        });
    }

    /// <summary>What a browser sends when notifications are turned on. Every kind is off, so nothing here is ever due to be sent.</summary>
    private static object Body(string endpoint) => new
    {
        endpoint,
        p256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
        auth = "tBHItJI5svbpez7KI4CCXg",
        time_zone = "Europe/Kyiv",
        language = "ru",
        notify_tomorrow = false,
        notify_unclosed = false,
        notify_payday = false,
        notify_digest = false,
        notify_overtime = false,
        notify_at = "19:00",
    };

    private static Task<HttpResponseMessage> SubscribeAsync(HttpClient client, string endpoint)
        => client.PutAsJsonAsync(Subscription, Body(endpoint), TestContext.Current.CancellationToken);

    private static async Task<T> InDatabaseAsync<T>(
        WebApplicationFactory<Program> host, Func<ShifterDbContext, Task<T>> read)
    {
        using var scope = host.Services.CreateScope();

        return await read(scope.ServiceProvider.GetRequiredService<ShifterDbContext>());
    }

    private static Task<string[]> StoredAsync(WebApplicationFactory<Program> host, string login)
        => InDatabaseAsync(host, db => db.PushSubscriptions
            .Where(row => row.User!.Login == login)
            .OrderBy(row => row.Id)
            .Select(row => row.Endpoint)
            .ToArrayAsync(TestContext.Current.CancellationToken));

    [Fact]
    public async Task Every_supported_push_service_can_be_subscribed_with()
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushall", host);

        foreach (string endpoint in Services)
        {
            var stored = await SubscribeAsync(signed.Client, endpoint);

            Assert.True(
                stored.StatusCode == HttpStatusCode.NoContent,
                $"{(int)stored.StatusCode} for {new Uri(endpoint).Host}");
        }

        Assert.Equal(Services, await StoredAsync(host, signed.Login));
    }

    private static readonly string[] OtherAddresses =
    [
        // Not https.
        "http://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ",
        // Another port.
        "https://fcm.googleapis.com:8443/fcm/send/dQw4w9WgXcQ",
        // A number where a name belongs.
        "https://127.0.0.1/push",
        "https://10.0.0.7/push",
        "https://169.254.169.254/push",
        "https://[::1]/push",
        // A name that is not one of the services.
        "https://localhost/push",
        "https://example.org/push",
        "https://fcm.googleapis.com.example.org/fcm/send/dQw4w9WgXcQ",
        // Longer than an address is.
        "https://fcm.googleapis.com/fcm/send/" + new string('a', PushEndpointRules.MaxLength),
        // A letter from outside the ones an address is written in.
        "https://a\u0378b.push.apple.com/QGuVnqsq1dWh",
        "https://fcm.googleapis.com/fcm/send/" + new string('\u4e2d', 1000),
        // No address.
        "",
    ];

    [Fact]
    public async Task Any_other_address_is_refused_and_nothing_is_stored()
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushnone", host);

        foreach (string endpoint in OtherAddresses)
        {
            var refused = await SubscribeAsync(signed.Client, endpoint);

            Assert.True(
                refused.StatusCode == HttpStatusCode.BadRequest,
                $"{(int)refused.StatusCode} for {(endpoint.Length > 80 ? endpoint[..80] + "…" : endpoint)}");
        }

        // A body with no subscription in it is a bad request too, not a fault.
        var empty = await signed.Client.PutAsJsonAsync(Subscription, new { }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        Assert.Empty(await StoredAsync(host, signed.Login));
    }

    [Fact]
    public async Task An_address_on_this_machine_is_not_stored_and_a_stored_one_is_never_sent_to()
    {
        await using var host = WithPush();

        // Somebody listening here, to see whether anything comes.
        using var listener = new TcpListener(IPAddress.Loopback, 0);

        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string here = $"http://127.0.0.1:{port}/push";

        var signed = await api.SignInAsync("pushhere", host);

        foreach (string endpoint in new[] { here, $"https://127.0.0.1:{port}/push", $"http://localhost:{port}/push" })
            Assert.Equal(HttpStatusCode.BadRequest, (await SubscribeAsync(signed.Client, endpoint)).StatusCode);

        Assert.Empty(await StoredAsync(host, signed.Login));

        // With nothing stored there is nothing to try.
        var nothing = await signed.Client.PostAsync(
            "/shifter/v1/push/test", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, nothing.StatusCode);

        // A row from before the address was asked about is still in the table,
        // and is asked about when its turn to be sent to comes.
        await InDatabaseAsync(host, async db =>
        {
            User user = await db.Users.SingleAsync(
                row => row.Login == signed.Login, TestContext.Current.CancellationToken);

            db.PushSubscriptions.Add(new PushSubscription
            {
                UserId = user.Id,
                Endpoint = here,
                P256dh = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM",
                Auth = "tBHItJI5svbpez7KI4CCXg",
                TimeZone = "Europe/Kyiv",
                Language = "ru",
                NotifyAt = "19:00",
                CreatedAt = DateTime.UtcNow,
            });

            return await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        var tried = await signed.Client.PostAsync(
            "/shifter/v1/push/test", content: null, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, tried.StatusCode);
        Assert.False(listener.Pending(), "Nothing was to be sent to this machine.");

        // And having been found, the row is gone.
        Assert.Empty(await StoredAsync(host, signed.Login));
    }

    [Fact]
    public async Task A_person_keeps_the_newest_browsers_up_to_the_limit()
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushmany", host);

        string[] browsers = Enumerable.Range(1, PushEndpointRules.MaxPerUser + 2)
            .Select(number => $"https://fcm.googleapis.com/fcm/send/{signed.Login}-{number:00}")
            .ToArray();

        foreach (string endpoint in browsers)
            Assert.Equal(HttpStatusCode.NoContent, (await SubscribeAsync(signed.Client, endpoint)).StatusCode);

        // The two oldest gave way to the two newest.
        Assert.Equal(browsers[2..], await StoredAsync(host, signed.Login));

        // A browser already known is updated in place and costs nobody theirs.
        Assert.Equal(HttpStatusCode.NoContent, (await SubscribeAsync(signed.Client, browsers[2])).StatusCode);
        Assert.Equal(browsers[2..], await StoredAsync(host, signed.Login));

        // Somebody else's browsers are not counted against this person.
        var neighbour = await api.SignInAsync("pushnext", host);

        Assert.Equal(
            HttpStatusCode.NoContent,
            (await SubscribeAsync(neighbour.Client, $"https://fcm.googleapis.com/fcm/send/{neighbour.Login}")).StatusCode);
        Assert.Equal(browsers[2..], await StoredAsync(host, signed.Login));
    }

    [Fact]
    public async Task An_address_another_account_holds_moves_only_with_the_keys_it_was_given()
    {
        await using var host = WithPush();

        var owner = await api.SignInAsync("pushkeys", host);
        var other = await api.SignInAsync("pushnokeys", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{owner.Login}-keys";

        Assert.Equal(HttpStatusCode.NoContent, (await SubscribeAsync(owner.Client, endpoint)).StatusCode);

        // The same address with keys of another browser: not that browser.
        var stranger = BodyWith(endpoint, "p256dh", VapidHelper.GenerateVapidKeys().PublicKey);

        stranger["auth"] = "AAAAAAAAAAAAAAAAAAAAAA";

        var refused = await other.Client.PutAsJsonAsync(Subscription, stranger, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal([endpoint], await StoredAsync(host, owner.Login));
        Assert.Empty(await StoredAsync(host, other.Login));

        // One key alone is not the browser either.
        var half = BodyWith(endpoint, "auth", "AAAAAAAAAAAAAAAAAAAAAA");

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await other.Client.PutAsJsonAsync(Subscription, half, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal([endpoint], await StoredAsync(host, owner.Login));

        // The same browser, somebody else signed in on it: it follows them.
        Assert.Equal(HttpStatusCode.NoContent, (await SubscribeAsync(other.Client, endpoint)).StatusCode);
        Assert.Empty(await StoredAsync(host, owner.Login));
        Assert.Equal([endpoint], await StoredAsync(host, other.Login));
    }

    private const string Key = "BNcRdreALRFXTkOOUHK1EtK2wtaz5Ry4YfYCA_0QTpQtUbVlUls0VJXg7A8u-Ts1XbjhazAkj7I99e8QcYP7DkM";
    private const string Secret = "tBHItJI5svbpez7KI4CCXg";

    /// <summary>A body as the browser sends it, with one field said otherwise.</summary>
    private static Dictionary<string, object> BodyWith(string endpoint, string field, object value)
    {
        var body = new Dictionary<string, object>
        {
            ["endpoint"] = endpoint,
            ["p256dh"] = Key,
            ["auth"] = Secret,
            ["time_zone"] = "Europe/Kyiv",
            ["language"] = "ru",
            ["notify_tomorrow"] = false,
            ["notify_unclosed"] = false,
            ["notify_payday"] = false,
            ["notify_digest"] = false,
            ["notify_overtime"] = false,
            ["notify_at"] = "19:00",
        };

        body[field] = value;

        return body;
    }

    /// <summary>Each field something a browser never sends: far too long, or the right length and the wrong thing.</summary>
    public static TheoryData<string, string> NotWhatABrowserSends => new()
    {
        { "p256dh", Key + new string('A', 100_000) },
        { "p256dh", Key + "A" },
        { "p256dh", new string('A', 87) },
        { "p256dh", Key[..86] + "*" },
        { "p256dh", "" },
        { "auth", Secret + new string('A', 100_000) },
        { "auth", Secret[..21] },
        { "auth", Secret[..21] + "+" },
        { "time_zone", new string('x', 100_000) },
        { "time_zone", "Europe/" + new string('x', 60) },
        { "time_zone", "Europe/Kyiv; DROP TABLE" },
        { "time_zone", "<script>" },
        { "time_zone", "" },
        { "language", new string('x', 100_000) },
        { "language", "de" },
        { "language", "" },
        { "notify_at", new string('9', 100_000) },
        { "notify_at", "25:00" },
        { "notify_at", "evening" },
    };

    [Theory]
    [MemberData(nameof(NotWhatABrowserSends))]
    public async Task A_field_a_browser_would_not_send_is_refused_and_nothing_is_stored(string field, string value)
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushfield", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{signed.Login}";

        var refused = await signed.Client.PutAsJsonAsync(
            Subscription, BodyWith(endpoint, field, value), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Empty(await StoredAsync(host, signed.Login));
    }

    [Fact]
    public async Task What_browsers_do_send_is_kept_and_the_time_as_a_time_of_day()
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushfine", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{signed.Login}";

        // Padded keys, which the encoding allows, and every language there are words in.
        foreach (var (field, value) in new (string, string)[]
                 {
                     ("p256dh", Key + "="), ("auth", Secret + "=="),
                     ("language", "en"), ("language", "uk"), ("time_zone", "America/New_York"),
                     ("notify_at", "07:30:00"),
                 })
        {
            var stored = await signed.Client.PutAsJsonAsync(
                Subscription, BodyWith(endpoint, field, value), TestContext.Current.CancellationToken);

            Assert.True(stored.StatusCode == HttpStatusCode.NoContent, $"{(int)stored.StatusCode} for {field} {value}");
        }

        string at = await InDatabaseAsync(host, db => db.PushSubscriptions
            .Where(row => row.Endpoint == endpoint)
            .Select(row => row.NotifyAt)
            .SingleAsync(TestContext.Current.CancellationToken));

        Assert.Equal("07:30", at);
    }

    [Theory]
    // Known here: kept as named.
    [InlineData("Europe/Kyiv", "Europe/Kyiv")]
    [InlineData("America/New_York", "America/New_York")]
    // What Chrome says when it cannot tell, and a name from nowhere: the
    // fallback, rather than a refusal that leaves the browser without reminders.
    [InlineData("Etc/Unknown", "Europe/Kyiv")]
    [InlineData("Mars/Olympus_Mons", "Europe/Kyiv")]
    public async Task A_zone_is_kept_as_named_where_this_server_knows_it_and_as_the_fallback_where_not(string named, string kept)
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushzone", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{signed.Login}";

        var stored = await signed.Client.PutAsJsonAsync(
            Subscription, BodyWith(endpoint, "time_zone", named), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);

        string zone = await InDatabaseAsync(host, db => db.PushSubscriptions
            .Where(row => row.Endpoint == endpoint)
            .Select(row => row.TimeZone)
            .SingleAsync(TestContext.Current.CancellationToken));

        Assert.Equal(kept, zone);
    }

    [Theory]
    // The old names Chrome still sends: whatever this server's tz data holds,
    // they are stored, and stored as a zone it has the clock of.
    [InlineData("Europe/Kiev")]
    [InlineData("Asia/Calcutta")]
    [InlineData("UTC")]
    public async Task An_old_or_short_zone_name_is_never_refused(string named)
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushold", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{signed.Login}";

        var stored = await signed.Client.PutAsJsonAsync(
            Subscription, BodyWith(endpoint, "time_zone", named), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, stored.StatusCode);

        string zone = await InDatabaseAsync(host, db => db.PushSubscriptions
            .Where(row => row.Endpoint == endpoint)
            .Select(row => row.TimeZone)
            .SingleAsync(TestContext.Current.CancellationToken));

        Assert.True(TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _), zone);
    }

    private static async Task<bool> KeptAsync(HttpClient client, string endpoint)
    {
        var answer = await client.PostAsJsonAsync(
            Subscription + "/check", new { endpoint }, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);

        var body = await answer.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(TestContext.Current.CancellationToken);

        return body.GetProperty("kept").GetBoolean();
    }

    [Fact]
    public async Task A_browser_can_ask_whether_it_is_still_sent_to()
    {
        await using var host = WithPush();

        var signed = await api.SignInAsync("pushkept", host);
        var neighbour = await api.SignInAsync("pushkeptnext", host);
        string endpoint = $"https://fcm.googleapis.com/fcm/send/{signed.Login}";

        Assert.False(await KeptAsync(signed.Client, endpoint));

        Assert.Equal(HttpStatusCode.NoContent, (await SubscribeAsync(signed.Client, endpoint)).StatusCode);

        Assert.True(await KeptAsync(signed.Client, endpoint));

        // Under another account the same browser is nobody's to know about.
        Assert.False(await KeptAsync(neighbour.Client, endpoint));

        // Dropped by the server, as a sweep drops an address the push service
        // no longer knows: the browser still holds it and is told it is gone.
        await InDatabaseAsync(host, db => db.PushSubscriptions
            .Where(row => row.Endpoint == endpoint)
            .ExecuteDeleteAsync(TestContext.Current.CancellationToken));

        Assert.False(await KeptAsync(signed.Client, endpoint));

        // An address longer than any is refused rather than looked up.
        var tooLong = await signed.Client.PostAsJsonAsync(
            Subscription + "/check",
            new { endpoint = endpoint + new string('a', PushEndpointRules.MaxLength) },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
    }
}
