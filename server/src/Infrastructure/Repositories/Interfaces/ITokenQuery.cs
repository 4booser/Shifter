using Shifter.Domain.Entities;

namespace Shifter.Infrastructure.Repositories.Interfaces;

public interface ITokenQuery
{
    /// <summary>Looks a refresh token up by the hash of the value the client presented.</summary>
    public Task<JwtToken?> GetByHashAsync(string hash, CancellationToken ct);

    /// <summary>Whether a rotation already replaced this token: a later row of the same sign-in exists.</summary>
    public Task<bool> WasRotatedAsync(JwtToken token, CancellationToken ct);
}
