using Microsoft.EntityFrameworkCore;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Account;

/// <summary>
/// What an account has agreed may leave for an outside service. Read from the
/// account on every request and never remembered between them, so a consent
/// taken back holds from the very next call.
/// </summary>
public static class OutsideConsent
{
    /// <summary>What a client is told when a photo arrives from an account that has not agreed to it being read outside.</summary>
    public const string PhotoCode = "consent.photo";

    /// <summary>Whether the brief and the assistant may be worded by the outside model.</summary>
    public static Task<bool> ModelWordingAsync(ShifterDbContext db, int userId, CancellationToken ct)
        => db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.ModelWording)
            .FirstOrDefaultAsync(ct);

    /// <summary>Whether a photographed rota or receipt may be sent to the outside reader.</summary>
    public static Task<bool> PhotoReadingAsync(ShifterDbContext db, int userId, CancellationToken ct)
        => db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.PhotoReading)
            .FirstOrDefaultAsync(ct);
}
