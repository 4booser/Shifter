using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Push;

/// <summary>The phones an account is notified on: each registers the Expo push address it was given, with its settings.</summary>
public sealed class PushDevices
{
    /// <summary>Kept in place of a hash on a row that moved between accounts before it had a secret: no secret claims it, and it goes on moving.</summary>
    private const string MovedWithoutSecret = "moved-without-secret";

    private readonly ShifterDbContext _db;
    private readonly ILogger<PushDevices> _logger;

    public PushDevices(ShifterDbContext db, ILogger<PushDevices> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>The zone a phone says it is in, or Kyiv where it says nothing the server knows.</summary>
    public static string Zone(string? name)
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

    /// <summary>A phone registering its push address for the account signed in on it, or changing its settings.</summary>
    public async Task<DeviceSettingsDto> RegisterAsync(int userId, DeviceTokenDto request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.token) || !request.token.StartsWith("ExponentPushToken["))
            throw new ValidationException("That is not an Expo push token.", ErrorCodes.PushToken);

        // The column carries a unique index, and Postgres refuses a btree entry
        // past about 2 700 bytes — so an over-long token answered 500 rather
        // than 400. A real Expo token is under a hundred characters.
        if (request.token.Length > 200)
            throw new ValidationException("That is not an Expo push token.", ErrorCodes.PushToken);

        if (request.platform?.Length > 32 || request.language?.Length > 16)
            throw new ValidationException("Platform and language must be short.", ErrorCodes.FieldTooLong);

        // Made once per installation by the app: a random value, never a
        // word anybody chose, so a bound on its length is all there is to say.
        if (request.install_secret is { Length: < 16 or > 128 })
            throw new ValidationException("That is not an installation secret.", ErrorCodes.PushSecret);

        string? secretHash = request.install_secret is null ? null : InstallSecretHash(request.install_secret);
        var existing = await _db.DeviceTokens.FirstOrDefaultAsync(device => device.Token == request.token, ct);

        if (existing is null)
        {
            _db.DeviceTokens.Add(new DeviceToken
            {
                UserId = userId,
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

            if (existing.UserId != userId)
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
                        userId);

                    throw new ConflictException("This phone is registered to another account.", ErrorCodes.PushTaken);
                }

                _logger.LogInformation(
                    "Device token moved from user {From} to user {To}",
                    existing.UserId,
                    userId);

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

            existing.UserId = userId;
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

        return new DeviceSettingsDto(row.TimeZone, row.NotifyAt, row.NotifyTomorrow, row.NotifyPayday, row.NotifyUnclosed);
    }

    /// <summary>Takes a phone off the account, when it is this account's.</summary>
    public Task ForgetAsync(int userId, string? token, CancellationToken ct)
        => _db.DeviceTokens
            .Where(device => device.Token == token && device.UserId == userId)
            .ExecuteDeleteAsync(ct);

    /// <summary>Takes every phone off the account.</summary>
    public Task ForgetAllAsync(int userId, CancellationToken ct)
        => _db.DeviceTokens.Where(device => device.UserId == userId).ExecuteDeleteAsync(ct);

    /// <summary>Hex SHA-256: the secret is random and long, so a fast hash is all it needs.</summary>
    private static string InstallSecretHash(string secret)
        => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret)));

    private static bool SameSecret(string stored, string? presented)
        => presented is not null
            && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.ASCII.GetBytes(stored),
                System.Text.Encoding.ASCII.GetBytes(presented));
}
