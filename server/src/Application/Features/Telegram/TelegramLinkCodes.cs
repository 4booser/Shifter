using System.Buffers.Text;
using System.Security.Cryptography;

using Shifter.Application.Common.Time;

namespace Shifter.Application.Features.Telegram;

/// <summary>
/// The codes that bind a chat to an account, held in memory for five minutes.
/// Each issue hands out two secrets for one binding: a long one that rides in
/// the bot link the account page opens, and a short one for a person to type
/// when the link cannot be opened. An account has one live pair at a time.
/// </summary>
public sealed class TelegramLinkCodes
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Digits and capitals with the ones that read as each other left out: no 0 and O, no 1, I and L, no U.</summary>
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    public const int CodeLength = 8;

    /// <summary>Sixteen random bytes: 22 characters of base64url, which is what Telegram lets a bot link carry.</summary>
    private const int StartBytes = 16;

    private readonly AppClock _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Pending> _byUser = [];

    public TelegramLinkCodes(AppClock clock) => _clock = clock;

    /// <summary>A pair handed to the account page: <paramref name="Code"/> to type, <paramref name="Start"/> for the bot link.</summary>
    public sealed record Issued(string Code, string Start);

    private sealed record Pending(string Code, string Start, DateTime Expires, string? Language);

    /// <summary>A fresh pair for this account. Whatever pair it had before stops working here. <paramref name="language"/> is the one the page asking for it reads, for the bot to answer in once the chat is bound.</summary>
    public Issued Issue(int userId, string? language = null)
    {
        var pending = new Pending(
            NewCode(),
            Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(StartBytes)),
            _clock.UtcNow + Lifetime,
            TelegramLanguage.Of(language));

        lock (_gate)
        {
            Sweep();
            _byUser[userId] = pending;
        }

        return new Issued(pending.Code, pending.Start);
    }

    /// <summary>The account a live code or link belongs to, or null. Nothing is spent here: a binding that does not get written leaves the code good for another try.</summary>
    public int? Find(string presented)
    {
        var typed = LooksLikeCode(presented);

        lock (_gate)
        {
            var now = _clock.UtcNow;

            foreach (var (user, pending) in _byUser)
            {
                if (pending.Expires <= now) continue;

                if (presented == pending.Start || typed == pending.Code) return user;
            }
        }

        return null;
    }

    /// <summary>The language the page that asked for the account's live pair reads, or null where it did not say or there is no live pair.</summary>
    public string? LanguageOf(int userId)
    {
        lock (_gate) return _byUser.TryGetValue(userId, out var pending) ? pending.Language : null;
    }

    /// <summary>Drops whatever pair the account holds: once it has bound a chat, and whenever everything that lets somebody into the account is taken back.</summary>
    public void Forget(int userId)
    {
        lock (_gate) _byUser.Remove(userId);
    }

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

    private void Sweep()
    {
        var now = _clock.UtcNow;

        foreach (var (user, pending) in _byUser)
        {
            if (pending.Expires <= now) _byUser.Remove(user);
        }
    }
}
