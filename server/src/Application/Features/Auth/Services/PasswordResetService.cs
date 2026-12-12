using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Account.Services;
using Shifter.Application.Features.Mail;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>Losing a password stops meaning losing the account.</summary>
public sealed class PasswordResetService
{
    private readonly ShifterDbContext _db;
    private readonly MailSender _mail;
    private readonly AccountSessions _sessions;
    private readonly MailQueue _letters;
    private readonly LoginThrottle? _throttle;
    private readonly Telegram.TelegramAccess _telegram;

    public PasswordResetService(
        ShifterDbContext db,
        MailSender mail,
        MailQueue letters,
        AccountSessions sessions,
        Telegram.TelegramAccess telegram,
        LoginThrottle? throttle = null)
    {
        _db = db;
        _mail = mail;
        _letters = letters;
        _sessions = sessions;
        _telegram = telegram;
        _throttle = throttle;
    }

    /// <summary>Hex SHA-256 — the same shape the backup codes use.</summary>
    public static string HashToken(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static string NewToken()
        => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>Always succeeds from the caller's point of view.</summary>
    public async Task<string?> RequestAsync(string? email, bool revealToken, CancellationToken ct)
    {
        var address = email?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(address)) return null;

        var user = await _db.Users.FirstOrDefaultAsync(row => row.Email == address, ct);

        if (user is null) return null;

        // One live ticket per account: asking twice invalidates the first,
        // so a forwarded old letter cannot be used behind the person's back.
        var live = await _db.PasswordResets
            .Where(reset => reset.UserId == user.Id && reset.UsedAt == null)
            .ToArrayAsync(ct);

        // One letter per ten minutes per address: asked again inside the
        // window, this sends nothing and says nothing — the caller already
        // learns nothing here, and a stranger with somebody's email must not
        // be able to point this form at them as a mail cannon. The letter
        // already sent stays valid; a person who clicked twice is served by
        // the first one.
        if (live.Any(reset => reset.CreatedAt > DateTime.UtcNow.AddMinutes(-10)))
            return null;

        foreach (var reset in live) reset.UsedAt = DateTime.UtcNow;

        var token = NewToken();

        _db.PasswordResets.Add(new PasswordReset { UserId = user.Id, TokenHash = HashToken(token) });

        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException error) when (error.InnerException is Npgsql.PostgresException
        {
            SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation,
            ConstraintName: "FK_PasswordResets_Users_UserId",
        })
        {
            // The account went while its letter was being made. There is
            // nobody to write to, and the answer is the one an address nobody
            // has gets: this form says nothing about which addresses exist.
            return null;
        }

        var link = $"{_mail.Origin}/reset?token={token}";

        // Sent after the answer, not before it: waiting here for the mail
        // provider would make a known address answer slower than an unknown
        // one, which is the very thing the same answer for both is hiding.
        _letters.Enqueue(new Letter(
            address,
            "Shifter: восстановление пароля",
            $"""
             <p>Кто-то — надеемся, вы — попросил сбросить пароль в Shifter.</p>
             <p><a href="{link}">Задать новый пароль</a></p>
             <p>Ссылка живёт час и срабатывает один раз. Если это были не вы, просто удалите письмо: пароль останется прежним.</p>
             """));

        return revealToken ? token : null;
    }

    /// <summary>Spends the ticket and sets the new password.</summary>
    public async Task RedeemAsync(string? token, string? password, CancellationToken ct)
    {
        // Before the ticket is looked at, let alone spent: a password this
        // refuses leaves the link good for another try.
        PasswordRules.Validate(password);

        if (string.IsNullOrWhiteSpace(token))
            throw new ValidationException("The link is incomplete.", ErrorCodes.AuthLinkIncomplete);

        var hash = HashToken(token.Trim());
        var reset = await _db.PasswordResets
            .Include(row => row.User)
            .FirstOrDefaultAsync(row => row.TokenHash == hash, ct)
            ?? throw new ValidationException("This link is no longer valid — ask for a new one.", "auth.reset");

        if (reset.UsedAt is not null || reset.ExpiresAt <= DateTime.UtcNow)
            throw new ValidationException("This link is no longer valid — ask for a new one.", "auth.reset");

        if (reset.User is null)
            throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

        reset.User.PasswordHash = PasswordCheck.Hash(password);
        reset.UsedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        // A reset is the same situation as a deliberate change: somebody
        // believes another person is in their account. Changing the password
        // from inside already revokes every session; the reset link did not,
        // so whoever had the old password kept refreshing their way back in
        // for the full life of their refresh token.
        await _sessions.EndAllAsync(reset.User.Id, ct);

        // And the bot's chat with them: a session that does not expire.
        await _telegram.EndAsync(reset.User.Id, ct);

        // Whoever opened the letter holds the mailbox the account trusts, so
        // a door that wrong passwords shut on this login opens for them.
        _throttle?.Release(reset.User.Login);
    }

    /// <summary>Drops reset links that stopped working before <paramref name="cutoff"/>.</summary>
    public Task<int> SweepAsync(DateTime cutoff, CancellationToken ct)
        => _db.PasswordResets
            .Where(reset => reset.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(ct);
}
