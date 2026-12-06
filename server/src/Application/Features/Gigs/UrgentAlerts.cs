using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Gigs;

/// <summary>Telling the right few people that somebody has not turned up.</summary>
public sealed class UrgentAlerts
{
    /// <summary>Nobody is told about more than this many in one evening, however busy a night gets.</summary>
    private const int MostPerDay = 2;

    /// <summary>How far back an evening's alerts are counted.</summary>
    private static readonly TimeSpan Evening = TimeSpan.FromHours(12);

    /// <summary>How long a sent alert is kept: long enough to be counted, and nothing anybody needs after that.</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromDays(2);

    /// <summary>The advisory lock every count and the alerts it allows are written under: a key of its own, in the single-key space no two-key lock shares.</summary>
    private const long Counting = 0x5568_6966_7447_6967;

    private readonly ShifterDbContext _db;
    private readonly IPushNotifier _push;
    private readonly AppClock _clock;

    public UrgentAlerts(ShifterDbContext db, IPushNotifier push, AppClock clock)
    {
        _db = db;
        _push = push;
        _clock = clock;
    }

    public async Task RaiseAsync(GigListing gig, CancellationToken ct)
    {
        // The board shows a demonstration's listings to nobody else, so nobody
        // else is woken for one either.
        if (await _db.Users.AnyAsync(user => user.Id == gig.OwnerUserId && user.DemoUntil != null, ct)) return;

        // Looking for work, in this trade, in this city. The card is the
        // consent; without one nobody hears about this at all.
        GigSeeker[] seekers = await _db.GigSeekers
            .AsNoTracking()
            .Where(seeker => seeker.IsActive
                && seeker.UserId != gig.OwnerUserId
                && seeker.City.ToLower() == gig.City.ToLower()
                // A card the board no longer shows is nobody waiting for work.
                && seeker.HiddenAt == null
                && seeker.User!.GigBannedAt == null
                // Nobody hears about a listing the board would not show them:
                // the venue blocked them, or they hid the venue's listings.
                && !_db.GigBlocks.Any(block =>
                    (block.UserId == seeker.UserId && block.BlockedUserId == gig.OwnerUserId && block.Kind != GigReportKind.Seeker)
                    || (block.UserId == gig.OwnerUserId && block.BlockedUserId == seeker.UserId)))
            .ToArrayAsync(ct);

        int[] wanted = seekers
            .Where(seeker => seeker.CategoriesCsv
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(gig.Category.ToString(), StringComparer.OrdinalIgnoreCase))
            .Select(seeker => seeker.UserId)
            .ToArray();

        if (wanted.Length == 0) return;

        // And free that day. Somebody already on shift cannot take this one,
        // and telling them anyway is the fastest way to teach them that these
        // notifications are not worth reading.
        int[] busy = await _db.Days
            .AsNoTracking()
            .Where(day => wanted.Contains(day.UserId)
                && day.Date == gig.Date
                && day.Shifts!.Any())
            .Select(day => day.UserId)
            .Distinct()
            .ToArrayAsync(ct);

        int[] free = wanted.Except(busy).ToArray();

        if (free.Length == 0) return;

        int[] told = await CountedInAsync(free, ct);

        string when = $"{gig.StartTime:HH\\:mm}";

        foreach (int userId in told)
        {
            await _push.NotifyAsync(
                userId,
                language => language switch
                {
                    "ru" => ("Срочно нужен человек", $"{gig.Venue}, сегодня с {when}. {gig.Title}."),
                    "uk" => ("Терміново потрібна людина", $"{gig.Venue}, сьогодні з {when}. {gig.Title}."),
                    _ => ("Somebody is needed tonight", $"{gig.Venue}, from {when} today. {gig.Title}."),
                },
                "/gigs",
                ct);
        }
    }

    /// <summary>Of these people, the ones still under the evening's allowance, written down as told before anybody is.</summary>
    /// <remarks>
    /// Counted per person who was told. A count of the listings that went out
    /// says nothing about who heard of them, and a seeker in a busy city heard
    /// of every one. The count and the rows it allows are one step under a
    /// lock: two listings going up at once would otherwise both find room for
    /// the same person. An urgent listing is a rare thing, so one lock for all
    /// of them costs nothing. Written before the pushes go, so a push that
    /// fails still counts: better one alert short than one too many.
    /// </remarks>
    private Task<int[]> CountedInAsync(int[] people, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            DateTime now = _clock.UtcNow;
            DateTime since = now - Evening;
            DateTime forgotten = now - Kept;

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            await _db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({Counting})", ct);

            Dictionary<int, int> already = await _db.GigUrgentAlerts
                .AsNoTracking()
                .Where(alert => people.Contains(alert.UserId) && alert.SentAt >= since)
                .GroupBy(alert => alert.UserId)
                .Select(group => new { UserId = group.Key, Count = group.Count() })
                .ToDictionaryAsync(row => row.UserId, row => row.Count, ct);

            int[] room = people.Where(user => already.GetValueOrDefault(user) < MostPerDay).ToArray();

            if (room.Length > 0)
            {
                // Straight to the table: nothing of this belongs in the
                // context the listing was saved through.
                await _db.Database.ExecuteSqlInterpolatedAsync(
                    $"""INSERT INTO "GigUrgentAlerts" ("UserId", "SentAt") SELECT unnest({room}), {now}""",
                    ct);
            }

            await _db.GigUrgentAlerts
                .Where(alert => alert.SentAt < forgotten)
                .ExecuteDeleteAsync(ct);

            await transaction.CommitAsync(ct);

            return room;
        });
}
