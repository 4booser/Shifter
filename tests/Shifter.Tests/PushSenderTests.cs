using System.Net;
using System.Security.Cryptography;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shifter.Application.Features.Push;

using WebPush;

using Xunit;

using Entity = Shifter.Domain.Entities.PushSubscription;

namespace Shifter.Tests;

/// <summary>The one place a browser notification leaves from. It asks the rule about the address every time, whenever and however the subscription came to be stored.</summary>
public class PushSenderTests
{
    private const string Address = "https://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ:APA91bHPRgkF3JUikC4ENAHEeMrd41Zxv3hVZjC9KtT8OvPVGJ";

    /// <summary>Stands where the push services are and writes down what it was asked.</summary>
    private sealed class Service(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer)
        : HttpMessageHandler
    {
        public Service(HttpStatusCode status)
            : this((_, _) => Task.FromResult(new HttpResponseMessage(status)))
        {
        }

        public List<(HttpMethod Method, Uri? Address)> Asked { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add((request.Method, request.RequestUri));

            return answer(request, ct);
        }
    }

    private static PushSender Sender(HttpMessageHandler service)
    {
        VapidDetails keys = VapidHelper.GenerateVapidKeys();

        return new PushSender(
            Options.Create(new PushOptions { PublicKey = keys.PublicKey, PrivateKey = keys.PrivateKey }),
            NullLogger<PushSender>.Instance,
            service);
    }

    /// <summary>A subscription with keys a browser could have made: a point on the curve and sixteen random bytes.</summary>
    private static Entity Subscription(string endpoint) => new()
    {
        Id = 1,
        UserId = 1,
        Endpoint = endpoint,
        P256dh = VapidHelper.GenerateVapidKeys().PublicKey,
        Auth = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_'),
        TimeZone = "Europe/Kyiv",
        Language = "ru",
        NotifyAt = "19:00",
    };

    [Fact]
    public async Task A_notification_goes_to_the_push_service_once()
    {
        var service = new Service(HttpStatusCode.Created);

        using PushSender sender = Sender(service);

        Assert.True(await sender.SendAsync(Subscription(Address), "Завтра смена", "С 10:00", "/dashboard"));

        var (method, address) = Assert.Single(service.Asked);

        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal(new Uri(Address), address);
    }

    [Theory]
    [InlineData("http://fcm.googleapis.com/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/dQw4w9WgXcQ")]
    [InlineData("https://example.org/push")]
    [InlineData("https://localhost/push")]
    [InlineData("https://127.0.0.1/push")]
    [InlineData("https://[::1]/push")]
    // A name with a letter in it that no name can hold.
    [InlineData("https://a\u0378b.push.apple.com/push")]
    [InlineData("")]
    public async Task A_stored_address_that_is_not_a_push_service_is_never_asked_and_the_subscription_goes(
        string endpoint)
    {
        var service = new Service(HttpStatusCode.Created);

        using PushSender sender = Sender(service);

        // False is what makes every caller drop the row.
        Assert.False(await sender.SendAsync(Subscription(endpoint), "Завтра смена", "С 10:00", "/dashboard"));
        Assert.Empty(service.Asked);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task A_subscription_the_service_no_longer_knows_goes(HttpStatusCode status)
    {
        using PushSender sender = Sender(new Service(status));

        Assert.False(await sender.SendAsync(Subscription(Address), "Завтра смена", "С 10:00", "/dashboard"));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    // Sent on elsewhere: not followed, and not a reason to forget the browser.
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    [InlineData(HttpStatusCode.PermanentRedirect)]
    public async Task A_service_having_a_bad_moment_keeps_the_subscription(HttpStatusCode status)
    {
        var service = new Service(status);

        using PushSender sender = Sender(service);

        Assert.True(await sender.SendAsync(Subscription(Address), "Завтра смена", "С 10:00", "/dashboard"));
        Assert.Single(service.Asked);
    }

    [Fact]
    public async Task A_service_that_cannot_be_reached_keeps_the_subscription()
    {
        using PushSender sender = Sender(new Service((_, _) => throw new HttpRequestException("No route.")));

        Assert.True(await sender.SendAsync(Subscription(Address), "Завтра смена", "С 10:00", "/dashboard"));
    }

    [Fact]
    public async Task With_no_keys_nothing_is_sent_and_nothing_is_dropped()
    {
        var service = new Service(HttpStatusCode.Created);

        using var sender = new PushSender(
            Options.Create(new PushOptions()), NullLogger<PushSender>.Instance, service);

        Assert.True(await sender.SendAsync(Subscription("https://example.org/push"), "a", "b", "/dashboard"));
        Assert.Empty(service.Asked);
    }
}
