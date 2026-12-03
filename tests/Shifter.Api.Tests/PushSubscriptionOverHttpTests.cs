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
}
