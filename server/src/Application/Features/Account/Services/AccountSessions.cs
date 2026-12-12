using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Account.Services;

/// <summary>One device holding a key to the account, as the account page lists it.</summary>
public sealed record AccountSession(int id, DateTime created_at, DateTime expires_at, string? user_agent);

/// <summary>The devices holding a key to an account: every live refresh token, wearing the browser label it signed in with.</summary>
public sealed class AccountSessions
{
    private readonly ShifterDbContext _db;
    private readonly ITokenCommand _command;

    public AccountSessions(ShifterDbContext db, ITokenCommand command)
    {
        _db = db;
        _command = command;
    }

    public Task<AccountSession[]> ListAsync(int userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        return _db.Tokens
            .AsNoTracking()
            .Where(token => token.UserId == userId && token.RevokedAt == null && token.ExpiresAt > now)
            .OrderByDescending(token => token.CreatedAt)
            .Select(token => new AccountSession(token.Id, token.CreatedAt, token.ExpiresAt, token.UserAgent))
            .ToArrayAsync(ct);
    }

    /// <summary>Ends the sign-in the listed row belongs to.</summary>
    public async Task RevokeAsync(int userId, int id, CancellationToken ct)
    {
        var sessionId = await _db.Tokens
            .Where(entry => entry.Id == id && entry.UserId == userId)
            .Select(entry => (Guid?)entry.SessionId)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException("Session does not exist.");

        // The whole sign-in, not the one row: the device may have renewed
        // since the list was read, and the row the list showed is then
        // already spent while its successor carries on. Its access tokens
        // stop with it.
        await _command.RevokeSessionAsync(userId, sessionId, ct);
    }
}
