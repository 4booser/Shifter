using Shifter.Domain.Entities;

namespace Shifter.Infrastructure.Repositories.Interfaces;

public interface ITokenCommand
{
    public Task<bool> AddAsync(JwtToken token, CancellationToken ct);

    /// <summary>Spends a refresh token and stores its successor in one transaction, so the sign-in never looks ended in between. False when the token was already spent by the time this got to it: then nothing is stored.</summary>
    public Task<bool> RotateAsync(JwtToken spent, JwtToken next, CancellationToken ct);

    /// <summary>Spends a refresh token and ends the sign-in it belongs to.</summary>
    public Task RevokeAsync(JwtToken token, CancellationToken ct);

    /// <summary>Ends one sign-in, whichever of its rows the caller holds.</summary>
    public Task<int> RevokeSessionAsync(int userId, Guid sessionId, CancellationToken ct);

    /// <summary>Kills every session the user has.</summary>
    public Task<int> RevokeAllAsync(int userId, CancellationToken ct);

    /// <summary>Kills every session the user has but the one named.</summary>
    public Task<int> RevokeAllExceptAsync(int userId, Guid keep, CancellationToken ct);

    /// <summary>Removes every row the user has, live or spent: for an account that is going away.</summary>
    public Task<int> DeleteAllAsync(int userId, CancellationToken ct);

    /// <summary>Clears rows that can no longer be presented or investigated.</summary>
    public Task DeleteExpiredAsync(int userId, CancellationToken ct);

    /// <summary>The same, for everybody at once.</summary>
    public Task<int> DeleteExpiredAsync(CancellationToken ct);
}
