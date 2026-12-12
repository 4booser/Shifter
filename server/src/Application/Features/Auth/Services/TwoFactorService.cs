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

        if (!Totp.Verify(user.TotpSecret, code) && !BurnBackup(user, code))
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
        await db.SaveChangesAsync(ct);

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
        var backupOk = !totpOk && BurnBackup(user, code);

        if (!totpOk && !backupOk)
        {
            _throttle.RecordFailure(DoorKey(entry.UserId));
            throw new UnauthorizedException("That code did not match.", "auth.code");
        }

        // Spent before anything is given for it: of two requests holding
        // one ticket and a right code, on one process or two, the second
        // finds it gone. A backup code burnt above is only written when the
        // ticket is this request's.
        if (await _db.SignInTickets.Where(row => row.TicketHash == hash).ExecuteDeleteAsync(ct) != 1)
            throw new UnauthorizedException("Sign in again — the code window expired.", "auth.ticket");

        if (backupOk) await _db.SaveChangesAsync(ct);

        _throttle.Reset(DoorKey(entry.UserId));

        return (user.Id, user.Login);
    }

    // ==== Backup codes ====

    private static string Hash(string code)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(code)));

    /// <summary>True burns the code: each one opens the door exactly once.</summary>
    private static bool BurnBackup(User user, string code)
    {
        if (user.BackupCodeHashes is null || code.Length != 8 || !code.All(char.IsAsciiDigit))
            return false;

        var hashes = user.BackupCodeHashes.Split(';', StringSplitOptions.RemoveEmptyEntries).ToList();
        var match = Hash(code);

        if (!hashes.Remove(match)) return false;

        user.BackupCodeHashes = string.Join(';', hashes);

        return true;
    }

    private async Task<User> UserAsync(int userId, CancellationToken ct)
        => await _db.Users.FirstOrDefaultAsync(user => user.Id == userId, ct)
            ?? throw new NotFoundException("User does not exist.", ErrorCodes.AuthNoAccount);
}
