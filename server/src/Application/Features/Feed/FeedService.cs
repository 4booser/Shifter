using System.Security.Cryptography;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.business.DTOs;
using Shifter.Application.Features.business.Services.Interfaces;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Feed;

/// <summary>What one calendar subscription holds when it is read: the days and events in its window, the zone they are on the wall clock of, and the moment of reading.</summary>
public sealed record FeedContent(DayDto[] Days, EventDto[] Events, TimeZoneInfo Zone, DateTime Now);

/// <summary>The calendar subscription: a secret link a calendar app polls on its own schedule, and its owner's hold on it.</summary>
public sealed class FeedService
{
    /// <summary>Two months back for context, six ahead for planning.</summary>
    private static readonly (int Back, int Ahead) Range = (62, 186);

    private readonly ShifterDbContext _db;
    private readonly IDayHandler _days;
    private readonly IEventHandler _events;
    private readonly AppClock _clock;

    public FeedService(ShifterDbContext db, IDayHandler days, IEventHandler events, AppClock clock)
    {
        _db = db;
        _days = days;
        _events = events;
        _clock = clock;
    }

    /// <summary>The feed behind a link, or null when no active account holds it.</summary>
    public async Task<FeedContent?> ReadAsync(string token, CancellationToken ct)
    {
        var user = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.FeedToken == token && u.IsActive, ct);

        if (user is null) return null;

        // The window is counted from the person's own today, the zone that
        // places every event in the feed being read first anyway.
        var zone = await UserZones.OfAsync(_db, _clock, user.Id, ct);
        var now = _clock.UtcNow;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(now, zone));
        var from = today.AddDays(-Range.Back);
        var to = today.AddDays(Range.Ahead);

        var days = await _days.ListAsync(user.Id, from, to, ct);
        var events = await _events.ListAsync(user.Id, from, to, ct);

        return new FeedContent(days.days, events, zone, now);
    }

    public Task<string?> CurrentAsync(int userId, CancellationToken ct)
        => _db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.FeedToken)
            .FirstOrDefaultAsync(ct);

    /// <summary>Creates or rotates: the previous link dies either way.</summary>
    public async Task<string> RotateAsync(int userId, CancellationToken ct)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

        await _db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.FeedToken, token), ct);

        return token;
    }

    public Task DisableAsync(int userId, CancellationToken ct)
        => _db.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(u => u.FeedToken, (string?)null), ct);
}
