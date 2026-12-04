using System.Threading.Channels;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Serilog;

namespace Shifter.Application.Features.Mail;

/// <summary>A letter waiting to be sent.</summary>
public sealed record Letter(string To, string Subject, string Html);

/// <summary>
/// Letters a request asked for, sent after its answer has gone. A request
/// that waits for the mail provider takes as long as the provider does, and
/// only for an address that exists: that wait is an answer to "is this
/// address registered" that the response itself takes care not to give.
/// </summary>
public sealed class MailQueue : BackgroundService
{
    /// <summary>A small backlog is plenty for reset letters; past it the oldest waiting letter gives way, rather than memory.</summary>
    private const int Backlog = 200;

    private readonly Channel<Letter> _letters;

    private readonly IServiceScopeFactory _scopes;

    private int _waiting;

    public MailQueue(IServiceScopeFactory scopes)
    {
        _scopes = scopes;
        _letters = Channel.CreateBounded<Letter>(
            new BoundedChannelOptions(Backlog)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            },
            dropped =>
            {
                Interlocked.Decrement(ref _waiting);
                Log.Warning("A queued letter was dropped: the backlog is full");
            });
    }

    /// <summary>Letters taken and not yet handed to the provider, for a test that waits on them.</summary>
    public int Waiting => Volatile.Read(ref _waiting);

    public void Enqueue(Letter letter)
    {
        Interlocked.Increment(ref _waiting);

        if (!_letters.Writer.TryWrite(letter)) Interlocked.Decrement(ref _waiting);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (Letter letter in _letters.Reader.ReadAllAsync(ct))
        {
            try
            {
                using var scope = _scopes.CreateScope();

                await scope.ServiceProvider.GetRequiredService<MailSender>()
                    .SendAsync(letter.To, letter.Subject, letter.Html, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Log.Warning(exception, "A queued letter could not be sent");
            }
            finally
            {
                Interlocked.Decrement(ref _waiting);
            }
        }
    }
}
