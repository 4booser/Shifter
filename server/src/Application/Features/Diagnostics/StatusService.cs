using System.Diagnostics;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Diagnostics;

/// <summary>How often one screen was opened over a stretch of days.</summary>
public sealed record ScreenTally(string screen, int opens);

/// <summary>What the service keeps about itself: whether its database answers, and how often each screen is opened.</summary>
public sealed class StatusService
{
    /// <summary>The screens this will count.</summary>
    private static readonly HashSet<string> Screens =
    [
        "calendar", "schedule", "gigs", "payouts", "stats", "report", "assistant",
        "bank", "account", "team", "day", "templates", "year", "cv", "payslip", "roster",
    ];

    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;

    public StatusService(ShifterDbContext db, AppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>Counts one open of a screen today; a name that is not one of the screens is not counted.</summary>
    public async Task CountOpenAsync(string? name, CancellationToken ct)
    {
        var screen = (name ?? string.Empty).Trim().ToLowerInvariant();

        if (!Screens.Contains(screen)) return;

        var day = _clock.Today;

        // An upsert rather than a row per open: a table of events is how a
        // counter quietly becomes a log of who did what and when, even when
        // nobody meant it to.
        var rows = await _db.ScreenOpens
            .Where(row => row.Day == day && row.Screen == screen)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Count, row => row.Count + 1), ct);

        if (rows > 0) return;

        _db.ScreenOpens.Add(new ScreenOpen
        {
            Day = day,
            Screen = screen,
            Count = 1,
        });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two opens in the same millisecond raced for the first row of
            // the day. The other one won; the count is one short and
            // nothing about that is worth an error page.
        }
    }

    /// <summary>The counters between two days, both included, the most opened first.</summary>
    public async Task<ScreenTally[]> OpensAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var rows = await _db.ScreenOpens
            .AsNoTracking()
            .Where(row => row.Day >= from && row.Day <= to)
            .GroupBy(row => row.Screen)
            .Select(group => new { Screen = group.Key, Opens = group.Sum(row => row.Count) })
            .OrderByDescending(row => row.Opens)
            .ToArrayAsync(ct);

        return rows.Select(row => new ScreenTally(row.Screen, row.Opens)).ToArray();
    }

    /// <summary>A round trip to the database, timed — the only honest liveness answer.</summary>
    public async Task<(bool Ok, long Ms)> PingAsync(CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();

        try
        {
            var ok = await _db.Database.CanConnectAsync(ct);

            return (ok, clock.ElapsedMilliseconds);
        }
        catch
        {
            return (false, clock.ElapsedMilliseconds);
        }
    }
}
