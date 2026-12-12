using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Push;
using Shifter.Infrastructure.Persistence.DbContexts;
using Entity = Shifter.Domain.Entities.PushSubscription;

namespace Shifter.Api.Controllers;

/// <summary>Web push subscriptions: the browser hands over its endpoint and keys, the scheduler does the rest.</summary>
[Authorize]
[Route("shifter/v1/push")]
public class PushController : ControllerBase
{
    private readonly ShifterDbContext _db;
    private readonly PushOptions _options;
    private readonly PushSender _sender;
    private readonly ILogger<PushController> _logger;

    public PushController(
        ShifterDbContext db,
        IOptions<PushOptions> options,
        PushSender sender,
        ILogger<PushController> logger)
    {
        _db = db;
        _options = options.Value;
        _sender = sender;
        _logger = logger;
    }

    /// <summary>A phone registering its push address.</summary>
    private static string Zone(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "Europe/Kyiv";

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(name).Id;
        }
        catch (Exception exception)
            when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return "Europe/Kyiv";
        }
    }

    /// <summary>"HH:mm", or the evening. A malformed time would silence the phone.</summary>
    private static string At(string? value)
        => TimeOnly.TryParse(value, out var parsed) ? parsed.ToString("HH:mm") : "19:00";

    [HttpPost("device")]
    public async Task<ActionResult<DeviceSettingsDto>> Device(
        [FromBody] DeviceTokenDto request,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.token) || !request.token.StartsWith("ExponentPushToken["))
            throw new ValidationException("That is not an Expo push token.");

        // The column carries a unique index, and Postgres refuses a btree entry
        // past about 2 700 bytes — so an over-long token answered 500 rather
        // than 400. A real Expo token is under a hundred characters.
        if (request.token.Length > 200)
            throw new ValidationException("That is not an Expo push token.");

        if (request.platform?.Length > 32 || request.language?.Length > 16)
            throw new ValidationException("Platform and language must be short.");

        // Made once per installation by the app: a random value, never a
        // word anybody chose, so a bound on its length is all there is to say.
        if (request.install_secret is { Length: < 16 or > 128 })
            throw new ValidationException("That is not an installation secret.");

        string? secretHash = request.install_secret is null ? null : InstallSecretHash(request.install_secret);
        var existing = await _db.DeviceTokens.FirstOrDefaultAsync(device => device.Token == request.token, ct);

        if (existing is null)
        {
            _db.DeviceTokens.Add(new Shifter.Domain.Entities.DeviceToken
            {
                UserId = CurrentUserId(),
                Token = request.token,
                InstallSecretHash = secretHash,
                Platform = request.platform ?? "unknown",
                Language = request.language ?? "ru",
                TimeZone = Zone(request.time_zone),
                NotifyAt = At(request.notify_at),
                NotifyTomorrow = request.notify_tomorrow ?? true,
                NotifyPayday = request.notify_payday ?? true,
                NotifyUnclosed = request.notify_unclosed ?? true,
            });
        }
        else
        {
            bool bound = existing.InstallSecretHash is { } kept && kept != MovedWithoutSecret;

            if (existing.UserId != CurrentUserId())
            {
                // A phone signed into another account must not go on
                // notifying the one before, so the row can follow the token
                // to whoever is signed in on it now. The token alone does not
                // say that this is the same phone; the installation's secret
                // does. A row that has one moves only when it comes along,
                // and the settings it holds stay unanswered otherwise.
                if (bound && !SameSecret(existing.InstallSecretHash!, secretHash))
                {
                    _logger.LogWarning(
                        "Device token of user {Owner} not moved to user {Caller}: another installation",
                        existing.UserId,
                        CurrentUserId());

                    throw new ConflictException("This phone is registered to another account.");
                }

                _logger.LogInformation(
                    "Device token moved from user {From} to user {To}",
                    existing.UserId,
                    CurrentUserId());

                // A row from an app that never sent a secret moves as it
                // always did, and nothing about the move says whose phone it
                // is. So it takes no secret on the way, nor afterwards from
                // the account it moved to: it stays one that moves, and the
                // account it came from can still take it back, until the row
                // goes when somebody signs out on the phone.
                if (!bound) existing.InstallSecretHash = MovedWithoutSecret;
            }
            else if (secretHash is not null && existing.InstallSecretHash != MovedWithoutSecret)
            {
                // The owner's own app: its first secret, on a row it made
                // before it sent one, or a new one after the app was
                // installed again and its store with it.
                existing.InstallSecretHash = secretHash;
            }

            existing.UserId = CurrentUserId();
            existing.Platform = request.platform ?? existing.Platform;
            existing.Language = request.language ?? existing.Language;
            existing.TimeZone = request.time_zone is null ? existing.TimeZone : Zone(request.time_zone);
            existing.NotifyAt = request.notify_at is null ? existing.NotifyAt : At(request.notify_at);
            existing.NotifyTomorrow = request.notify_tomorrow ?? existing.NotifyTomorrow;
            existing.NotifyPayday = request.notify_payday ?? existing.NotifyPayday;
            existing.NotifyUnclosed = request.notify_unclosed ?? existing.NotifyUnclosed;
            existing.LastSeenAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(ct);

        // The settings come back rather than a bare 204, so the screen that
        // draws them has something to draw without a second round trip — and
        // so a phone registering for the first time learns the defaults from
        // the server rather than guessing at them.
        var row = await _db.DeviceTokens.FirstAsync(device => device.Token == request.token, ct);

        return Ok(new DeviceSettingsDto(row.TimeZone, row.NotifyAt, row.NotifyTomorrow, row.NotifyPayday, row.NotifyUnclosed));
    }

    /// <summary>Kept in place of a hash on a row that moved between accounts before it had a secret: no secret claims it, and it goes on moving.</summary>
    private const string MovedWithoutSecret = "moved-without-secret";

    /// <summary>Hex SHA-256: the secret is random and long, so a fast hash is all it needs.</summary>
    private static string InstallSecretHash(string secret)
        => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));

    private static bool SameSecret(string stored, string? presented)
        => presented is not null
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(stored),
                System.Text.Encoding.ASCII.GetBytes(presented));

    /// <summary>The token travels in the body, as the browser's address does below: a path is written to every request log on the way.</summary>
    [HttpDelete("device")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> ForgetDevice([FromBody] ForgetDeviceDto request, CancellationToken ct)
    {
        await _db.DeviceTokens
            .Where(device => device.Token == request.token && device.UserId == CurrentUserId())
            .ExecuteDeleteAsync(ct);

        return NoContent();
    }

    /// <summary>The applicationServerKey the browser subscribes against.</summary>
    [HttpGet("public-key")]
    public ActionResult PublicKey()
        => _options.Enabled ? Ok(new { key = _options.PublicKey }) : NotFound();

    /// <summary>Upserts by endpoint: re-subscribing updates, never duplicates.</summary>
    [HttpPut("subscription")]
    public async Task<ActionResult> Subscribe([FromBody] PushSubscribeDto request, CancellationToken ct)
    {
        if (!_options.Enabled) return NotFound();

        // The address is where the server will be sending to, so it has to be
        // one a browser's push service gave out.
        if (request is null || !PushEndpointRules.IsAllowed(request.Endpoint))
            throw new ValidationException("That is not a browser push address.");

        // The rest is written into a row the scheduler reads for every pass,
        // so each field is held to what a browser actually sends: keys of
        // their known size, a zone name, a language there are words in, a
        // time of day.
        if (!PushSubscriptionRules.IsPublicKey(request.P256dh) || !PushSubscriptionRules.IsAuth(request.Auth))
            throw new ValidationException("Those are not the keys of a browser push subscription.");

        if (!PushSubscriptionRules.IsZoneName(request.TimeZone))
            throw new ValidationException("That is not the name of a time zone.");

        string zone = PushSubscriptionRules.ZoneOr(request.TimeZone, Zone(null));

        if (!PushSubscriptionRules.IsLanguage(request.Language))
            throw new ValidationException("Notifications are written in English, Russian or Ukrainian.");

        string notifyAt = PushSubscriptionRules.TimeOfDay(request.NotifyAt)
            ?? throw new ValidationException("The time to send at must be a time of day.");

        var userId = CurrentUserId();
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
                throw new ConflictException("This browser is registered to another account.");

            _db.PushSubscriptions.Remove(existing);
            existing = null;
        }

        if (existing is null)
        {
            existing = new Entity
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
        await _db.PushSubscriptions
            .Where(s => s.UserId == userId && s.Id != existing.Id)
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .Skip(PushEndpointRules.MaxPerUser - 1)
            .ExecuteDeleteAsync(ct);

        return NoContent();
    }

    /// <summary>
    /// Whether this browser is still on the list. The server drops an address
    /// the push service no longer knows, or one that fails the rule, and the
    /// browser goes on believing it is subscribed: the app asks here when it
    /// starts and subscribes again when the answer is no.
    /// </summary>
    [HttpPost("subscription/check")]
    public async Task<ActionResult<PushCheckAnswer>> Check([FromBody] PushCheckDto request, CancellationToken ct)
    {
        if (!_options.Enabled) return NotFound();

        if (request is null || string.IsNullOrEmpty(request.Endpoint) || request.Endpoint.Length > PushEndpointRules.MaxLength)
            throw new ValidationException("That is not a browser push address.");

        bool kept = await _db.PushSubscriptions
            .AnyAsync(s => s.UserId == CurrentUserId() && s.Endpoint == request.Endpoint, ct);

        return Ok(new PushCheckAnswer(kept));
    }

    [HttpDelete("subscription")]
    public async Task<ActionResult> Unsubscribe([FromBody] PushUnsubscribeDto request, CancellationToken ct)
    {
        await _db.PushSubscriptions
            .Where(s => s.UserId == CurrentUserId() && s.Endpoint == request.Endpoint)
            .ExecuteDeleteAsync(ct);

        return NoContent();
    }

    /// <summary>Fires a real notification at the caller's devices right now.</summary>
    [HttpPost("test")]
    public async Task<ActionResult> Test(CancellationToken ct)
    {
        if (!_options.Enabled) return NotFound();

        var subscriptions = await _db.PushSubscriptions
            .Where(s => s.UserId == CurrentUserId())
            .ToListAsync(ct);

        if (subscriptions.Count == 0) return NotFound();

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

        return NoContent();
    }

    private int CurrentUserId()
    {
        var id = User.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!int.TryParse(id, out var userId))
            throw new UnauthorizedException("Token is missing the required claims.", ErrorCodes.AuthClaims);

        return userId;
    }
}

public record DeviceTokenDto(
    string? token,
    string? platform,
    string? language,
    /// <summary>Where the phone is, so an evening nudge arrives in the evening.</summary>
    string? time_zone = null,
    /// <summary>"HH:mm" the evening nudge is wanted at, on that clock.</summary>
    string? notify_at = null,
    /// <summary>Null leaves the setting alone; the app sends only what changed.</summary>
    bool? notify_tomorrow = null,
    bool? notify_payday = null,
    bool? notify_unclosed = null,
    /// <summary>The installation's own secret, made once and kept in the phone's secure store. Absent from an app older than it.</summary>
    string? install_secret = null);

public record ForgetDeviceDto(string? token);

/// <summary>What the phone is currently set to, so a screen can draw it.</summary>
public record DeviceSettingsDto(
    string time_zone,
    string notify_at,
    bool notify_tomorrow,
    bool notify_payday,
    bool notify_unclosed);
