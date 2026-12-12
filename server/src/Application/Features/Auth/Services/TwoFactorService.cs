using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Shifter.Application.Common.Exceptions;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>The second factor's whole life: setting it up, proving it, standing at the door during sign-in, and the…</summary>
public sealed class TwoFactorService
{
    private static readonly TimeSpan TicketLife = TimeSpan.FromMinutes(5);

    private readonly ShifterDbContext _db;
    private readonly LoginThrottle _throttle;

    public TwoFactorService(ShifterDbContext db, LoginThrottle throttle)
    {
        _db = db;
        _throttle = throttle;
    }

    // Colons cannot appear in logins, so these keys never collide with the
    // front door's own.
    private static string DoorKey(int userId) => $"2fa:{userId}";

    // ==== Setup ====

    public async Task<(string Secret, string Url)> BeginAsync(int userId, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        if (user.TotpEnabledAt is not null)
            throw new ConflictException("Two-factor is already on.", ErrorCodes.AuthTwoFactorOn);

        user.TotpSecret = Totp.GenerateSecret();
        await _db.SaveChangesAsync(ct);

        return (user.TotpSecret, Totp.OtpauthUrl(user.TotpSecret, user.Login));
    }

    /// <summary>Proving one code turns the secret on and mints the backups.</summary>
    public async Task<string[]> EnableAsync(int userId, string code, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        if (user.TotpSecret is null)
            throw new ValidationException("Set up first.", ErrorCodes.AuthTwoFactorSetup);

        if (user.TotpEnabledAt is not null)
            throw new ConflictException("Two-factor is already on.", ErrorCodes.AuthTwoFactorOn);

        if (!Totp.Verify(user.TotpSecret, code))
            throw new ValidationException("That code did not match. Codes rotate every 30 seconds.", ErrorCodes.AuthCode);

        var backups = Enumerable.Range(0, 8)
            .Select(_ => RandomNumberGenerator.GetInt32(0, 100_000_000).ToString("D8"))
            .ToArray();

        user.TotpEnabledAt = DateTime.UtcNow;
        user.BackupCodeHashes = string.Join(';', backups.Select(Hash));
        await _db.SaveChangesAsync(ct);

        return backups;
    }

    public async Task DisableAsync(int userId, string code, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        if (user.TotpEnabledAt is null || user.TotpSecret is null)
            throw new ConflictException("Two-factor is not on.", ErrorCodes.AuthTwoFactorOff);

        // Turning the lock off is as sensitive as walking through it; the
        // same door count applies.
        _throttle.EnsureOpen(DoorKey(userId));

        if (!Totp.Verify(user.TotpSecret, code) && !await BurnBackupAsync(userId, code, ct))
        {
            _throttle.RecordFailure(DoorKey(userId));
            throw new ValidationException("That code did not match.", "auth.code");
        }

        _throttle.Reset(DoorKey(userId));

        user.TotpSecret = null;
        user.TotpEnabledAt = null;
        user.BackupCodeHashes = null;
        await _db.SaveChangesAsync(ct);
    }

    // ==== The door ====

    public static bool Required(User user) => user.TotpEnabledAt is not null;

    /// <summary>
    /// The ticket between the password and the code. Kept in the database,
    /// and only as a hash: a sign-in begun just before a restart, or on
    /// another process, used to find its ticket gone and start again.
    /// </summary>
    public static async Task<string> IssueTicketAsync(ShifterDbContext db, int userId, CancellationToken ct)
    {
        var ticket = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var now = DateTime.UtcNow;

        // Housekeeping on the way through; the table holds five minutes' worth.
        await db.SignInTickets.Where(row => row.ExpiresAt < now).ExecuteDeleteAsync(ct);

        db.SignInTickets.Add(new SignInTicket { TicketHash = TicketHash(ticket), UserId = userId, ExpiresAt = now + TicketLife });

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception refused) when (AccountGone.Is(refused))
        {
            // The account went between the password check and its ticket.
            throw AccountGone.Refusal();
        }

        return ticket;
    }

    private static string TicketHash(string ticket)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(ticket)));

    /// <summary>Trades a ticket plus a code for the account — or throws.</summary>
    public async Task<(int Id, string Login)> RedeemAsync(string ticket, string code, CancellationToken ct)
    {
        var hash = TicketHash(ticket);
        var now = DateTime.UtcNow;

        var entry = await _db.SignInTickets.AsNoTracking()
            .Where(row => row.TicketHash == hash && row.ExpiresAt >= now)
            .Select(row => new { row.UserId })
            .FirstOrDefaultAsync(ct)
            ?? throw new UnauthorizedException("Sign in again — the code window expired.", "auth.ticket");

        // The lock outlives the ticket: a fresh password sign-in mints a new
        // ticket, and without this the second door could be knocked forever.
        _throttle.EnsureOpen(DoorKey(entry.UserId));

        var user = await UserAsync(entry.UserId, ct);

        var totpOk = user.TotpSecret is not null && Totp.Verify(user.TotpSecret, code);

        // Only a hint: whether the code is still unspent is settled by the
        // write below, against the value in the database, not this copy.
        var maybeBackup = !totpOk && Holds(user.BackupCodeHashes, code);

        if (!totpOk && !maybeBackup)
        {
            _throttle.RecordFailure(DoorKey(entry.UserId));
            throw new UnauthorizedException("That code did not match.", "auth.code");
        }

        // The ticket and the backup code are spent together or not at all.
        // Of two requests holding one ticket, on one process or two, the
        // second finds it gone; of two holding one backup code, the second
        // finds it struck off and is turned away as a wrong code, keeping
        // its ticket for a code that is still good.
        var outcome = await _db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(ct);

            if (await _db.SignInTickets.Where(row => row.TicketHash == hash).ExecuteDeleteAsync(ct) != 1)
                return Spend.TicketGone;

            if (maybeBackup && !await BurnBackupAsync(entry.UserId, code, ct))
                return Spend.CodeGone;

            await transaction.CommitAsync(ct);

            return Spend.Done;
        });

        if (outcome == Spend.TicketGone)
            throw new UnauthorizedException("Sign in again — the code window expired.", "auth.ticket");

        if (outcome == Spend.CodeGone)
        {
            _throttle.RecordFailure(DoorKey(entry.UserId));
            throw new UnauthorizedException("That code did not match.", "auth.code");
        }

        _throttle.Reset(DoorKey(entry.UserId));

        return (user.Id, user.Login);
    }

    // ==== Backup codes ====

    private static string Hash(string code)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    private enum Spend { Done, TicketGone, CodeGone }

    private static bool Holds(string? hashes, string code)
        => hashes is not null
            && code.Length == 8
            && code.All(char.IsAsciiDigit)
            && hashes.Split(';', StringSplitOptions.RemoveEmptyEntries).Contains(Hash(code));

    /// <summary>
    /// True burns the code: each one opens the door exactly once. The list
    /// is rewritten only if it still reads as it did when the code was found
    /// in it, so of two requests spending one code at once, on one process or
    /// two, only the one whose write lands gets true.
    /// </summary>
    private async Task<bool> BurnBackupAsync(int userId, string code, CancellationToken ct)
    {
        // A miss on the write means another request changed the list in
        // between, perhaps spending a different code; read it again and see
        // whether this one is still on it. Eight codes bound the changes.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var current = await _db.Users.AsNoTracking()
                .Where(user => user.Id == userId)
                .Select(user => user.BackupCodeHashes)
                .FirstOrDefaultAsync(ct);

            if (current is null || !Holds(current, code)) return false;

            var match = Hash(code);
            var next = string.Join(';', current.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(hash => hash != match));

            var written = await _db.Users
                .Where(user => user.Id == userId && user.BackupCodeHashes == current)
                .ExecuteUpdateAsync(setters => setters.SetProperty(user => user.BackupCodeHashes, next), ct);

            if (written == 1) return true;
        }

        return false;
    }

    private async Task<User> UserAsync(int userId, CancellationToken ct)
        => await _db.Users.FirstOrDefaultAsync(user => user.Id == userId, ct)
            ?? throw new NotFoundException("User does not exist.", ErrorCodes.AuthNoAccount);
}
