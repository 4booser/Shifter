using Shifter.Application.Common.Time;

namespace Shifter.Application.Features.Telegram;

/// <summary>
/// Codes sent to the bot that bound nothing, counted per chat and for the
/// whole bot. A chat that runs out is not answered about codes until its
/// window ends; when the whole bot runs out, no chat is. A window opens with
/// the first wrong code in it, not on the clock.
/// </summary>
public sealed class TelegramLinkMisses
{
    public static readonly TimeSpan ChatWindow = TimeSpan.FromMinutes(15);

    public static readonly TimeSpan OverallWindow = TimeSpan.FromMinutes(1);

    private readonly int _perChat;
    private readonly int _overall;
    private readonly AppClock _clock;
    private readonly Lock _gate = new();
    private readonly Dictionary<long, Window> _chats = [];
    private Window _all;

    private record struct Window(DateTime Opened, int Count);

    public TelegramLinkMisses(int perChat, int overall, AppClock clock)
    {
        _perChat = perChat;
        _overall = overall;
        _clock = clock;
    }

    /// <summary>What counting one more wrong code did.</summary>
    /// <param name="ChatClosed">This was the chat's last: it is not answered about codes until its window ends.</param>
    /// <param name="OverallClosed">This one closed codes for every chat; it is said once per window.</param>
    public readonly record struct Counted(bool ChatClosed, bool OverallClosed);

    /// <summary>Whether a code from this chat is looked at now.</summary>
    public bool Open(long chatId)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;

            if (Live(_all, OverallWindow, now) >= _overall) return false;

            return !_chats.TryGetValue(chatId, out var chat) || Live(chat, ChatWindow, now) < _perChat;
        }
    }

    /// <summary>A code from this chat that bound nothing.</summary>
    public Counted Count(long chatId)
    {
        lock (_gate)
        {
            var now = _clock.UtcNow;

            // A flood from many chats would otherwise leave one entry for each
            // of them here for good.
            if (_chats.Count > 1024)
            {
                foreach (var (id, open) in _chats)
                {
                    if (Live(open, ChatWindow, now) == 0) _chats.Remove(id);
                }
            }

            var chat = Add(_chats.GetValueOrDefault(chatId), ChatWindow, now);
            _chats[chatId] = chat;

            _all = Add(_all, OverallWindow, now);

            return new Counted(chat.Count == _perChat, _all.Count == _overall);
        }
    }

    /// <summary>The wrong codes a window still holds: none once it has run out.</summary>
    private static int Live(Window window, TimeSpan length, DateTime now)
        => window.Count > 0 && now < window.Opened + length ? window.Count : 0;

    private static Window Add(Window window, TimeSpan length, DateTime now)
        => Live(window, length, now) == 0 ? new Window(now, 1) : window with { Count = window.Count + 1 };
}
