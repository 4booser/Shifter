using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Shifter.Application.Features.Brief;

/// <summary>One brief owed its wording by the model: whose, which day, in which language, and the facts our own words for it were written from.</summary>
public sealed record BriefWording(int UserId, DateOnly Date, string Language, BriefFacts Facts);

/// <summary>The briefs waiting for the model, so the page gets our own words at once and the model's on its next visit.</summary>
// In memory on purpose. A restart loses what was waiting, which costs one
// paragraph in our own words where the model's would have been: the brief
// itself was already written and kept, and the next change to the month
// writes it again and asks again.
public sealed class BriefWordingQueue
{
    private readonly Channel<(int UserId, DateOnly Date, string Language)> _waiting =
        Channel.CreateUnbounded<(int, DateOnly, string)>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>The newest facts for each brief still waiting: a month that moved again before the model was asked is worded from where it stands now, once.</summary>
    private readonly ConcurrentDictionary<(int UserId, DateOnly Date, string Language), BriefWording> _queued = new();

    private int _unfinished;

    /// <summary>Asked for and not done yet, the one running included.</summary>
    public int Unfinished => Volatile.Read(ref _unfinished);

    /// <summary>Asks for a brief to be worded. One already waiting for the same day and language takes these facts instead, so the model is asked once.</summary>
    public void Enqueue(BriefWording wording)
    {
        var key = (wording.UserId, wording.Date, wording.Language);

        while (true)
        {
            if (_queued.TryAdd(key, wording))
            {
                Interlocked.Increment(ref _unfinished);
                _waiting.Writer.TryWrite(key);

                return;
            }

            if (_queued.TryGetValue(key, out var waiting) && _queued.TryUpdate(key, wording, waiting)) return;
        }
    }

    /// <summary>The next brief to word, waiting for one to arrive if need be.</summary>
    public async ValueTask<BriefWording> TakeAsync(CancellationToken ct)
    {
        while (true)
        {
            var key = await _waiting.Reader.ReadAsync(ct);

            // Let go before the model is asked rather than after: a month
            // that moves while it is being asked needs to be able to queue
            // another wording for the facts it moved to. The worker takes one
            // only once it has room to ask, so until then a second request
            // for the same brief is folded into this one.
            if (_queued.TryRemove(key, out var wording)) return wording;
        }
    }

    /// <summary>The wording taken last is over, however it went.</summary>
    public void Finished() => Interlocked.Decrement(ref _unfinished);
}
