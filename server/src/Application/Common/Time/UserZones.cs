using Microsoft.EntityFrameworkCore;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Common.Time;

/// <summary>Where people have said they are, for anything that has to work out their date without them there to ask.</summary>
public static class UserZones
{
    /// <summary>Where each person said they are: the newest phone, else a browser, else the Telegram chat. Three reads, however many people are asked about.</summary>
    public static async Task<Dictionary<int, string>> OfAsync(
        ShifterDbContext db,
        int[] users,
        CancellationToken ct)
    {
        var phones = await db.DeviceTokens
            .AsNoTracking()
            .Where(device => users.Contains(device.UserId))
            .OrderByDescending(device => device.LastSeenAt)
            .Select(device => new { device.UserId, device.TimeZone })
            .ToArrayAsync(ct);

        var browsers = await db.PushSubscriptions
            .AsNoTracking()
            .Where(subscription => users.Contains(subscription.UserId))
            .OrderByDescending(subscription => subscription.CreatedAt)
            .Select(subscription => new { subscription.UserId, subscription.TimeZone })
            .ToArrayAsync(ct);

        var chats = await db.TelegramLinks
            .AsNoTracking()
            .Where(link => users.Contains(link.UserId))
            .Select(link => new { link.UserId, link.TimeZone })
            .ToArrayAsync(ct);

        Dictionary<int, string> zones = [];

        foreach (var row in phones.Concat(browsers).Concat(chats)) zones.TryAdd(row.UserId, row.TimeZone);

        return zones;
    }

    /// <summary>The zone one person's hours are measured in: the one they said they are in, else the app's.</summary>
    /// <remarks>The same order as above — the newest phone, else the newest browser, else the chat — asked in one round
    /// trip: a day is saved with somebody waiting for it, and its query budget has no room for three.</remarks>
    public static async Task<TimeZoneInfo> OfAsync(ShifterDbContext db, AppClock clock, int user, CancellationToken ct)
    {
        string? said = await db.DeviceTokens
            .AsNoTracking()
            .Where(device => device.UserId == user)
            .Select(device => new { Rank = 0, device.TimeZone, At = device.LastSeenAt })
            .Concat(db.PushSubscriptions
                .AsNoTracking()
                .Where(subscription => subscription.UserId == user)
                .Select(subscription => new { Rank = 1, subscription.TimeZone, At = subscription.CreatedAt }))
            .Concat(db.TelegramLinks
                .AsNoTracking()
                .Where(link => link.UserId == user)
                .Select(link => new { Rank = 2, link.TimeZone, At = link.LinkedAt }))
            .OrderBy(row => row.Rank)
            .ThenByDescending(row => row.At)
            .Select(row => row.TimeZone)
            .FirstOrDefaultAsync(ct);

        return clock.ZoneOr(said);
    }
}
