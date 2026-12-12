using System.Collections.Concurrent;

using Microsoft.EntityFrameworkCore;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Infrastructure;

/// <summary>What an access token's state is behind its signature.</summary>
public enum SessionState
{
    Live,

    /// <summary>The account it was issued to is gone.</summary>
    AccountGone,

    /// <summary>The sign-in it belongs to was ended: signed out, thrown out from the devices list, or ended with every other one.</summary>
    Ended,
}

/// <summary>
/// Whether an access token still stands for something: the account it names
/// exists, and the sign-in it was issued to has not been ended. A signature
/// and an expiry say neither, and a token outliving both is a quarter of an
/// hour of somebody else's hands in the account.
///
/// The answers are kept for a few seconds. The server has one processor, and
/// a query for every request would be a cost paid on every request to catch
/// what happens a few times a day. Whatever ends a sign-in or an account in
/// this process says so here, so the change is seen at once rather than when
/// the answer goes stale.
/// </summary>
public sealed class SessionGate
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    /// <summary>Past this many remembered answers the stale ones are swept out on the way.</summary>
    private const int Crowd = 10_000;

    private sealed record Answer(bool Yes, int UserId, DateTime At);

    private readonly ConcurrentDictionary<int, Answer> _accounts = new();
    private readonly ConcurrentDictionary<Guid, Answer> _sessions = new();
    private readonly Func<DateTime> _now;

    /// <summary>Moves on every change. An answer read from the database while it moved may predate the change, so it is used once and not kept.</summary>
    private long _generation;

    public SessionGate(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.UtcNow);

    public async ValueTask<SessionState> CheckAsync(
        int userId,
        Guid? sessionId,
        IServiceProvider services,
        CancellationToken ct)
    {
        bool exists = await AskAsync(_accounts, userId, userId, () =>
            services.GetRequiredService<ShifterDbContext>().Users
                .AnyAsync(user => user.Id == userId, ct));

        if (!exists) return SessionState.AccountGone;

        // A token issued before sign-ins had an id names none; it runs out
        // within a quarter of an hour of the release that started adding it.
        if (sessionId is not Guid id) return SessionState.Live;

        // A rotation spends the old row and writes the next one in the same
        // transaction, so a sign-in in use always has exactly one live row,
        // and a token from before the latest rotation still finds it.
        bool live = await AskAsync(_sessions, id, userId, () =>
            services.GetRequiredService<ShifterDbContext>().Tokens
                .AnyAsync(token => token.SessionId == id && token.UserId == userId && token.RevokedAt == null, ct));

        return live ? SessionState.Live : SessionState.Ended;
    }

    /// <summary>A sign-in was ended here.</summary>
    public void Forget(Guid sessionId)
    {
        Interlocked.Increment(ref _generation);
        _sessions.TryRemove(sessionId, out _);
    }

    /// <summary>Every sign-in of this account was ended, or the account itself is gone.</summary>
    public void ForgetUser(int userId)
    {
        Interlocked.Increment(ref _generation);
        _accounts.TryRemove(userId, out _);

        foreach (var (key, answer) in _sessions)
            if (answer.UserId == userId) _sessions.TryRemove(key, out _);
    }

    private async ValueTask<bool> AskAsync<TKey>(
        ConcurrentDictionary<TKey, Answer> answers,
        TKey key,
        int userId,
        Func<Task<bool>> ask)
        where TKey : notnull
    {
        DateTime now = _now();

        if (answers.TryGetValue(key, out var known) && now - known.At < Fresh) return known.Yes;

        long before = Interlocked.Read(ref _generation);
        bool yes = await ask();

        if (Interlocked.Read(ref _generation) == before)
        {
            if (answers.Count > Crowd) Sweep(answers, now);

            answers[key] = new Answer(yes, userId, now);

            // A change that landed between the check above and the write is
            // not to be outlived by the answer it made stale.
            if (Interlocked.Read(ref _generation) != before) answers.TryRemove(key, out _);
        }

        return yes;
    }

    private static void Sweep<TKey>(ConcurrentDictionary<TKey, Answer> answers, DateTime now)
        where TKey : notnull
    {
        foreach (var (key, answer) in answers)
            if (now - answer.At >= Fresh) answers.TryRemove(key, out _);
    }
}
