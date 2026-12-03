using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;
using WebPush;
using Entity = Shifter.Domain.Entities.PushSubscription;

namespace Shifter.Application.Features.Push;

/// <summary>The single place a notification physically leaves from.</summary>
public sealed class PushSender : IDisposable
{
    private readonly PushOptions _options;
    private readonly ILogger<PushSender> _logger;
    private readonly HttpClient _http;
    private readonly WebPushClient _client;

    /// <param name="transport">Stands where the push services are, for a test. Left out, the sender connects for itself, over <see cref="PushTransport"/>.</param>
    public PushSender(
        IOptions<PushOptions> options,
        ILogger<PushSender> logger,
        HttpMessageHandler? transport = null)
    {
        _options = options.Value;
        _logger = logger;

        // One connection pool for the life of the process, not one per send.
        _http = PushTransport.CreateClient(transport);
        _client = new WebPushClient(_http);
    }

    public bool Enabled => _options.Enabled;

    /// <summary>Sends one notification. False means the subscription is of no further use and the caller drops it.</summary>
    public async Task<bool> SendAsync(Entity subscription, string title, string body, string url)
    {
        if (!_options.Enabled) return true;

        try
        {
            // Asked here as well as when a subscription is stored: a row
            // written before the rule existed is still in the table, and every
            // notification, whoever decided to send it, leaves through this
            // method. Inside the try with the rest, so that nothing a stored
            // row holds can end the pass that came across it.
            if (!PushEndpointRules.IsAllowed(subscription.Endpoint))
            {
                _logger.LogWarning(
                    "Push subscription {Id} dropped: {Host} is not a push service",
                    subscription.Id,
                    PushEndpointRules.HostOf(subscription.Endpoint));

                return false;
            }

            var payload = JsonSerializer.Serialize(new { title, body, url });
            var target = new PushSubscription(subscription.Endpoint, subscription.P256dh, subscription.Auth);
            var vapid = new VapidDetails(_options.Subject, _options.PublicKey, _options.PrivateKey);

            await _client.SendNotificationAsync(target, payload, vapid);

            return true;
        }
        catch (WebPushException exception)
            when (exception.StatusCode is System.Net.HttpStatusCode.NotFound
                or System.Net.HttpStatusCode.Gone)
        {
            return false;
        }
        catch (Exception exception)
        {
            // The push service being briefly unreachable is its problem, not a
            // reason to drop the subscription or crash a scheduler pass.
            _logger.LogWarning(exception, "Push delivery failed for subscription {Id}", subscription.Id);

            return true;
        }
    }

    public void Dispose() => _http.Dispose();
}
