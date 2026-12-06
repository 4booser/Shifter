using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Shifter.Application.Features.Brief;

/// <summary>Has the model word the briefs the calendar has already been answered for in our own words, away from anybody waiting on an answer.</summary>
public sealed class BriefWordingWorker : BackgroundService
{
    /// <summary>How many briefs are with the model at once. A model that hangs holds each for its whole timeout, and one at a time would leave everybody behind the first; the server has one core, so not many more.</summary>
    private const int AtOnce = 3;

    private readonly BriefWordingQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<BriefWordingWorker> _logger;

    public BriefWordingWorker(
        BriefWordingQueue queue,
        IServiceScopeFactory scopes,
        ILogger<BriefWordingWorker> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var slots = new SemaphoreSlim(AtOnce);
        List<Task> running = [];

        try
        {
            while (!ct.IsCancellationRequested)
            {
                // A slot first, then the brief: one still waiting stays where
                // a second request for it is folded into it, rather than
                // queueing a second call to the model behind the first.
                await slots.WaitAsync(ct);

                BriefWording wording;

                try
                {
                    wording = await _queue.TakeAsync(ct);
                }
                catch
                {
                    slots.Release();

                    throw;
                }

                running.RemoveAll(task => task.IsCompleted);
                running.Add(RunAsync(wording, slots, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The application is stopping: what is with the model finishes or
            // is cancelled with it, and what is waiting is lost, which leaves
            // those briefs in our own words.
        }

        await Task.WhenAll(running);
    }

    private async Task RunAsync(BriefWording wording, SemaphoreSlim slots, CancellationToken ct)
    {
        try
        {
            using var scope = _scopes.CreateScope();

            await scope.ServiceProvider.GetRequiredService<BriefService>().WordAsync(wording, ct);
        }
        // A wording that failed costs a paragraph in our own words, which the
        // reader already has. Only the application stopping is let through
        // quietly; anything else is said in the log and the loop goes on.
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(exception, "The model's wording of a brief for {Date} failed", wording.Date);
        }
        // Whatever a wording cut short by the application stopping throws,
        // the brief keeps our own words, which is all a failure costs.
        catch (Exception) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            slots.Release();
            _queue.Finished();
        }
    }
}
