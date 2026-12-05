using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Time;
using Shifter.Application.Features.Push;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Gigs;

/// <summary>Telling the right few people that somebody has not turned up.</summary>
public sealed class UrgentAlerts
{
    /// <summary>Nobody is told about more than this many at once, however busy a night gets.</summary>
    private const int MostPerDay = 2;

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

        // Two an evening, and no more. The count is of alerts already sent
        // today for listings on this date.
        DateTime since = _clock.UtcNow.AddHours(-12);

        int[] alreadyTold = await _db.GigListings
            .AsNoTracking()
            .Where(other => other.Urgent && other.AlertedAt >= since && other.Id != gig.Id)
            .Select(other => other.OwnerUserId)
            .ToArrayAsync(ct);

        string when = $"{gig.StartTime:HH\\:mm}";

        foreach (int userId in wanted.Except(busy))
        {
            if (alreadyTold.Count(id => id == userId) >= MostPerDay) continue;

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
}
