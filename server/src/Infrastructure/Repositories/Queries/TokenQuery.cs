using Microsoft.EntityFrameworkCore;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;
using Shifter.Application.Common.Repositories;

namespace Shifter.Infrastructure.Repositories.Queries;

public class TokenQuery : ITokenQuery
{
    private readonly ShifterDbContext _db;

    public TokenQuery(ShifterDbContext db)
        => _db = db;

    public async Task<JwtToken?> GetByHashAsync(string hash, CancellationToken ct)
    {
        // Tracked on purpose: the caller deletes this row to rotate the token.
        return await _db.Tokens.FirstOrDefaultAsync(token => token.Token == hash, ct);
    }

    public async Task<bool> WasRotatedAsync(JwtToken token, CancellationToken ct)
    {
        return await _db.Tokens.AnyAsync(
            other => other.SessionId == token.SessionId && other.Id > token.Id, ct);
    }

    public Task<JwtToken[]> GetLiveAsync(int userId, DateTime now, CancellationToken ct)
        => _db.Tokens
            .AsNoTracking()
            .Where(token => token.UserId == userId && token.RevokedAt == null && token.ExpiresAt > now)
            .OrderByDescending(token => token.CreatedAt)
            .ToArrayAsync(ct);

    public Task<Guid?> GetSessionIdAsync(int userId, int tokenId, CancellationToken ct)
        => _db.Tokens
            .Where(entry => entry.Id == tokenId && entry.UserId == userId)
            .Select(entry => (Guid?)entry.SessionId)
            .FirstOrDefaultAsync(ct);
}
