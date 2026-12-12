using Shifter.Domain.Entities;

namespace Shifter.Application.Common.Repositories;

public interface ITokenQuery
{
    /// <summary>Looks a refresh token up by the hash of the value the client presented.</summary>
    public Task<JwtToken?> GetByHashAsync(string hash, CancellationToken ct);

    /// <summary>Whether a rotation already replaced this token: a later row of the same sign-in exists.</summary>
    public Task<bool> WasRotatedAsync(JwtToken token, CancellationToken ct);

    /// <summary>The refresh tokens still good at <paramref name="now"/>, one per device signed in, newest first.</summary>
    public Task<JwtToken[]> GetLiveAsync(int userId, DateTime now, CancellationToken ct);

    /// <summary>The sign-in one of the person's own rows belongs to; null when the row is not theirs or not there.</summary>
    public Task<Guid?> GetSessionIdAsync(int userId, int tokenId, CancellationToken ct);
}
