using Microsoft.EntityFrameworkCore;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Mail;

/// <summary>The way out of the month's letter, by the key its link carries.</summary>
public sealed class LetterSubscriptions
{
    private readonly ShifterDbContext _db;

    public LetterSubscriptions(ShifterDbContext db) => _db = db;

    /// <summary>Stops the letters for whoever the key belongs to. A key that belongs to nobody changes nothing and says nothing.</summary>
    public async Task StopAsync(string? key, CancellationToken ct)
    {
        var wanted = (key ?? string.Empty).Trim();

        if (wanted.Length is 0 or > 64) return;

        var user = await _db.Users.FirstOrDefaultAsync(row => row.LetterKey == wanted, ct);

        if (user is null) return;

        user.MonthlyLetter = false;

        await _db.SaveChangesAsync(ct);
    }
}
