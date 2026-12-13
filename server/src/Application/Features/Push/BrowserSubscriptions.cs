using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Push;

/// <summary>Web push subscriptions: the browser hands over its endpoint and keys, the scheduler does the rest.</summary>
public sealed class BrowserSubscriptions
{
    private readonly ShifterDbContext _db;
    private readonly PushOptions _options;
    private readonly PushSender _sender;

    public BrowserSubscriptions(ShifterDbContext db, IOptions<PushOptions> options, PushSender sender)
    {
        _db = db;
        _options = options.Value;
        _sender = sender;
    }

    /// <summary>Whether this server sends web push at all.</summary>
    public bool Enabled => _options.Enabled;

    /// <summary>The applicationServerKey the browser subscribes against.</summary>
    public string PublicKey => _options.PublicKey;

    /// <summary>Upserts by endpoint: re-subscribing updates, never duplicates.</summary>
    public async Task SubscribeAsync(int userId, PushSubscribeDto? request, CancellationToken ct)
    {
        // The address is where the server will be sending to, so it has to be
        // one a browser's push service gave out.
        if (request is null || !PushEndpointRules.IsAllowed(request.Endpoint))
            throw new ValidationException("That is not a browser push address.", ErrorCodes.PushAddress);

        // The rest is written into a row the scheduler reads for every pass,
        // so each field is held to what a browser actually sends: keys of
        // their known size, a zone name, a language there are words in, a
        // time of day.
        if (!PushSubscriptionRules.IsPublicKey(request.P256dh) || !PushSubscriptionRules.IsAuth(request.Auth))
            throw new ValidationException("Those are not the keys of a browser push subscription.", ErrorCodes.PushKeys);

        if (!PushSubscriptionRules.IsZoneName(request.TimeZone))
            throw new ValidationException("That is not the name of a time zone.", ErrorCodes.TimezoneUnknown);

        string zone = PushSubscriptionRules.ZoneOr(request.TimeZone, PushDevices.Zone(null));

        if (!PushSubscriptionRules.IsLanguage(request.Language))
            throw new ValidationException("Notifications are written in English, Russian or Ukrainian.", ErrorCodes.FieldChoice);

        string notifyAt = PushSubscriptionRules.TimeOfDay(request.NotifyAt)
            ?? throw new ValidationException("The time to send at must be a time of day.", ErrorCodes.TimeFormat);

        var existing = await _db.PushSubscriptions
            .FirstOrDefaultAsync(s => s.Endpoint == request.Endpoint, ct);

        if (existing is not null && existing.UserId != userId)
        {
            // The browser changed hands (a logout and a different login), and
            // the device follows whoever is signed in on it now. The same
            // browser hands over the same keys with its address; an address
            // that arrives with other keys is not that browser, and the
            // subscription stays with the account that has it.
            bool sameBrowser =
                existing.P256dh == request.P256dh
                && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(existing.Auth),
                    System.Text.Encoding.ASCII.GetBytes(request.Auth));

            if (!sameBrowser)
                throw new ConflictException("This browser is registered to another account.", ErrorCodes.PushTaken);

            _db.PushSubscriptions.Remove(existing);
            existing = null;
        }

        if (existing is null)
        {
            existing = new PushSubscription
            {
                UserId = userId,
                Endpoint = request.Endpoint,
                P256dh = request.P256dh,
                Auth = request.Auth,
                TimeZone = zone,
                Language = request.Language,
                NotifyAt = notifyAt,
                CreatedAt = DateTime.UtcNow,
            };
            _db.PushSubscriptions.Add(existing);
        }

        existing.P256dh = request.P256dh;
        existing.Auth = request.Auth;
        existing.TimeZone = zone;
        existing.Language = request.Language;
        existing.NotifyTomorrow = request.NotifyTomorrow;
        existing.NotifyUnclosed = request.NotifyUnclosed;
        existing.NotifyPayday = request.NotifyPayday;
        existing.NotifyDigest = request.NotifyDigest;
        existing.NotifyOvertime = request.NotifyOvertime;
        existing.NotifyAt = notifyAt;

        await _db.SaveChangesAsync(ct);

        // The newest browsers are the ones kept. A browser that re-subscribes
        // gets a new address and leaves its old row behind, so a hard refusal
        // at the limit would one day turn away a person's only browser. After
        // the save rather than before it, so two subscriptions arriving at
        // once cannot both find room.
        int kept = existing.Id;

        await _db.PushSubscriptions
            .Where(s => s.UserId == userId && s.Id != kept)
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .Skip(PushEndpointRules.MaxPerUser - 1)
            .ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// Whether this browser is still on the list. The server drops an address
    /// the push service no longer knows, or one that fails the rule, and the
    /// browser goes on believing it is subscribed: the app asks here when it
    /// starts and subscribes again when the answer is no.
    /// </summary>
    public async Task<bool> IsKeptAsync(int userId, PushCheckDto? request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrEmpty(request.Endpoint) || request.Endpoint.Length > PushEndpointRules.MaxLength)
            throw new ValidationException("That is not a browser push address.", ErrorCodes.PushAddress);

        return await _db.PushSubscriptions
            .AnyAsync(s => s.UserId == userId && s.Endpoint == request.Endpoint, ct);
    }

    public Task UnsubscribeAsync(int userId, string? endpoint, CancellationToken ct)
        => _db.PushSubscriptions
            .Where(s => s.UserId == userId && s.Endpoint == endpoint)
            .ExecuteDeleteAsync(ct);

    /// <summary>Takes every browser off the account.</summary>
    public Task UnsubscribeAllAsync(int userId, CancellationToken ct)
        => _db.PushSubscriptions.Where(subscription => subscription.UserId == userId).ExecuteDeleteAsync(ct);

    /// <summary>Fires a real notification at the account's browsers right now; false when it has none.</summary>
    public async Task<bool> TestAsync(int userId, CancellationToken ct)
    {
        var subscriptions = await _db.PushSubscriptions
            .Where(s => s.UserId == userId)
            .ToListAsync(ct);

        if (subscriptions.Count == 0) return false;

        foreach (var subscription in subscriptions)
        {
            var (title, body) = subscription.Language switch
            {
                "ru" => ("Уведомления работают", "Так будут выглядеть напоминания от Shifter."),
                "uk" => ("Сповіщення працюють", "Так виглядатимуть нагадування від Shifter."),
                _ => ("Notifications are on", "This is what a Shifter reminder looks like."),
            };

            if (!await _sender.SendAsync(subscription, title, body, "/dashboard"))
                _db.PushSubscriptions.Remove(subscription);
        }

        await _db.SaveChangesAsync(ct);

        return true;
    }
}
