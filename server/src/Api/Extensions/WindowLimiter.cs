using System.Threading.RateLimiting;

namespace Shifter.Api.Extensions;

/// <summary>So many requests a window, and a refusal that says how much of the window is left. The framework's own fixed window names its whole length as the wait however little of it remains, which tells somebody refused a minute before the hour turns over to come back in an hour.</summary>
public sealed class WindowLimiter : RateLimiter
{
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();

    /// <summary>When the window in force opened, or when this was made if nothing has been asked of it yet.</summary>
    private long _openedAt;
    private bool _open;
    private int _taken;
    private long _granted;
    private long _refused;

    public WindowLimiter(int limit, TimeSpan window, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        _limit = limit;
        _window = window;
        _clock = clock ?? TimeProvider.System;
        _openedAt = _clock.GetTimestamp();
    }

    /// <summary>How long ago the window ran out. The table of partitions drops a limiter that has been idle a while, and one whose window is over remembers nothing a new one would not.</summary>
    public override TimeSpan? IdleDuration
    {
        get
        {
            lock (_gate)
            {
                TimeSpan age = _clock.GetElapsedTime(_openedAt);

                if (!_open) return age;

                return age >= _window ? age - _window : null;
            }
        }
    }

    public override RateLimiterStatistics? GetStatistics()
    {
        lock (_gate)
        {
            bool over = !_open || _clock.GetElapsedTime(_openedAt) >= _window;

            return new RateLimiterStatistics
            {
                CurrentAvailablePermits = over ? _limit : _limit - _taken,
                CurrentQueuedCount = 0,
                TotalSuccessfulLeases = _granted,
                TotalFailedLeases = _refused,
            };
        }
    }

    protected override RateLimitLease AttemptAcquireCore(int permitCount)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(permitCount, _limit);

        lock (_gate)
        {
            long now = _clock.GetTimestamp();

            // The window opens on the first request, not when this was made
            // and not on the clock's hour: the wait a refusal names is then
            // counted from when somebody actually began.
            if (!_open || _clock.GetElapsedTime(_openedAt, now) >= _window)
            {
                _open = true;
                _openedAt = now;
                _taken = 0;
            }

            if (_taken + permitCount <= _limit)
            {
                // Asking for nothing is asking whether there is room, and with
                // the window full there is none.
                if (permitCount > 0 || _taken < _limit)
                {
                    _taken += permitCount;
                    _granted += 1;

                    return Lease.Granted;
                }
            }

            _refused += 1;

            return new Lease(_window - _clock.GetElapsedTime(_openedAt, now));
        }
    }

    /// <summary>Nothing waits here: a request over the limit is refused at once, so asking patiently gets the same answer.</summary>
    protected override ValueTask<RateLimitLease> AcquireAsyncCore(
        int permitCount, CancellationToken cancellationToken)
        => ValueTask.FromResult(AttemptAcquireCore(permitCount));

    private sealed class Lease : RateLimitLease
    {
        public static readonly Lease Granted = new(null);

        private readonly TimeSpan? _retryAfter;

        public Lease(TimeSpan? retryAfter) => _retryAfter = retryAfter;

        public override bool IsAcquired => _retryAfter is null;

        public override IEnumerable<string> MetadataNames
            => _retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (_retryAfter is TimeSpan wait && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = wait;

                return true;
            }

            metadata = null;

            return false;
        }
    }
}
