using Microsoft.EntityFrameworkCore;

using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Telegram;

/// <summary>The bot's way into an account, taken back together with the sessions.</summary>
public sealed class TelegramAccess
{
    private readonly ShifterDbContext _db;
    private readonly TelegramLinkCodes _codes;

    public TelegramAccess(ShifterDbContext db, TelegramLinkCodes codes)
    {
        _db = db;
        _codes = codes;
    }

    /// <summary>
    /// Unbinds the account's chat and drops any code it has not used yet. A
    /// bound chat reads the schedule and the money and writes worked shifts,
    /// so it is a way into the account like a session is, and whatever ends
    /// every session — signing out everywhere, a new password, a reset — ends
    /// this too. Binding again takes a fresh code from the account page.
    /// </summary>
    public async Task<int> EndAsync(int userId, CancellationToken ct)
    {
        _codes.Forget(userId);

        return await _db.TelegramLinks
            .Where(link => link.UserId == userId)
            .ExecuteDeleteAsync(ct);
    }
}
