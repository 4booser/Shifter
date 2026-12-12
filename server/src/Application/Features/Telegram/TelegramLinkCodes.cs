using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

using Microsoft.EntityFrameworkCore;

using Shifter.Application.Common.Exceptions;
using Shifter.Application.Common.Time;
using Shifter.Infrastructure.Persistence.DbContexts;

namespace Shifter.Application.Features.Telegram;

/// <summary>
/// The codes that bind a chat to an account, five minutes each. Each issue
/// hands out two secrets for one binding: a long one that rides in the bot
/// link the account page opens, and a short one for a person to type when the
/// link cannot be opened. An account has one live pair at a time. They are
/// kept in the database, as hashes: the process that reads the bot need not
/// be the one that gave the pair out, and a restart in between used to leave
/// the person with a code nobody knew.
/// </summary>
public sealed class TelegramLinkCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Digits and capitals with the ones that read as each other left out: no 0 and O, no 1, I and L, no U.</summary>
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int CodeLength = 8;

    /// <summary>Sixteen random bytes: 22 characters of base64url, which is what Telegram lets a bot link carry.</summary>
    private const int StartBytes = 16;

    private readonly ShifterDbContext _db;
    private readonly AppClock _clock;

    public TelegramLinkCodes(ShifterDbContext db, AppClock clock)
    {
        _db = db;
        _clock = clock;
    }

    /// <summary>A pair handed to the account page: <paramref name="Code"/> to type, <paramref name="Start"/> for the bot link.</summary>
    public sealed record Issued(string Code, string Start);

    /// <summary>A fresh pair for this account. Whatever pair it had before stops working. <paramref name="language"/> is the one the page asking for it reads, for the bot to answer in once the chat is bound.</summary>
    public async Task<Issued> IssueAsync(int userId, string? language, CancellationToken ct)
    {
        var issued = new Issued(NewCode(), Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(StartBytes)));
        var now = _clock.UtcNow;

        // Housekeeping on the way through: nobody else reads a pair that
        // has run out, so the table holds the last five minutes' at most.
        await _db.TelegramLinkCodes.Where(row => row.ExpiresAt <= now).ExecuteDeleteAsync(ct);

        // One statement, so two pages asking at once leave one pair rather
        // than a failed insert.
        try
        {
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "TelegramLinkCodes" ("UserId", "CodeHash", "StartHash", "ExpiresAt", "Language")
                VALUES ({userId}, {Hash(issued.Code)}, {Hash(issued.Start)}, {now + Lifetime}, {TelegramLanguage.Of(language)})
                ON CONFLICT ("UserId") DO UPDATE SET
                    "CodeHash" = excluded."CodeHash",
                    "StartHash" = excluded."StartHash",
                    "ExpiresAt" = excluded."ExpiresAt",
                    "Language" = excluded."Language"
                """,
                ct);
        }
        catch (Exception refused) when (AccountGone.Is(refused))
        {
            // The account went after the request was let in.
            throw AccountGone.Refusal();
        }

        return issued;
    }

    /// <summary>The account a live code or link belongs to, or null. Nothing is spent here: a binding that does not get written leaves the code good for another try.</summary>
    public async Task<int?> FindAsync(string presented, CancellationToken ct)
        => await Live(presented)
            .Select(row => (int?)row.UserId)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Takes the pair, if it is still this account's and still live: true
    /// when this call took it. Called inside the binding's transaction, so a
    /// binding that is not written leaves the pair where it was, and of two
    /// processes handed the same code only one binds with it.
    /// </summary>
    public async Task<bool> SpendAsync(int userId, string presented, CancellationToken ct)
        => await Live(presented)
            .Where(row => row.UserId == userId)
            .ExecuteDeleteAsync(ct) == 1;

    /// <summary>The language the page that asked for the account's pair reads, or null where it did not say or there is no pair.</summary>
    public async Task<string?> LanguageOfAsync(int userId, CancellationToken ct)
        => await _db.TelegramLinkCodes
            .Where(row => row.UserId == userId)
            .Select(row => row.Language)
            .FirstOrDefaultAsync(ct);

    /// <summary>Drops whatever pair the account holds: whenever everything that lets somebody into the account is taken back.</summary>
    public async Task ForgetAsync(int userId, CancellationToken ct)
        => await _db.TelegramLinkCodes.Where(row => row.UserId == userId).ExecuteDeleteAsync(ct);

    private IQueryable<Domain.Entities.TelegramLinkCode> Live(string presented)
    {
        var now = _clock.UtcNow;
        var start = Hash(presented);

        // Something not shaped like a code can only be a bot link.
        var code = LooksLikeCode(presented) is { } typed ? Hash(typed) : start;

        return _db.TelegramLinkCodes
            .Where(row => row.ExpiresAt > now && (row.StartHash == start || row.CodeHash == code));
    }

    /// <summary>What is kept of a secret: enough to know it again, nothing to use it with.</summary>
    private static string Hash(string secret)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>
    /// The code in what a person typed, written the way it was issued, or null
    /// where it is not shaped like one. Case, and a space or a dash in the
    /// middle, do not matter. Six digits count too: that is what a code looked
    /// like before, and one arriving now is answered as a code that has run
    /// out, and counted as a wrong one, rather than taken for chatter.
    /// </summary>
    public static string? LooksLikeCode(string text)
    {
        var bare = text.Trim().Replace("-", "").Replace(" ", "").ToUpperInvariant();

        if (bare.Length == 6 && bare.All(char.IsAsciiDigit)) return bare;

        if (bare.Length != CodeLength || !bare.All(Alphabet.Contains)) return null;

        // Every issued code has a digit in it, so eight letters are a word.
        return bare.Any(char.IsAsciiDigit) ? bare : null;
    }

    private static string NewCode()
    {
        while (true)
        {
            var code = string.Create(CodeLength, 0, (span, _) =>
            {
                for (var index = 0; index < span.Length; index++)
                    span[index] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            });

            if (code.Any(char.IsAsciiDigit)) return code;
        }
    }
}
