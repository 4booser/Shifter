using Shifter.Application.Common.Time;

namespace Shifter.Api.Extensions;

/// <summary>When this process began to serve, read once as the host starts.</summary>
/// <remarks>
/// A hosted service only so the host makes it while starting: a static field
/// on the status controller was set by whichever request first touched that
/// type, so a quiet night after a deploy took hours off the uptime the status
/// page calls «without a restart». Read on the app's clock, the one a test can
/// move forward.
/// </remarks>
public sealed class ProcessStart : IHostedService
{
    private readonly AppClock _clock;

    public ProcessStart(AppClock clock)
    {
        _clock = clock;
        At = clock.UtcNow;
    }

    /// <summary>The instant the host made this, in UTC.</summary>
    public DateTime At { get; }

    /// <summary>How long the process has been up.</summary>
    public TimeSpan Uptime => _clock.UtcNow - At;

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
