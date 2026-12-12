namespace Shifter.Domain.Entities;

/// <summary>
/// How far a bot has read its stream of Telegram updates. In the database
/// rather than in the process that polls, so that the process taking the bot
/// over after a deploy or a restart carries on from where the last one
/// stopped instead of answering its last messages a second time.
/// </summary>
public sealed class TelegramPosition
{
    /// <summary>Which bot: a hash of its token, the same number its polling lock is taken on.</summary>
    public long Bot { get; set; }

    /// <summary>The update to ask Telegram for next; every update below it has been taken.</summary>
    public long Next { get; set; }

    /// <summary>When the last update was taken.</summary>
    public DateTime TakenAt { get; set; }
}
