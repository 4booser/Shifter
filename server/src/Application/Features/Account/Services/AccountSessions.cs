using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Repositories;

namespace Shifter.Application.Features.Account.Services;

/// <summary>One device holding a key to the account, as the account page lists it.</summary>
public sealed record AccountSession(int id, DateTime created_at, DateTime expires_at, string? user_agent);

/// <summary>The devices holding a key to an account: every live refresh token, wearing the browser label it signed in with.</summary>
public sealed class AccountSessions
{
    // Through the token repositories and nothing else: ending a sign-in has
    // to tell the session gate as well, and only the command does.
    private readonly ITokenQuery _query;
    private readonly ITokenCommand _command;

    public AccountSessions(ITokenQuery query, ITokenCommand command)
    {
        _query = query;
        _command = command;
    }

    public async Task<AccountSession[]> ListAsync(int userId, CancellationToken ct)
        => (await _query.GetLiveAsync(userId, DateTime.UtcNow, ct))
            .Select(token => new AccountSession(token.Id, token.CreatedAt, token.ExpiresAt, token.UserAgent))
            .ToArray();

    /// <summary>Ends the sign-in the listed row belongs to.</summary>
    public async Task RevokeAsync(int userId, int id, CancellationToken ct)
    {
        var sessionId = await _query.GetSessionIdAsync(userId, id, ct)
            ?? throw new NotFoundException("Session does not exist.", ErrorCodes.SessionMissing);

        // The whole sign-in, not the one row: the device may have renewed
        // since the list was read, and the row the list showed is then
        // already spent while its successor carries on. Its access tokens
        // stop with it.
        await _command.RevokeSessionAsync(userId, sessionId, ct);
    }

    /// <summary>Ends every sign-in the account has, and their access tokens with them.</summary>
    public Task EndAllAsync(int userId, CancellationToken ct)
        => _command.RevokeAllAsync(userId, ct);
}
