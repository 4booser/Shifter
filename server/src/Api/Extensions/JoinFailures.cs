using System.Threading.RateLimiting;

namespace Shifter.Api.Extensions;

/// <summary>
/// Invite codes tried that let nobody in, counted per account and per address
/// apart from every other limit. The limit on joining counts every attempt,
/// and has room for a crew joining together from one network; this counts
/// only the codes that were wrong or have run out, which is a number a crew
/// joining together never runs up.
/// </summary>
public sealed class JoinFailures : IDisposable
{
    private readonly PartitionedRateLimiter<string> _byAccount;
    private readonly PartitionedRateLimiter<string> _byAddress;

    public JoinFailures(int perAccount, int perAddress, TimeSpan window, TimeProvider? clock = null)
    {
        _byAccount = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(key, _ => new WindowLimiter(perAccount, window, clock)));

        _byAddress = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.Get(key, _ => new WindowLimiter(perAddress, window, clock)));
    }

    /// <summary>How long to wait before trying another code, or null where one may be tried now.</summary>
    public TimeSpan? Wait(string account, string address)
    {
        // Asking for nothing asks whether there is room, and spends none.
        using RateLimitLease mine = _byAccount.AttemptAcquire(account, 0);
        using RateLimitLease here = _byAddress.AttemptAcquire(address, 0);

        TimeSpan? Left(RateLimitLease lease)
            => lease.IsAcquired
                ? null
                : lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan wait) ? wait : TimeSpan.Zero;

        return (Left(mine), Left(here)) switch
        {
            (null, null) => null,
            ({ } one, null) => one,
            (null, { } other) => other,
            ({ } one, { } other) => one > other ? one : other,
        };
    }

    /// <summary>A code that let nobody in.</summary>
    public void Count(string account, string address)
    {
        _byAccount.AttemptAcquire(account).Dispose();
        _byAddress.AttemptAcquire(address).Dispose();
    }

    public void Dispose()
    {
        _byAccount.Dispose();
        _byAddress.Dispose();
    }
}
