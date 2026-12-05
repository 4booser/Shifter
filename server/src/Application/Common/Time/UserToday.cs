using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Common.Time;

/// <summary>What date it is for a person, on the clock of the place they said they are in, for anything the server has to answer about "today" without a date from them.</summary>
/// <remarks>
/// The date in UTC is still yesterday for the first two or three hours of a
/// night in Kyiv, and the app's own zone is somebody else's day for a person
/// anywhere else. One answer, read through the one clock a test can stop, so
/// every window that ends "today" ends on the same day as the person's screen.
/// A zone is read once a request per person: one request can ask more than once.
/// </remarks>
public sealed class UserToday
{
    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;
    private readonly Dictionary<int, TimeZoneInfo> _zones = [];

    public UserToday(ShifterDbContext db, AppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>The zone one person's day turns over in: the one they said they are in, else the app's.</summary>
    public async Task<TimeZoneInfo> ZoneAsync(int userId, CancellationToken ct)
    {
        if (_zones.TryGetValue(userId, out var known)) return known;

        var zone = await UserZones.OfAsync(_db, _clock, userId, ct);

        _zones[userId] = zone;

        return zone;
    }

    /// <summary>The date on one person's clock.</summary>
    public async Task<DateOnly> OfAsync(int userId, CancellationToken ct)
        => In(await ZoneAsync(userId, ct));

    /// <summary>The wall clock where one person is, for a question that turns on the hour as well as the date.</summary>
    public async Task<DateTime> NowAsync(int userId, CancellationToken ct)
        => TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, await ZoneAsync(userId, ct));

    /// <summary>The date on each person's clock, in three reads however many people are asked about.</summary>
    public async Task<Dictionary<int, DateOnly>> OfAsync(IReadOnlyCollection<int> users, CancellationToken ct)
    {
        int[] unknown = users.Distinct().Where(user => !_zones.ContainsKey(user)).ToArray();

        if (unknown.Length > 0)
        {
            var said = await UserZones.OfAsync(_db, unknown, ct);

            foreach (int user in unknown) _zones[user] = _clock.ZoneOr(said.GetValueOrDefault(user));
        }

        return users.Distinct().ToDictionary(user => user, user => In(_zones[user]));
    }

    private DateOnly In(TimeZoneInfo zone)
        => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, zone));
}
