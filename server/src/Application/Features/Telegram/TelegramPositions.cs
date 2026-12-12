using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Shifter.Application.Common.Time;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Telegram;

/// <summary>Where the bot is in its stream of updates, for whichever process polls it.</summary>
public interface ITelegramPosition
{
    /// <summary>The offset to ask getUpdates for: one past the last update any process took, or nought when none was taken lately.</summary>
    Task<long> NextAsync(CancellationToken ct);

    /// <summary>Takes an update for this process to answer: true when no process took it before, here or anywhere else.</summary>
    Task<bool> TakeAsync(long updateId, CancellationToken ct);
}

/// <summary>
/// The bot's place in its updates, kept in the database. Telegram forgets an
/// update only once getUpdates is asked for one past it, and the process that
/// answered it may be gone before it asks: a deploy, a restart, or the bot
/// passing to another process. The next poller used to start from nothing and
/// be handed the last batch again, and the people in it were answered twice.
/// </summary>
/// <remarks>
/// An update is taken before it is answered, by a write that succeeds only
/// while the place is still below it. Of two processes handed the same update
/// in the moment the bot passes between them, one answers it. A process that
/// stops between taking and answering leaves that one message unanswered,
/// which is the lesser failure: an answer twice can be a shift clocked twice.
/// </remarks>
public sealed class TelegramPositions : ITelegramPosition
{
    /// <summary>
    /// How long a place is trusted. Telegram keeps an unread update for a day
    /// at most, so nothing older is waiting to be read twice; and after a week
    /// without updates it may start numbering them anew, lower than the place
    /// kept here, which held for ever would have every new message skipped.
    /// </summary>
    public static readonly TimeSpan Remembered = TimeSpan.FromDays(3);

    private readonly IServiceScopeFactory _scopes;
    private readonly AppClock _clock;
    private readonly long _bot;

    public TelegramPositions(IServiceScopeFactory scopes, AppClock clock, IOptions<TelegramOptions> options)
    {
        _scopes = scopes;
        _clock = clock;
        _bot = TelegramLease.KeyOf(options.Value.BotToken);
    }

    public async Task<long> NextAsync(CancellationToken ct)
    {
        var since = _clock.UtcNow - Remembered;

        using var scope = _scopes.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().TelegramPositions
            .Where(position => position.Bot == _bot && position.TakenAt > since)
            .Select(position => (long?)position.Next)
            .FirstOrDefaultAsync(ct) ?? 0;
    }

    public async Task<bool> TakeAsync(long updateId, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var since = now - Remembered;

        using var scope = _scopes.CreateScope();

        // One statement, so two processes taking the same update cannot both
        // see the place below it: the second waits on the first one's row and
        // then finds the place moved past.
        return await scope.ServiceProvider.GetRequiredService<ShifterDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "TelegramPositions" ("Bot", "Next", "TakenAt") VALUES ({_bot}, {updateId + 1}, {now})
            ON CONFLICT ("Bot") DO UPDATE SET "Next" = excluded."Next", "TakenAt" = excluded."TakenAt"
            WHERE "TelegramPositions"."Next" <= {updateId} OR "TelegramPositions"."TakenAt" <= {since}
            """,
            ct) == 1;
    }
}
