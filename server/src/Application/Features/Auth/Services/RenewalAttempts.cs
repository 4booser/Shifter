using Shifter.Application.Common.Time;

namespace Shifter.Application.Features.Auth.Services;

/// <summary>
/// Which attempt spent each refresh token lately, held in memory.
///
/// A client that got no answer to a renewal offers the same token again, and
/// names both offers with one attempt of its own making. The second offer can
/// reach the server well after the first one spent the token, later than
/// <see cref="RefreshHandler.ReplayGrace"/>, and then it would read as a stolen
/// token. With the attempt that spent the token on record, the same attempt
/// turning up again is the client asking twice, however late; any other
/// offer of a spent token is judged as before.
///
/// Lost on a restart, after which a late offer is judged by the grace alone,
/// as it was before attempts were kept.
/// </summary>
public sealed class RenewalAttempts
{
    /// <summary>How long the attempt that spent a token is kept: past this no lost request is still on its way.</summary>
    public static readonly TimeSpan KeptFor = TimeSpan.FromHours(1);

    /// <summary>The longest attempt taken at its word; anything longer is no attempt this app makes.</summary>
    public const int LongestAttempt = 64;

    private readonly AppClock _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string Attempt, DateTime Until)> _byToken = [];

    public RenewalAttempts(AppClock clock) => _clock = clock;

    /// <summary>An attempt as the client named it, or null where it named none worth keeping.</summary>
    public static string? Named(string? attempt)
        => string.IsNullOrWhiteSpace(attempt) || attempt.Length > LongestAttempt ? null : attempt;

    /// <summary>The token stored under <paramref name="tokenHash"/> was spent by <paramref name="attempt"/>.</summary>
    public void Spent(string tokenHash, string attempt)
    {
        var now = _clock.UtcNow;

        lock (_gate)
        {
            foreach (var (key, entry) in _byToken)
            {
                if (entry.Until <= now) _byToken.Remove(key);
            }

            _byToken[tokenHash] = (attempt, now + KeptFor);
        }
    }

    /// <summary>Whether the token stored under <paramref name="tokenHash"/> was spent by this very attempt.</summary>
    public bool SpentBy(string tokenHash, string? attempt)
    {
        if (attempt is null) return false;

        lock (_gate)
        {
            return _byToken.TryGetValue(tokenHash, out var entry)
                && entry.Until > _clock.UtcNow
                && string.Equals(entry.Attempt, attempt, StringComparison.Ordinal);
        }
    }
}
