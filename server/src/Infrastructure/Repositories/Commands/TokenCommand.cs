using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Infrastructure.Repositories.Interfaces;

namespace Shifter.Infrastructure.Repositories.Commands;

public class TokenCommand : ITokenCommand
{
    /// <summary>How long a spent token is kept.</summary>
    public static readonly TimeSpan RevokedRetention = TimeSpan.FromDays(30);

    private readonly TokensDbContext _db;
    private readonly SessionGate? _gate;

    public TokenCommand(TokensDbContext db, SessionGate? gate = null)
    {
        _db = db;
        _gate = gate;
    }

    public async Task<bool> AddAsync(JwtToken token, CancellationToken ct)
    {
        await _db.AddAsync(token, ct);
        return await _db.SaveChangesAsync(ct) > 0;
    }

    public Task<bool> RotateAsync(JwtToken spent, JwtToken next, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            DateTime now = DateTime.UtcNow;

            // A retry starts over with the successor not yet stored.
            _db.Entry(next).State = EntityState.Detached;
            next.Id = 0;
            next.SessionId = spent.SessionId;

            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // The token is spent only if nobody spent it first. Two requests
            // carrying the same token can both have read it as live; the
            // second of these updates waits on the first one's row lock, reads
            // the row again once that commits, and finds nothing left to
            // spend. Only the request that spent the token gets a successor.
            int spentNow = await _db.Tokens
                .Where(token => token.Id == spent.Id && token.RevokedAt == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, now), ct);

            if (spentNow == 0)
            {
                await transaction.RollbackAsync(ct);

                // A retry after a commit whose answer was lost finds the token
                // spent by its own first attempt, and the successor stored.
                return await _db.Tokens.AnyAsync(token => token.Token == next.Token, ct);
            }

            await _db.AddAsync(next, ct);
            await _db.SaveChangesAsync(ct);

            // One transaction: the spent row and its successor land together,
            // and a request checking the sign-in in between finds either the
            // old row live or the new one, never neither.
            await transaction.CommitAsync(ct);

            // The loaded copy is brought in line with the row without being
            // marked for another write.
            if (_db.Entry(spent).State != EntityState.Detached) _db.Entry(spent).State = EntityState.Detached;
            spent.Revoke(now);

            return true;
        });

    public async Task RevokeAsync(JwtToken token, CancellationToken ct)
    {
        token.Revoke(DateTime.UtcNow);

        await _db.SaveChangesAsync(ct);

        _gate?.Forget(token.SessionId);
    }

    public async Task<int> RevokeSessionAsync(int userId, Guid sessionId, CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;

        int revoked = await _db.Tokens
            .Where(token => token.UserId == userId && token.SessionId == sessionId && token.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(token => token.RevokedAt, now), ct);

        _gate?.Forget(sessionId);

        return revoked;
    }

    public async Task<int> RevokeAllAsync(int userId, CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;

        int revoked = await _db.Tokens
            .Where(token => token.UserId == userId && token.RevokedAt == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.RevokedAt, now),
                ct);

        _gate?.ForgetUser(userId);

        return revoked;
    }

    public async Task<int> RevokeAllExceptAsync(int userId, Guid keep, CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;

        int revoked = await _db.Tokens
            .Where(token => token.UserId == userId && token.RevokedAt == null && token.SessionId != keep)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(token => token.RevokedAt, now),
                ct);

        _gate?.ForgetUser(userId);

        return revoked;
    }

    public async Task<int> DeleteAllAsync(int userId, CancellationToken ct)
    {
        int deleted = await _db.Tokens
            .Where(token => token.UserId == userId)
            .ExecuteDeleteAsync(ct);

        _gate?.ForgetUser(userId);

        return deleted;
    }

    public async Task DeleteExpiredAsync(int userId, CancellationToken ct)
    {
        DateTime now = DateTime.UtcNow;
        DateTime cutoff = now - RevokedRetention;

        await _db.Tokens
            .Where(token => token.UserId == userId
                && token.ExpiresAt <= now
                && (token.RevokedAt == null || token.RevokedAt <= cutoff))
            .ExecuteDeleteAsync(ct);
    }

    public async Task<int> DeleteExpiredAsync(CancellationToken ct)
    {
        // A month past expiry, whoever the row belonged to: the per-user
        // sweep above only runs when that person signs in again, and an
        // account that was deleted, or a demonstration that was swept, never
        // does.
        DateTime cutoff = DateTime.UtcNow - RevokedRetention;

        return await _db.Tokens
            .Where(token => token.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(ct);
    }
}
