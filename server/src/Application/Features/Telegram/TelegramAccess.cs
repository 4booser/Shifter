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

    /// <summary>The chat the account is bound to, and since when; nothing where it is bound to none.</summary>
    public Task<TelegramLinkView?> LinkOfAsync(int userId, CancellationToken ct)
        => _db.TelegramLinks
            .AsNoTracking()
            .Where(row => row.UserId == userId)
            .Select(row => new TelegramLinkView(row.ChatName, row.LinkedAt))
            .FirstOrDefaultAsync(ct);

    /// <summary>Unbinds the chat at the owner's own request from the account page.</summary>
    public Task UnlinkAsync(int userId, CancellationToken ct)
        => _db.TelegramLinks
            .Where(link => link.UserId == userId)
            .ExecuteDeleteAsync(ct);

    /// <summary>
    /// Unbinds the account's chat and drops any code it has not used yet. A
    /// bound chat reads the schedule and the money and writes worked shifts,
    /// so it is a way into the account like a session is, and whatever ends
    /// every session — signing out everywhere, a new password, a reset — ends
    /// this too. Binding again takes a fresh code from the account page.
    /// </summary>
    public Task<int> EndAsync(int userId, CancellationToken ct)
        => _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            // The account's row is where this and a binding meet: the bot
            // takes it before its last look at the code and keeps it until
            // the chat is written. A binding already past that look is waited
            // for and its chat removed below; one that has not got there yet
            // finds the code gone.
            await HoldAsync(_db, userId, ct);

            await _codes.ForgetAsync(userId, ct);

            int ended = await _db.TelegramLinks
                .Where(link => link.UserId == userId)
                .ExecuteDeleteAsync(ct);

            await transaction.CommitAsync(ct);

            return ended;
        });

    /// <summary>Takes the account's row until the transaction ends, so that binding a chat and ending the account's chats happen one after the other. False where there is no such account.</summary>
    public static async Task<bool> HoldAsync(ShifterDbContext db, int userId, CancellationToken ct)
        => (await db.Database
            .SqlQuery<int>($"""SELECT 1 AS "Value" FROM "Users" WHERE "Id" = {userId} FOR NO KEY UPDATE""")
            .ToListAsync(ct)).Count != 0;
}

/// <summary>Which chat an account is bound to and since when.</summary>
public sealed record TelegramLinkView(string? ChatName, DateTime LinkedAt);
