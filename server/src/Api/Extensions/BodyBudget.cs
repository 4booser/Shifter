using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Shifter.Api.Extensions;

/// <summary>
/// How many bytes of request bodies may be on their way in at one moment: for
/// one caller, and for everybody together.
///
/// A size on a route settles what one request may cost. It says nothing about
/// how many arrive at once, and a body is held in memory while it is read — as
/// the bytes, as the text they spell and as the buffer between — so the cost
/// of a moment is the sum of every body in it. This keeps that sum to a
/// figure the process has room for.
///
/// Only a body past <see cref="CountedFrom"/> is counted. Nearly everything
/// the clients write is a fraction of that, and none of it should wait on, or
/// be turned away because of, somebody else's upload.
/// </summary>
public sealed class BodyBudget : IDisposable
{
    /// <summary>A body this long or shorter is not counted.</summary>
    public const long CountedFrom = 16 * 1024;

    private readonly int _each;
    private readonly ConcurrencyLimiter _everybody;
    private readonly PartitionedRateLimiter<string> _callers;

    /// <summary>How long a body is given before its pace is measured: a phone that has just woken its radio is slow for the first few seconds.</summary>
    public static readonly TimeSpan PaceGrace = TimeSpan.FromSeconds(10);

    /// <summary>The slowest a counted body may arrive, measured from the start once <see cref="PaceGrace"/> is over. It bounds how long one body can hold its share.</summary>
    public MinDataRate Pace { get; }

    public BodyBudget(int everybody, int each, int bytesPerSecond = 4_096)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(everybody);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(each);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytesPerSecond);

        Pace = new MinDataRate(bytesPerSecond, PaceGrace);

        _each = Math.Min(each, everybody);

        // No queue anywhere: a request that waited would be one more held
        // open, which is the thing being counted.
        _everybody = new ConcurrencyLimiter(new ConcurrencyLimiterOptions
        {
            PermitLimit = everybody,
            QueueLimit = 0,
        });

        _callers = PartitionedRateLimiter.Create<string, string>(caller =>
            RateLimitPartition.GetConcurrencyLimiter(caller, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = _each,
                QueueLimit = 0,
            }));
    }

    /// <summary>
    /// Sets the bytes of one body aside for as long as its request lasts, or
    /// answers null where there is no room for them. Whatever is returned
    /// gives them back when disposed.
    /// </summary>
    public IDisposable? Take(string caller, long bytes)
    {
        // More than one caller may ever have at once can never be let in, and
        // the limiter beneath would rather throw than say so.
        if (bytes > _each) return null;

        int permits = (int)Math.Max(1, bytes);

        RateLimitLease own = _callers.AttemptAcquire(caller, permits);

        if (!own.IsAcquired)
        {
            own.Dispose();

            return null;
        }

        RateLimitLease shared = _everybody.AttemptAcquire(permits);

        if (!shared.IsAcquired)
        {
            shared.Dispose();
            own.Dispose();

            return null;
        }

        return new Held(own, shared);
    }

    public void Dispose()
    {
        _everybody.Dispose();
        _callers.Dispose();
    }

    private sealed class Held(RateLimitLease own, RateLimitLease shared) : IDisposable
    {
        private int _returned;

        public void Dispose()
        {
            // Once, however many times it is asked: bytes handed back twice
            // would be room that is not there.
            if (Interlocked.Exchange(ref _returned, 1) != 0) return;

            shared.Dispose();
            own.Dispose();
        }
    }
}
