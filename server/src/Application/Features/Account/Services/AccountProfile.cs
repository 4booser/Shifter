using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Features.Mail;
using Shifter.Domain.Entities;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Account.Services;

/// <summary>The face on the profile as it is kept.</summary>
public readonly record struct Avatar(string? Kind, string? Data);

/// <summary>How to reach somebody about a shift on the board.</summary>
public readonly record struct Contacts(string? Phone, string? Telegram);

/// <summary>An account's invite link and how many people have arrived through it.</summary>
public readonly record struct Referral(string? Code, int Invited);

/// <summary>
/// The small things an account keeps about itself: the face on the profile,
/// the recovery address and the month's letter that goes to it, the contacts
/// the board shows, and the invite link.
/// </summary>
public sealed class AccountProfile
{
    /// <summary>~48KB of base64 — a 256×256 JPEG with room to spare.</summary>
    private const int PhotoBudget = 65_000;

    private readonly ShifterDbContext _db;

    public AccountProfile(ShifterDbContext db) => _db = db;

    private async Task<User> UserAsync(int userId, CancellationToken ct)
        => await _db.Users.FirstOrDefaultAsync(row => row.Id == userId, ct)
            ?? throw new NotFoundException("No such account.", ErrorCodes.AuthNoAccount);

    public async Task<Avatar> SetAvatarAsync(int userId, string? kind, string? data, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        switch (kind)
        {
            case null or "":
                user.AvatarKind = null;
                user.AvatarData = null;
                break;

            case "photo":
                if (string.IsNullOrEmpty(data)
                    || !data.StartsWith("data:image/jpeg;base64,")
                    || data.Length > PhotoBudget)
                    throw new ValidationException("A photo is a JPEG data URL, at most ~48KB.", ErrorCodes.AvatarPhoto);
                user.AvatarKind = "photo";
                user.AvatarData = data;
                break;

            case "preset":
                // "emoji|#RRGGBB" — tiny, but validated so the UI can trust it.
                var parts = (data ?? "").Split('|');
                if (parts.Length != 2 || parts[0].Length is 0 or > 8
                    || !System.Text.RegularExpressions.Regex.IsMatch(parts[1], "^#[0-9a-fA-F]{6}$"))
                    throw new ValidationException("A preset is emoji|#colour.", ErrorCodes.AvatarPreset);
                user.AvatarKind = "preset";
                user.AvatarData = data;
                break;

            case "weave":
                if ((data ?? "").Length > 200)
                    throw new ValidationException("A weave seed is small.", ErrorCodes.AvatarWeave);
                user.AvatarKind = "weave";
                user.AvatarData = data ?? "";
                break;

            default:
                throw new ValidationException("kind must be photo, preset, weave or empty.", ErrorCodes.FieldChoice);
        }

        await _db.SaveChangesAsync(ct);

        return new Avatar(user.AvatarKind, user.AvatarData);
    }

    /// <summary>The recovery address; empty takes it away, and the letter with it.</summary>
    public async Task<string?> SetEmailAsync(int userId, string? email, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        var address = email?.Trim().ToLowerInvariant();

        if (string.IsNullOrEmpty(address))
        {
            user.Email = null;
        }
        else
        {
            if (address.Length > 120 || !System.Text.RegularExpressions.Regex.IsMatch(address, @"^[^@\s]+@[^@\s.]+\.[^@\s]+$"))
                throw new ValidationException("That does not look like an email address.", ErrorCodes.EmailFormat);

            if (await _db.Users.AnyAsync(row => row.Email == address && row.Id != user.Id, ct))
                throw new ConflictException("Another account already uses that address.", ErrorCodes.EmailTaken);

            user.Email = address;
        }

        // Removing the address switches the letter off with it. Keeping the
        // subscription alive against an address that no longer exists is how
        // a product ends up writing to somebody's old work account for years.
        if (user.Email is null) user.MonthlyLetter = false;

        await _db.SaveChangesAsync(ct);

        return user.Email;
    }

    /// <summary>The month's letter, on or off.</summary>
    public async Task<bool> SetLetterAsync(int userId, bool on, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        if (on && user.Email is null)
            throw new ValidationException("Add an address first — there is nowhere to send it.", ErrorCodes.EmailNone);

        user.MonthlyLetter = on;
        user.LetterKey ??= MonthlyLetterService.NewKey();

        // Switching on mid-month must not post last month's letter an hour
        // later: the first one comes at the start of the next month, which is
        // what somebody who just ticked a box expects.
        if (on && user.MonthlyLetterSent is null)
            user.MonthlyLetterSent = MonthlyLetterService.MonthFor(DateTime.UtcNow);

        await _db.SaveChangesAsync(ct);

        return user.MonthlyLetter;
    }

    /// <summary>The account's invite link, minted on first ask, and how many people have arrived through it.</summary>
    public async Task<Referral> ReferralAsync(int userId, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        if (string.IsNullOrWhiteSpace(user.ReferralCode))
        {
            // Short enough to read out loud, long enough not to collide.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var candidate = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4))
                    .ToLowerInvariant();

                if (await _db.Users.AnyAsync(row => row.ReferralCode == candidate, ct)) continue;

                user.ReferralCode = candidate;
                break;
            }

            await _db.SaveChangesAsync(ct);
        }

        var invited = await _db.Users.CountAsync(row => row.InvitedByUserId == user.Id, ct);

        return new Referral(user.ReferralCode, invited);
    }

    public async Task<Contacts> SetContactsAsync(int userId, string? phone, string? telegram, CancellationToken ct)
    {
        var user = await UserAsync(userId, ct);

        user.ContactPhone = Clean(phone);
        user.ContactTelegram = Clean(telegram);
        await _db.SaveChangesAsync(ct);

        return new Contacts(user.ContactPhone, user.ContactTelegram);
    }

    private static string? Clean(string? value)
    {
        var cleaned = value?.Trim();

        if (string.IsNullOrEmpty(cleaned)) return null;
        if (cleaned.Length > 80) throw new ValidationException("At most 80 characters.", ErrorCodes.FieldTooLong);

        return cleaned;
    }
}
